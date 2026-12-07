using System;
using System.Buffers.Binary;
using System.IO;

namespace Tns.Core.Terrain;

/// <summary>
/// One tile of the colour pack (.tnsg): everything about how the land looks, in one file, so the
/// map needs four packs (heights, cover, water, colour). It holds up to two surface tiles
/// (SurfaceTile) one after the other:
///
///   the distant colour (as a .tnsc tile): red, green, blue of the land and the water's tone;
///   the pattern (as a .tnsr tile): how much lighter or darker, and in what tint, the ground is
///   than its kinds' colours, as red, green and blue multipliers x 128.
///
/// Up close the game draws the land cover kind by kind, each kind in its measured colour from
/// cover_colours.png in the same folder, and multiplies in the pattern; far away it shows the
/// distant colour times the same pattern, so zooming sharpens the map without shifting it.
///
/// Each half keeps its own tile tree: the colour stops where the colour is smooth, the pattern
/// where the pattern is, and a file holds only the halves baked for that tile. Where a half is
/// missing the game draws it from that half's nearest coarser tile, as with any pack. Beside
/// tiles.idx (every file) the pack has colour.idx and pattern.idx, the tiles holding each half.
///
/// File layout (little-endian): "TNSG", the version (2), flags (1: has the colour, 2: has the
/// pattern), two zero bytes, the colour's length (int32), the colour tile, then the pattern tile
/// to the end of the file.
/// </summary>
public static class ColourPackTile
{
    public const string Extension = ".tnsg";
    public const byte Version = 2;
    public const byte HasColour = 1, HasPattern = 2;
    public const int HeaderSize = 12;

    /// <summary>Index files listing the tiles that hold each half (PackIndex format).</summary>
    public const string ColourIndex = "colour.idx", PatternIndex = "pattern.idx";

    /// <summary>One tile file from its halves; either may be null, not both.</summary>
    public static byte[] Join(byte[] colour, byte[] pattern)
    {
        if (colour == null && pattern == null) throw new ArgumentException("A colour pack tile needs a colour, a pattern or both.");
        int colourLength = colour?.Length ?? 0, patternLength = pattern?.Length ?? 0;
        var file = new byte[HeaderSize + colourLength + patternLength];
        "TNSG"u8.CopyTo(file);
        file[4] = Version;
        file[5] = (byte)((colour != null ? HasColour : 0) | (pattern != null ? HasPattern : 0));
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(8), colourLength);
        colour?.CopyTo(file, HeaderSize);
        pattern?.CopyTo(file, HeaderSize + colourLength);
        return file;
    }

    /// <summary>Which halves a file holds (HasColour, HasPattern), from its first HeaderSize bytes.</summary>
    public static byte Flags(ReadOnlySpan<byte> header)
    {
        if (header.Length < HeaderSize || !header[..4].SequenceEqual("TNSG"u8))
            throw new InvalidDataException("Not a colour pack tile (missing TNSG header).");
        if (header[4] != Version)
            throw new InvalidDataException($"Colour pack tile version {header[4]}; this game reads version {Version}. Join the pack again with terrain colourpack.");
        return header[5];
    }

    /// <summary>Which halves the file at a path holds.</summary>
    public static byte FlagsOf(string path)
    {
        Span<byte> header = stackalloc byte[HeaderSize];
        using FileStream stream = File.OpenRead(path);
        stream.ReadExactly(header);
        return Flags(header);
    }

    /// <summary>The colour tile's bytes and the pattern tile's bytes; null for a half the file lacks.</summary>
    public static (byte[] Colour, byte[] Pattern) Split(byte[] file) => (Part(file, HasColour), Part(file, HasPattern));

    /// <summary>One half's bytes (HasColour or HasPattern), or null if the file lacks it.</summary>
    public static byte[] Part(byte[] file, byte half)
    {
        byte flags = Flags(file);
        int colourLength = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(8));
        // Compared as a subtraction, so a broken length can't overflow past the check.
        if (colourLength < 0 || colourLength > file.Length - HeaderSize) throw new InvalidDataException("The colour pack tile is cut short.");
        if ((flags & half) == 0) return null;
        return half == HasColour
            ? file.AsSpan(HeaderSize, colourLength).ToArray()
            : file.AsSpan(HeaderSize + colourLength).ToArray();
    }
}
