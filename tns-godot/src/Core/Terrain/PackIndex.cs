using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace Tns.Core.Terrain;

/// <summary>
/// A list of the tiles in a pack, saved in the pack folder as tiles.idx, so the game needn't list
/// every folder of the pack when it starts. A pack of 100,000 tiles is 100,000 files in thousands
/// of folders, and listing them took seconds whenever Windows didn't have the folders in memory
/// (the first start after a bake, say). The index is one small file.
///
/// The bakers write it when they finish and delete it when they start, so a bake that stops
/// halfway can't leave an index that lists the wrong tiles. A pack without one (a mod made by hand)
/// is listed folder by folder as before; "terrain index" writes one for any pack.
///
/// The file: "TNSI", a version byte, the tile extension (a length byte and ASCII), the number of
/// tiles (int32), then each tile as level (byte), x and y (int32 each), all little-endian.
/// </summary>
public static class PackIndex
{
    public const string FileName = "tiles.idx";
    private const byte Version = 1;

    public static string PathIn(string pack) => Path.Combine(pack, FileName);

    /// <summary>Removes a pack's index, before its tiles change.</summary>
    public static void Delete(string pack)
    {
        string path = PathIn(pack);
        if (File.Exists(path)) File.Delete(path);
    }

    /// <summary>Lists a pack's tiles from its folders and saves the index. Returns how many tiles it lists.</summary>
    public static int Write(string pack, string extension) => Write(pack, extension, new List<TileId>(Scan(pack, extension)), FileName);

    /// <summary>
    /// Saves a list of tiles under another name in the pack folder, such as the colour pack's
    /// colour.idx and pattern.idx (the tiles holding each half). Returns how many it lists.
    /// </summary>
    public static int Write(string pack, string extension, IReadOnlyCollection<TileId> tiles, string fileName)
    {
        using var stream = new MemoryStream(16 + tiles.Count * 9);
        stream.Write("TNSI"u8);
        stream.WriteByte(Version);
        stream.WriteByte((byte)extension.Length);
        foreach (char c in extension) stream.WriteByte((byte)c);
        Span<byte> buffer = stackalloc byte[9];
        BinaryPrimitives.WriteInt32LittleEndian(buffer, tiles.Count);
        stream.Write(buffer[..4]);
        foreach (TileId id in tiles)
        {
            buffer[0] = (byte)id.Level;
            BinaryPrimitives.WriteInt32LittleEndian(buffer[1..], id.X);
            BinaryPrimitives.WriteInt32LittleEndian(buffer[5..], id.Y);
            stream.Write(buffer);
        }

        // Written beside the pack and moved into place, so a reader never sees half a file.
        string path = Path.Combine(pack, fileName), part = path + ".part";
        File.WriteAllBytes(part, stream.ToArray());
        File.Move(part, path, overwrite: true);
        return tiles.Count;
    }

    /// <summary>The tiles a pack's index lists, or null if it has none (or one for other tiles).</summary>
    public static List<TileId> Read(string pack, string extension, string fileName = FileName)
    {
        string path = Path.Combine(pack, fileName);
        if (!File.Exists(path)) return null;
        byte[] data = File.ReadAllBytes(path);
        if (data.Length < 10 || !data.AsSpan(0, 4).SequenceEqual("TNSI"u8) || data[4] != Version) return null;
        int length = data[5];
        if (data.Length < 6 + length + 4) return null;
        string stored = System.Text.Encoding.ASCII.GetString(data, 6, length);
        if (!string.Equals(stored, extension, StringComparison.OrdinalIgnoreCase)) return null;
        int at = 6 + length;
        int count = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at));
        at += 4;
        if (count < 0 || data.Length != at + count * 9) return null;
        var tiles = new List<TileId>(count);
        for (int i = 0; i < count; i++, at += 9)
        {
            tiles.Add(new TileId(data[at], BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at + 1)), BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at + 5))));
        }

        return tiles;
    }

    /// <summary>The tiles in a pack's folders: level/x/y files with the extension.</summary>
    public static IEnumerable<TileId> Scan(string pack, string extension)
    {
        if (!Directory.Exists(pack)) yield break;
        foreach (string levelFolder in Directory.EnumerateDirectories(pack))
        {
            if (!int.TryParse(Path.GetFileName(levelFolder), out int level)) continue;
            foreach (string columnFolder in Directory.EnumerateDirectories(levelFolder))
            {
                if (!int.TryParse(Path.GetFileName(columnFolder), out int x)) continue;
                foreach (string file in Directory.EnumerateFiles(columnFolder, "*" + extension))
                {
                    if (!int.TryParse(Path.GetFileNameWithoutExtension(file), out int y)) continue;
                    var id = new TileId(level, x, y);
                    if (id.IsValid) yield return id;
                }
            }
        }
    }
}
