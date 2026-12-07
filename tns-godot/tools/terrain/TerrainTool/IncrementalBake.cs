using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Tns.Core.Terrain;

namespace Tns.Tools.Terrain;

/// <summary>
/// What a bake was made from, so the next one can redo only what changed (--changed). Each input
/// file gets a fingerprint and the box of ground it covers. The fingerprint is the file's size,
/// time and a hash of its contents, and the contents are only read when the size or time differ
/// from the last record: a whole-world era run writes every file again, mostly with the same
/// contents, and those count as unchanged, while the 10 GB of unchanged height files aren't read
/// at all. Inputs that apply everywhere (the recipe, the colour table, the square lists) have no
/// box: if one changes, only a full bake will do.
/// </summary>
public sealed class InputManifest
{
    public const string FileName = "inputs.txt";

    private readonly Dictionary<string, (string Print, double[] Box)> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly InputManifest _previous;

    /// <param name="previous">The last record, whose fingerprints are reused for files whose size and time haven't changed.</param>
    public InputManifest(InputManifest previous = null) => _previous = previous;

    public int Count => _entries.Count;

    /// <summary>Every GeoTIFF in a folder (not its subfolders), boxed by its own georeference.</summary>
    public void AddFolder(string label, string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return;
        foreach (string path in Directory.EnumerateFiles(folder, "*.tif"))
        {
            double[] box;
            using (TiffFile tiff = TiffFile.Open(path))
            {
                box = tiff.HasGeoreference
                    ? new[] { tiff.OriginX, tiff.OriginY - tiff.PixelSizeY * tiff.Height, tiff.OriginX + tiff.PixelSizeX * tiff.Width, tiff.OriginY }
                    : null;
            }

            string key = $"{label}/{Path.GetFileName(path)}";
            _entries[key] = (Fingerprint(key, path), box);
        }
    }

    /// <summary>A file or folder that applies everywhere (a folder by its files' names, sizes and times).</summary>
    public void AddGlobal(string label, string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        string key = $"global/{label}";
        _entries[key] = (File.Exists(path) ? Fingerprint(key, path) : Directory.Exists(path) ? FolderFingerprint(path) : "missing", null);
    }

    /// <summary>
    /// A pack's tiles from level 6 down, grouped by their level 6 tile: which tiles exist there.
    /// The ground bake takes the depth of its land cover from the height pack.
    /// </summary>
    public void AddTileSet(string label, string pack, string extension)
    {
        if (string.IsNullOrWhiteSpace(pack) || !Directory.Exists(pack)) return;
        List<TileId> tiles = PackIndex.Read(pack, extension) ?? PackIndex.Scan(pack, extension).ToList();
        foreach (var group in tiles.Where(t => t.Level >= PackUpdate.SnapLevel)
                     .GroupBy(t => (t.X >> (t.Level - PackUpdate.SnapLevel), t.Y >> (t.Level - PackUpdate.SnapLevel))))
        {
            var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (TileId t in group.OrderBy(t => t.Level).ThenBy(t => t.X).ThenBy(t => t.Y)) hash.AppendData(Encoding.ASCII.GetBytes($"{t.Level}/{t.X}/{t.Y};"));
            var top = new TileId(PackUpdate.SnapLevel, group.Key.Item1, group.Key.Item2);
            _entries[$"{label}/{top.Level}/{top.X}/{top.Y}"] = ("tiles " + Convert.ToHexString(hash.GetHashAndReset())[..16], new[] { top.West, top.South, top.East, top.North });
        }
    }

    /// <summary>The copied patches (patches.csv), square by square, as the colour detail reads them.</summary>
    public void AddPatches(string path, int pixelsPerDegree)
    {
        if (!File.Exists(path)) return;
        int size = pixelsPerDegree * LandCover.FileSpanDeg;
        var bySquare = new Dictionary<(long Column, long Row), IncrementalHash>();
        foreach (string line in File.ReadLines(path))
        {
            if (line.Length == 0 || line[0] == '#' || !char.IsDigit(line[0]) && line[0] != '-') continue;
            string[] parts = line.Split(',');
            long x = long.Parse(parts[0], CultureInfo.InvariantCulture) * PatchMap.Block, y = long.Parse(parts[1], CultureInfo.InvariantCulture) * PatchMap.Block;
            var key = (x / size, y / size);
            if (!bySquare.TryGetValue(key, out IncrementalHash hash)) bySquare[key] = hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            hash.AppendData(Encoding.ASCII.GetBytes(line + "\n"));
        }

        foreach (var ((column, row), hash) in bySquare)
        {
            double west = column * LandCover.FileSpanDeg - 180.0, north = 90.0 - row * LandCover.FileSpanDeg;
            _entries[$"patches/{column},{row}"] = (Convert.ToHexString(hash.GetHashAndReset())[..16], new[] { west, north - LandCover.FileSpanDeg, west + LandCover.FileSpanDeg, north });
        }
    }

    /// <summary>
    /// The boxes whose inputs differ from <paramref name="before"/> (changed, added or removed),
    /// and the names of changed inputs that apply everywhere.
    /// </summary>
    public (List<double[]> Boxes, List<string> Global) Changes(InputManifest before)
    {
        var boxes = new List<double[]>();
        var global = new List<string>();
        foreach (string key in _entries.Keys.Union(before._entries.Keys, StringComparer.OrdinalIgnoreCase))
        {
            bool now = _entries.TryGetValue(key, out var a), then = before._entries.TryGetValue(key, out var b);
            if (now && then && Contents(a.Print) == Contents(b.Print)) continue;
            double[] box = now ? a.Box : b.Box;
            if (box == null) global.Add(key);
            else boxes.Add(box);
            if (now && then && b.Box != null && a.Box != null && !a.Box.SequenceEqual(b.Box)) boxes.Add(b.Box);
        }

        return (boxes, global);
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var lines = new List<string> { "# What this pack was baked from (terrain ... --changed reads it): input, fingerprint, box west,south,east,north." };
        foreach (var (key, (print, box)) in _entries.OrderBy(e => e.Key, StringComparer.OrdinalIgnoreCase))
        {
            lines.Add($"{key}\t{print}\t{(box == null ? "" : string.Join(",", box.Select(v => v.ToString("R", CultureInfo.InvariantCulture))))}");
        }

        File.WriteAllLines(path, lines);
    }

    public static InputManifest Load(string path)
    {
        if (!File.Exists(path)) return null;
        var manifest = new InputManifest();
        foreach (string line in File.ReadLines(path))
        {
            if (line.Length == 0 || line[0] == '#') continue;
            string[] parts = line.Split('\t');
            double[] box = parts.Length > 2 && parts[2].Length > 0 ? parts[2].Split(',').Select(v => double.Parse(v, CultureInfo.InvariantCulture)).ToArray() : null;
            manifest._entries[parts[0]] = (parts[1], box);
        }

        return manifest;
    }

    /// <summary>"size time hash", reusing the last record's hash when the size and time are the same.</summary>
    private string Fingerprint(string key, string path)
    {
        var info = new FileInfo(path);
        string stamp = $"{info.Length} {info.LastWriteTimeUtc.Ticks} ";
        if (_previous != null && _previous._entries.TryGetValue(key, out var old) && old.Print.StartsWith(stamp, StringComparison.Ordinal)) return old.Print;
        using var stream = File.OpenRead(path);
        return stamp + Convert.ToHexString(SHA256.HashData(stream))[..16];
    }

    /// <summary>The part of a fingerprint that says what's in the file: the hash, without the size and time.</summary>
    private static string Contents(string print)
    {
        int at = print.LastIndexOf(' ');
        return at < 0 ? print : print[(at + 1)..];
    }

    private static string FolderFingerprint(string folder)
    {
        var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (string path in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            var info = new FileInfo(path);
            hash.AppendData(Encoding.UTF8.GetBytes($"{Path.GetRelativePath(folder, path)} {info.Length} {info.LastWriteTimeUtc.Ticks}\n"));
        }

        return Convert.ToHexString(hash.GetHashAndReset())[..16];
    }

    /// <summary>
    /// Boxes, widened by <paramref name="padDeg"/>, turned into as few boxes of whole level 6 tiles
    /// (2.8°) as the rows allow: the tiles they touch, joined along each row.
    /// </summary>
    public static double[][] Merge(IEnumerable<double[]> boxes, double padDeg)
    {
        double size = 180.0 / (1 << PackUpdate.SnapLevel);
        int columns = (int)Math.Round(360.0 / size), rows = (int)Math.Round(180.0 / size);
        var cells = new SortedSet<(int Row, int Column)>();
        foreach (double[] b in boxes)
        {
            int c0 = (int)Math.Floor((b[0] - padDeg + 180.0) / size), c1 = (int)Math.Floor((b[2] + padDeg + 180.0) / size - 1e-9);
            int r0 = Math.Max((int)Math.Floor((b[1] - padDeg + 90.0) / size), 0), r1 = Math.Min((int)Math.Floor((b[3] + padDeg + 90.0) / size - 1e-9), rows - 1);
            for (int r = r0; r <= r1; r++)
            {
                for (int c = Math.Max(c0, 0); c <= Math.Min(c1, columns - 1); c++) cells.Add((r, c));
            }
        }

        var merged = new List<double[]>();
        foreach (var group in cells.GroupBy(c => c.Row))
        {
            int start = -2, last = -2;
            foreach (var (_, column) in group.Append((group.Key, int.MaxValue)))
            {
                if (column == last + 1) { last = column; continue; }
                if (start >= 0) merged.Add(new[] { start * size - 180.0, group.Key * size - 90.0, (last + 1) * size - 180.0, (group.Key + 1) * size - 90.0 });
                start = last = column;
            }
        }

        return merged.ToArray();
    }

    /// <summary>Everything the ground bake reads.</summary>
    public static InputManifest ForSurface(SurfaceRecipe recipe, InputManifest previous)
    {
        string R(string path) => string.IsNullOrWhiteSpace(path) ? null : recipe.Resolve(path);
        var m = new InputManifest(previous);
        m.AddGlobal("recipe", recipe.FilePath);
        m.AddFolder("landcover", R(recipe.LandCover));
        m.AddFolder("edits", R(recipe.LandCoverEdits));
        m.AddFolder("lakelevels", R(recipe.ElevationEdits));
        m.AddFolder("fill", R(recipe.LandCoverFill));
        m.AddGlobal("colour edits", R(recipe.CoverColourEdits));
        string elevation = R(recipe.Elevation?.Path);
        if (elevation != null && Directory.Exists(elevation)) m.AddFolder("elevation", elevation);
        else m.AddGlobal("elevation", elevation);
        m.AddTileSet("heights", R(recipe.CoverMatchHeights), HeightTile.FileExtension);
        string edits = R(recipe.LandCoverEdits);
        if (edits != null)
        {
            string first = Directory.EnumerateFiles(R(recipe.LandCover), "*.tif").FirstOrDefault();
            int perDegree = 750;
            if (first != null)
            {
                using TiffFile tiff = TiffFile.Open(first);
                if (tiff.HasGeoreference) perDegree = (int)Math.Round(1.0 / tiff.PixelSizeX);
            }

            m.AddPatches(Path.Combine(edits, PatchMap.FileName), perDegree);
        }

        // Each picture patch by its own box, so a new, changed or removed patch rebakes only round it.
        string fixes = R(recipe.PictureEdits);
        if (fixes != null && Directory.Exists(fixes))
        {
            foreach (var p in PicturePatches.Load(fixes).All)
            {
                string png = Path.Combine(fixes, p.Name + ".png"), json = Path.Combine(fixes, p.Name + ".json");
                string print = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(png).Concat(File.ReadAllBytes(json)).ToArray()))[..16];
                m._entries[$"picture patch/{p.Name}"] = ("0 0 " + print, new[] { p.West, p.South, p.East, p.North });
            }
        }

        m.AddGlobal("colour image", R(recipe.ColourImage));
        m.AddGlobal("colour table", R(recipe.ColourCache));
        m.AddGlobal("detail images", R(recipe.DetailImages));
        m.AddGlobal("detail fine squares", R(recipe.DetailFineSquares));
        m.AddGlobal("detail fill squares", R(recipe.DetailFillSquares));
        m.AddGlobal("open squares", R(recipe.OpenSquares));
        return m;
    }

    /// <summary>Everything a height bake reads.</summary>
    public static InputManifest ForHeights(Recipe recipe, InputManifest previous)
    {
        var m = new InputManifest(previous);
        m.AddGlobal("recipe", recipe.FilePath);
        if (!string.IsNullOrWhiteSpace(recipe.KeepSquares)) m.AddGlobal("keep squares", recipe.Resolve(recipe.KeepSquares));
        for (int i = 0; i < recipe.Sources.Count; i++)
        {
            SourceSettings source = recipe.Sources[i];
            string label = $"source {i + 1}";
            if (!string.IsNullOrWhiteSpace(source.Squares)) m.AddGlobal(label + " squares", recipe.Resolve(source.Squares));
            if (!string.IsNullOrWhiteSpace(source.Pack)) m.AddGlobal(label, recipe.Resolve(source.Pack));
            else if (!string.IsNullOrWhiteSpace(source.Path))
            {
                string path = recipe.Resolve(source.Path);
                if (Directory.Exists(path)) m.AddFolder(label, path);
                else m.AddGlobal(label, path);
            }
        }

        return m;
    }

    /// <summary>The share of the world's level 6 tiles the boxes cover.</summary>
    public static double WorldShare(double[][] boxes) => boxes.Sum(b => (b[2] - b[0]) * (b[3] - b[1])) / (360.0 * 180.0);

    public static string Describe(double[][] boxes) =>
        string.Join(";", boxes.Select(b => string.Join(",", b.Select(v => v.ToString("0.#####", CultureInfo.InvariantCulture)))));
}

/// <summary>
/// What an era recipe change needs redone (terrain era --changed): compared with the copy of the
/// recipe the last run saved, item by item. A changed lake, reservoir, keep point or hand
/// correction needs only its squares redone; changed town settings need the towns and farmland
/// redone everywhere (--from towns), and changed farmland settings the farmland (--from farmland).
/// Anything else (the year, the sources) needs a whole run.
/// </summary>
public static class EraChanges
{
    public const string LastRecipeFile = "recipe_last.json";

    public sealed class Plan
    {
        public bool Whole;
        public string From;
        public List<double[]> Boxes = new();
        public List<string> Reasons = new();
        public bool Nothing => !Whole && From == null && Boxes.Count == 0;
    }

    public static Plan Compare(EraRecipe now, EraRecipe then)
    {
        var plan = new Plan();
        string J(object o) => JsonSerializer.Serialize(o);

        if (now.Year != then.Year || now.LandCover != then.LandCover || now.Elevation != then.Elevation
            || now.CoverOutput != then.CoverOutput || now.HeightsOutput != then.HeightsOutput || now.ValleysOutput != then.ValleysOutput)
        {
            plan.Whole = true;
            plan.Reasons.Add("the year or the sources changed");
            return plan;
        }

        void Items<T>(string what, IEnumerable<T> a, IEnumerable<T> b, Func<T, string> name, Func<T, IEnumerable<double[]>> boxes)
        {
            var before = (b ?? Enumerable.Empty<T>()).GroupBy(name).ToDictionary(g => g.Key, g => g.First());
            var after = (a ?? Enumerable.Empty<T>()).GroupBy(name).ToDictionary(g => g.Key, g => g.First());
            foreach (string key in before.Keys.Union(after.Keys))
            {
                bool had = before.TryGetValue(key, out T old), has = after.TryGetValue(key, out T @new);
                if (had && has && J(old) == J(@new)) continue;
                plan.Reasons.Add($"{what} \"{key}\" {(had && has ? "changed" : has ? "added" : "removed")}");
                if (had) plan.Boxes.AddRange(boxes(old));
                if (has) plan.Boxes.AddRange(boxes(@new));
            }
        }

        // A lake may spill past its bounds by TaperKm, so its box is widened by about that much.
        Items("lake", now.Lakes, then.Lakes, l => l.Name, l => new[] { Widen(l.Bounds, 0.35) });
        Items("reservoir", now.Reservoirs, then.Reservoirs, r => r.Name, r => new[] { Widen(r.Bounds, 0.05) });
        Items("water area", now.WaterAreas, then.WaterAreas, a => a.Name, a => new[] { Widen(a.Bounds, 0.05) });
        // A keep point changes the reservoirs whose water reaches it.
        Items("keep point", now.Keep, then.Keep, k => k.Name, k =>
        {
            var hits = now.Reservoirs.Concat(then.Reservoirs ?? new()).Where(r => Contains(r.Bounds, k.Point)).Select(r => Widen(r.Bounds, 0.05)).ToList();
            return hits.Count > 0 ? hits : new[] { new[] { k.Point[0] - 0.5, k.Point[1] - 0.5, k.Point[0] + 0.5, k.Point[1] + 0.5 } };
        });

        if (J(now.Towns) != J(then.Towns))
        {
            plan.From = "towns";
            plan.Reasons.Add("the town settings changed");
        }

        if (now.Farmland != null || then.Farmland != null)
        {
            Items("correction", now.Farmland?.Corrections, then.Farmland?.Corrections, c => c.Name, c => new[] { c.Bounds });
            string Rest(FarmlandSettings f)
            {
                if (f == null) return "";
                var corrections = f.Corrections;
                f.Corrections = null;
                string text = J(f);
                f.Corrections = corrections;
                return text;
            }

            if (Rest(now.Farmland) != Rest(then.Farmland) && plan.From == null)
            {
                plan.From = "farmland";
                plan.Reasons.Add("the farmland settings changed");
            }
        }

        return plan;
    }

    private static double[] Widen(double[] b, double d) => new[] { b[0] - d, b[1] - d, b[2] + d, b[3] + d };

    private static bool Contains(double[] b, double[] p) => p[0] >= b[0] && p[0] <= b[2] && p[1] >= b[1] && p[1] <= b[3];
}
