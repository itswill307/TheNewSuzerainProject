using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Tns.Core.Terrain;

namespace Tns.Tools.Terrain;

/// <summary>
/// The old joined colour pack (.tnsg), which held the distant colour and the detail of each tile
/// in one file. Maps now keep them in two packs, colour and detail (see ColourPack), and the game
/// no longer reads .tnsg. This splits a joined pack that is still around, such as one from an
/// earlier release:
///
///   terrain splitcolour &lt;map folder&gt;...
///
/// The map folder's colour pack becomes a colour pack of .tnsc tiles (with cover_colours.png and
/// the seasons and snow folders) and a detail pack of .tnsr tiles beside it. Each tile keeps the
/// exact bytes it had inside the joined file. The joined pack is kept as colour.joined, to delete
/// once the map looks right.
///
/// The joined file (little-endian): "TNSG", the version (2), flags (1: has the colour, 2: has the
/// detail), two zero bytes, the colour's length (int32), the colour tile, then the detail tile to
/// the end of the file.
/// </summary>
public static class JoinedColourPack
{
    public const string Extension = ".tnsg";
    private const byte Version = 2, HasColour = 1, HasDetail = 2;
    private const int HeaderSize = 12;
    private const string KeptName = "colour.joined";

    /// <summary>Index files the joined pack kept beside tiles.idx; not carried over.</summary>
    private static readonly string[] OldIndexes = { PackIndex.FileName, "colour.idx", "pattern.idx" };

    /// <summary>The colour tile's bytes and the detail tile's bytes; null for a half the file lacks.</summary>
    public static (byte[] Colour, byte[] Detail) Split(byte[] file)
    {
        if (file.Length < HeaderSize || !file.AsSpan(0, 4).SequenceEqual("TNSG"u8))
            throw new InvalidDataException("Not a joined colour pack tile (missing TNSG header).");
        if (file[4] != Version)
            throw new InvalidDataException($"Joined colour pack tile version {file[4]}; only version {Version} can be split.");
        byte flags = file[5];
        int colourLength = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(8));
        // Compared as a subtraction, so a broken length can't overflow past the check.
        if (colourLength < 0 || colourLength > file.Length - HeaderSize) throw new InvalidDataException("The joined colour pack tile is cut short.");
        byte[] colour = (flags & HasColour) != 0 ? file.AsSpan(HeaderSize, colourLength).ToArray() : null;
        byte[] detail = (flags & HasDetail) != 0 ? file.AsSpan(HeaderSize + colourLength).ToArray() : null;
        return (colour, detail);
    }

    /// <summary>True if the map folder's colour pack is a joined one.</summary>
    public static bool IsJoined(string map) => Tiles(Path.Combine(map, ColourPack.ColourFolder)).Count > 0;

    private static List<TileId> Tiles(string pack) =>
        PackIndex.Read(pack, Extension) ?? PackIndex.Scan(pack, Extension).ToList();

    public static int Run(IEnumerable<string> maps)
    {
        foreach (string map in maps) SplitMap(Path.GetFullPath(map).TrimEnd('\\', '/'));
        return 0;
    }

    private static void SplitMap(string map)
    {
        var timer = Stopwatch.StartNew();
        string joined = Path.Combine(map, ColourPack.ColourFolder);
        string detail = Path.Combine(map, ColourPack.DetailFolder);
        string kept = Path.Combine(map, KeptName);
        List<TileId> tiles = Tiles(joined);
        if (tiles.Count == 0)
        {
            Console.WriteLine($"{map}: no joined colour pack ({Extension} tiles in {ColourPack.ColourFolder}); nothing to split.");
            return;
        }
        if (Directory.Exists(detail)) throw new IOException($"{detail} already exists; move it aside before splitting the colour pack.");
        if (Directory.Exists(kept)) throw new IOException($"{kept} already exists from an earlier split; delete it first.");

        string colourStaging = joined + ".new", detailStaging = detail + ".new";
        foreach (string folder in new[] { colourStaging, detailStaging })
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            Directory.CreateDirectory(folder);
        }

        var colourTiles = new System.Collections.Concurrent.ConcurrentBag<TileId>();
        var detailTiles = new System.Collections.Concurrent.ConcurrentBag<TileId>();
        long colourBytes = 0, detailBytes = 0;
        Parallel.ForEach(tiles, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, id =>
        {
            var (colour, pattern) = Split(File.ReadAllBytes(Path.Combine(joined, id.PathWith(Extension))));
            if (colour != null)
            {
                Write(colourStaging, id, SurfaceTile.ColourExtension, colour);
                colourTiles.Add(id);
                Interlocked.Add(ref colourBytes, colour.Length);
            }
            if (pattern != null)
            {
                Write(detailStaging, id, SurfaceTile.DetailExtension, pattern);
                detailTiles.Add(id);
                Interlocked.Add(ref detailBytes, pattern.Length);
            }
        });

        PackIndex.Write(colourStaging, SurfaceTile.ColourExtension, ColourPack.Sorted(colourTiles));
        PackIndex.Write(detailStaging, SurfaceTile.DetailExtension, ColourPack.Sorted(detailTiles));

        // Everything that isn't a tile (cover_colours.png, the seasons and snow folders) stays
        // with the distant colour. Copied, so the kept joined pack stays whole.
        foreach (string file in Directory.EnumerateFiles(joined))
        {
            string name = Path.GetFileName(file);
            if (OldIndexes.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
            File.Copy(file, Path.Combine(colourStaging, name), true);
        }
        foreach (string folder in Directory.EnumerateDirectories(joined))
        {
            string name = Path.GetFileName(folder);
            if (int.TryParse(name, out _)) continue;
            CopyFolder(folder, Path.Combine(colourStaging, name));
            Console.WriteLine($"  kept {name}/ with the distant colour");
        }

        ColourPack.Move(joined, kept);
        ColourPack.Move(colourStaging, joined);
        ColourPack.Move(detailStaging, detail);
        Console.WriteLine($"{map}: {tiles.Count} joined tiles split into {colourTiles.Count} colour tiles ({colourBytes / 1048576.0:F1} MB) " +
                          $"and {detailTiles.Count} detail tiles ({detailBytes / 1048576.0:F1} MB) in {timer.Elapsed.TotalSeconds:F0} s. " +
                          $"The joined pack is kept as {KeptName}; delete it once the map looks right.");
    }

    private static void Write(string pack, TileId id, string extension, byte[] bytes)
    {
        string path = Path.Combine(pack, id.PathWith(extension));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }

    private static void CopyFolder(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (string file in Directory.EnumerateFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)), true);
        foreach (string folder in Directory.EnumerateDirectories(from)) CopyFolder(folder, Path.Combine(to, Path.GetFileName(folder)));
    }
}
