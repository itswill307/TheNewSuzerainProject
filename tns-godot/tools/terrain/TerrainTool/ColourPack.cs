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
/// Joins a colour pack (.tnsc) and a detail pack (.tnsr) into one colour pack (.tnsg, see
/// ColourPackTile), the fourth pack of the map next to heights, cover and water:
///
///   terrain colourpack &lt;colour folder&gt; &lt;detail folder&gt; &lt;output folder&gt; [cover folder] [--level8-tiles selected.csv]
///
/// A tile file is written wherever either pack has a tile, holding the halves that were baked
/// there and nothing made up: each half keeps its own tile tree (listed in colour.idx and
/// pattern.idx), and the game fills a missing half from that half's coarser tiles, as it would
/// for two separate packs. cover_colours.png (the measured colour of each kind of ground) is
/// copied in from the cover folder, so everything about how the land looks is in one folder.
///
/// The new pack is made in a folder beside the output and only then put in its place, so a join
/// that stops halfway leaves the old pack as it was.
/// </summary>
public static class ColourPack
{
    public static int Run(string colourFolder, string detailFolder, string output, string coverFolder, string level8Tiles = null)
    {
        var timer = Stopwatch.StartNew();
        var colourTiles = new HashSet<TileId>(PackIndex.Read(colourFolder, SurfaceTile.ColourExtension) ?? PackIndex.Scan(colourFolder, SurfaceTile.ColourExtension).ToList());
        var detailTiles = new HashSet<TileId>(PackIndex.Read(detailFolder, SurfaceTile.DetailExtension) ?? PackIndex.Scan(detailFolder, SurfaceTile.DetailExtension).ToList());
        if (colourTiles.Count == 0) throw new InvalidDataException($"No colour tiles in {colourFolder}.");
        if (detailTiles.Count == 0) throw new InvalidDataException($"No detail tiles in {detailFolder}.");
        if (level8Tiles != null) ApplyLevel8List(level8Tiles, detailTiles);

        // The whole world starts from its two level 0 tiles; without them a half has nothing to
        // fall back on away from its finer tiles. Fine for a mod, wrong for a base pack.
        foreach (var (name, tiles) in new[] { ("colour", colourTiles), ("pattern", detailTiles) })
        {
            if (!tiles.Contains(new TileId(0, 0, 0)) || !tiles.Contains(new TileId(0, 1, 0)))
                Console.WriteLine($"  WARNING: the {name} pack lacks a level 0 tile; enough for a mod, not for a base map");
        }

        string full = Path.GetFullPath(output).TrimEnd('\\', '/');
        string staging = full + ".new", previous = full + ".old";
        if (Directory.Exists(staging)) Directory.Delete(staging, true);
        Directory.CreateDirectory(staging);

        var all = colourTiles.Union(detailTiles).ToList();
        long bytes = 0;
        Parallel.ForEach(all, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, id =>
        {
            byte[] colour = colourTiles.Contains(id) ? File.ReadAllBytes(Path.Combine(colourFolder, id.PathWith(SurfaceTile.ColourExtension))) : null;
            byte[] pattern = detailTiles.Contains(id) ? File.ReadAllBytes(Path.Combine(detailFolder, id.PathWith(SurfaceTile.DetailExtension))) : null;
            byte[] file = ColourPackTile.Join(colour, pattern);
            string path = Path.Combine(staging, id.PathWith(ColourPackTile.Extension));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, file);
            Interlocked.Add(ref bytes, file.Length);
        });

        PackIndex.Write(staging, ColourPackTile.Extension, all, PackIndex.FileName);
        PackIndex.Write(staging, ColourPackTile.Extension, colourTiles, ColourPackTile.ColourIndex);
        PackIndex.Write(staging, ColourPackTile.Extension, detailTiles, ColourPackTile.PatternIndex);
        if (coverFolder != null)
        {
            string atlas = Path.Combine(coverFolder, ColourTable.AtlasFileName);
            if (File.Exists(atlas)) File.Copy(atlas, Path.Combine(staging, ColourTable.AtlasFileName), true);
            else Console.WriteLine($"  WARNING: no {ColourTable.AtlasFileName} in {coverFolder}; the land cover will not be drawn");
        }

        // Into place: the old pack aside, the new one in, then the old one gone. Folders that are
        // not tile levels (the months' seasons and snow, made by terrain seasons and terrain snow)
        // move across to the new pack first: they are not remade here.
        if (Directory.Exists(previous)) Directory.Delete(previous, true);
        if (Directory.Exists(full))
        {
            foreach (string folder in Directory.EnumerateDirectories(full))
            {
                string name = Path.GetFileName(folder);
                if (int.TryParse(name, out _) || Directory.Exists(Path.Combine(staging, name))) continue;
                Directory.Move(folder, Path.Combine(staging, name));
                Console.WriteLine($"  kept {name}/ from the old pack");
            }

            Move(full, previous);
        }
        Move(staging, full);
        if (Directory.Exists(previous)) Directory.Delete(previous, true);

        Console.WriteLine($"Colour pack: {all.Count} tiles ({colourTiles.Count} with colour, {detailTiles.Count} with pattern), " +
                          $"{bytes / 1048576.0:F1} MB, in {timer.Elapsed.TotalSeconds:F0} s");
        return 0;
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
        if (detailTiles.Count == 0) throw new InvalidDataException("The level 8 list leaves no pattern tiles in the pack.");
        Console.WriteLine($"  Kept {selected.Count} selected level {selectedLevel} patterns, omitted {removed} patterns at level {selectedLevel} or higher.");
    }

    // A folder of just-written files can be held for a moment (a virus scanner or the search
    // indexer reading them), and Windows then refuses to rename it: try again for a while.
    private static void Move(string from, string to)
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
