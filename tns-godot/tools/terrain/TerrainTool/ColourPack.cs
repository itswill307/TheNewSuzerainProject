using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Tns.Core.Terrain;

namespace Tns.Tools.Terrain;

/// <summary>
/// Puts a baked map's distant colour and detail where the game reads them, as two packs beside
/// heights, cover and water:
///
///   terrain colourpack &lt;surface folder&gt; &lt;detail folder&gt; &lt;map folder&gt; [cover folder] [--level8-tiles selected.csv]
///
/// The map folder gets colour (the surface folder's .tnsc tiles, with cover_colours.png, the
/// measured colour of each kind of ground, copied in from the cover folder) and detail (the
/// detail folder's .tnsr tiles). Each keeps its own tile tree; the game fills a missing tile from
/// that pack's coarser tiles. A colour folder holding .tnsc tiles is what makes the game draw a
/// map as measured colour rather than the satellite map, whose distant colour is in surface.
///
/// When the detail folder already is the map's detail folder it is left as it is. With
/// --level8-tiles, the detail keeps every tile through level 7 and only the listed level 8 tiles,
/// so it must be copied into another map folder.
///
/// Each new pack is made in a folder beside its place and only then put there, so a run that
/// stops halfway leaves the old packs as they were.
/// </summary>
public static class ColourPack
{
    /// <summary>The folders, in a map folder, of the distant colour and the detail.</summary>
    public const string ColourFolder = "colour", DetailFolder = "detail";

    public static int Run(string surfaceFolder, string detailFolder, string map, string coverFolder, string level8Tiles = null)
    {
        var timer = Stopwatch.StartNew();
        var colourTiles = new HashSet<TileId>(PackIndex.Read(surfaceFolder, SurfaceTile.ColourExtension) ?? PackIndex.Scan(surfaceFolder, SurfaceTile.ColourExtension).ToList());
        var detailTiles = new HashSet<TileId>(PackIndex.Read(detailFolder, SurfaceTile.DetailExtension) ?? PackIndex.Scan(detailFolder, SurfaceTile.DetailExtension).ToList());
        if (colourTiles.Count == 0) throw new InvalidDataException($"No colour tiles in {surfaceFolder}.");
        if (detailTiles.Count == 0) throw new InvalidDataException($"No detail tiles in {detailFolder}.");

        map = Path.GetFullPath(map).TrimEnd('\\', '/');
        string colourOutput = Path.Combine(map, ColourFolder), detailOutput = Path.Combine(map, DetailFolder);
        if (SameFolder(surfaceFolder, colourOutput)) throw new ArgumentException($"The surface folder can't be the map's own {ColourFolder} folder.");
        bool detailInPlace = SameFolder(detailFolder, detailOutput);
        if (detailInPlace && level8Tiles != null)
            throw new ArgumentException($"--level8-tiles leaves out detail tiles, so it needs another map folder than the one holding {detailFolder}.");
        if (level8Tiles != null) ApplyLevel8List(level8Tiles, detailTiles);

        // The whole world starts from its two level 0 tiles; without them a pack has nothing to
        // fall back on away from its finer tiles. Fine for a mod, wrong for a base pack.
        foreach (var (name, tiles) in new[] { ("colour", colourTiles), ("detail", detailTiles) })
        {
            if (!tiles.Contains(new TileId(0, 0, 0)) || !tiles.Contains(new TileId(0, 1, 0)))
                Console.WriteLine($"  WARNING: the {name} pack lacks a level 0 tile; enough for a mod, not for a base map");
        }

        Directory.CreateDirectory(map);
        string colourStaging = Copy(surfaceFolder, colourOutput, SurfaceTile.ColourExtension, colourTiles, out long colourBytes);
        if (coverFolder != null)
        {
            string atlas = Path.Combine(coverFolder, ColourTable.AtlasFileName);
            if (File.Exists(atlas)) File.Copy(atlas, Path.Combine(colourStaging, ColourTable.AtlasFileName), true);
            else Console.WriteLine($"  WARNING: no {ColourTable.AtlasFileName} in {coverFolder}; the land cover will not be drawn");
        }

        long detailBytes = 0;
        string detailStaging = null;
        if (detailInPlace) PackIndex.Write(detailOutput, SurfaceTile.DetailExtension, Sorted(detailTiles));
        else detailStaging = Copy(detailFolder, detailOutput, SurfaceTile.DetailExtension, detailTiles, out detailBytes);

        // Folders that are not tile levels (the months' seasons and snow, made by terrain seasons
        // and terrain snow) move across from the old colour pack: they are not remade here.
        PutInPlace(colourStaging, colourOutput, keepExtras: true);
        if (detailStaging != null) PutInPlace(detailStaging, detailOutput, keepExtras: false);

        Console.WriteLine($"Colour: {colourTiles.Count} tiles, {colourBytes / 1048576.0:F1} MB. " +
                          $"Detail: {detailTiles.Count} tiles" + (detailInPlace ? " (left in place)" : $", {detailBytes / 1048576.0:F1} MB") +
                          $". In {timer.Elapsed.TotalSeconds:F0} s");
        return 0;
    }

    /// <summary>Tiles in level, x, y order, so the same pack always gets the same index file.</summary>
    internal static List<TileId> Sorted(IEnumerable<TileId> tiles) =>
        tiles.OrderBy(id => id.Level).ThenBy(id => id.X).ThenBy(id => id.Y).ToList();

    private static bool SameFolder(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>Copies the tiles into a folder beside the output, with its index. Returns that folder.</summary>
    private static string Copy(string from, string output, string extension, HashSet<TileId> tiles, out long bytes)
    {
        string staging = output + ".new";
        if (Directory.Exists(staging)) Directory.Delete(staging, true);
        Directory.CreateDirectory(staging);
        long total = 0;
        Parallel.ForEach(tiles, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, id =>
        {
            string path = Path.Combine(staging, id.PathWith(extension));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Copy(Path.Combine(from, id.PathWith(extension)), path);
            Interlocked.Add(ref total, new FileInfo(path).Length);
        });

        PackIndex.Write(staging, extension, Sorted(tiles));
        bytes = total;
        return staging;
    }

    /// <summary>The old pack aside, the new one in, then the old one gone.</summary>
    private static void PutInPlace(string staging, string output, bool keepExtras)
    {
        string previous = output + ".old";
        if (Directory.Exists(previous)) Directory.Delete(previous, true);
        if (Directory.Exists(output))
        {
            if (keepExtras)
            {
                foreach (string folder in Directory.EnumerateDirectories(output))
                {
                    string name = Path.GetFileName(folder);
                    if (int.TryParse(name, out _) || Directory.Exists(Path.Combine(staging, name))) continue;
                    Directory.Move(folder, Path.Combine(staging, name));
                    Console.WriteLine($"  kept {name}/ from the old colour pack");
                }
            }

            Move(output, previous);
        }
        Move(staging, output);
        if (Directory.Exists(previous)) Directory.Delete(previous, true);
    }

    private static void ApplyLevel8List(string path, HashSet<TileId> detailTiles)
    {
        const int selectedLevel = 8;
        var selected = new HashSet<TileId>();
        bool header = false;
        int lineNumber = 0;
        foreach (string raw in File.ReadLines(path))
        {
            lineNumber++;
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            string[] fields = line.Split(',', 4, StringSplitOptions.TrimEntries);
            if (!header)
            {
                if (fields.Length < 3 || !fields[0].Equals("level", StringComparison.OrdinalIgnoreCase)
                    || !fields[1].Equals("x", StringComparison.OrdinalIgnoreCase) || !fields[2].Equals("y", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"{path}:{lineNumber} needs a level,x,y header, as written by detailselect.");
                header = true;
                continue;
            }

            if (fields.Length < 3 || !int.TryParse(fields[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int level)
                || !int.TryParse(fields[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x)
                || !int.TryParse(fields[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int y))
                throw new InvalidDataException($"{path}:{lineNumber} needs a level 8 tile with integer x and y coordinates.");

            var id = new TileId(level, x, y);
            if (id.Level != selectedLevel || !id.IsValid)
                throw new InvalidDataException($"{path}:{lineNumber} has an invalid level 8 tile ({id}).");
            if (!detailTiles.Contains(id))
                throw new InvalidDataException($"{path}:{lineNumber} lists {id}, which is missing from the input detail pack.");
            selected.Add(id);
        }
        if (!header) throw new InvalidDataException($"{path} needs a level,x,y header.");

        int removed = detailTiles.RemoveWhere(id => id.Level >= selectedLevel && !selected.Contains(id));
        if (detailTiles.Count == 0) throw new InvalidDataException("The level 8 list leaves no detail tiles in the pack.");
        Console.WriteLine($"  Kept {selected.Count} selected level {selectedLevel} detail tiles, omitted {removed} at level {selectedLevel} or higher.");
    }

    // A folder of just-written files can be held for a moment (a virus scanner or the search
    // indexer reading them), and Windows then refuses to rename it: try again for a while.
    internal static void Move(string from, string to)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                Directory.Move(from, to);
                return;
            }
            catch (Exception e) when ((e is IOException || e is UnauthorizedAccessException) && attempt < 20)
            {
                Thread.Sleep(1000);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                throw new IOException($"Could not rename {from} to {to} ({e.Message}). Nothing is lost: rename it by hand.", e);
            }
        }
    }
}
