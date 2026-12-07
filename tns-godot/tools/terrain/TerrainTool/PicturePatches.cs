using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;

namespace Tns.Tools.Terrain;

/// <summary>
/// Hand-made fixes to the colour picture, kept apart from it: the original Blue Marble files are
/// never changed. Each patch is a PNG cut from one of the pictures (the 2 km one or the 500 m one)
/// with a file beside it saying where it sits in that picture's pixel grid:
///
///   pará_band_1.png
///   pará_band_1.json   { "picture": "500m", "x": 30480, "y": 22992 }
///
/// x and y are the pixel of the patch's top-left corner, counted from 180° W and 90° N, at 240
/// pixels a degree for "500m" and 60 for "2km". Transparent pixels (alpha 0) are not patched, so a
/// patch can have any shape; partly transparent ones are blended. Where patches overlap, the later
/// file name wins. `terrain picture ... --export` cuts a patch out to edit, and `terrain band`
/// makes one that evens out a strip of the picture.
/// </summary>
public sealed class PicturePatches
{
    public sealed class Patch
    {
        public string Name;
        public string Picture;
        public int PerDegree;
        public long X, Y;
        public int Width, Height;
        public byte[] Rgb, Alpha;

        public double West => X / (double)PerDegree - 180.0;
        public double North => 90.0 - Y / (double)PerDegree;
        public double East => (X + Width) / (double)PerDegree - 180.0;
        public double South => 90.0 - (Y + Height) / (double)PerDegree;
    }

    public List<Patch> All { get; } = new();

    public static PicturePatches Load(string folder)
    {
        var patches = new PicturePatches();
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return patches;
        // In order of name, so later ones lie over earlier ones, but the deblocking patches last of
        // all: they're made from the picture with every other patch laid over it (Deblock).
        foreach (string json in Directory.EnumerateFiles(folder, "*.json")
                     .OrderBy(p => Path.GetFileName(p).StartsWith(Deblock.Prefix, StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                     .ThenBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            string png = Path.ChangeExtension(json, ".png");
            if (!File.Exists(png)) continue;
            using var doc = JsonDocument.Parse(File.ReadAllText(json));
            string picture = doc.RootElement.GetProperty("picture").GetString();
            int perDegree = picture == "500m" ? 240 : picture == "2km" ? 60 : throw new InvalidDataException($"{json}: \"picture\" must be \"500m\" or \"2km\".");
            byte[] rgb = PngImage.ReadRgb(png, out int w, out int h, out byte[] alpha);
            patches.All.Add(new Patch
            {
                Name = Path.GetFileNameWithoutExtension(png),
                Picture = picture,
                PerDegree = perDegree,
                X = doc.RootElement.GetProperty("x").GetInt64(),
                Y = doc.RootElement.GetProperty("y").GetInt64(),
                Width = w,
                Height = h,
                Rgb = rgb,
                Alpha = alpha,
            });
        }

        return patches;
    }

    /// <summary>Writes a patch: an RGBA PNG and its position file.</summary>
    public static void Save(string folder, string name, string picture, long x, long y, int width, int height, byte[] rgb, byte[] alpha)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, name + ".json"),
            $"{{ \"picture\": \"{picture}\", \"x\": {x.ToString(CultureInfo.InvariantCulture)}, \"y\": {y.ToString(CultureInfo.InvariantCulture)} }}\n");
        WriteRgba(Path.Combine(folder, name + ".png"), width, height, rgb, alpha);
    }

    public static void WriteRgba(string path, int width, int height, byte[] rgb, byte[] alpha)
    {
        using var file = File.Create(path);
        file.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(0), width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        header[9] = 6; // RGBA
        Chunk(file, "IHDR", header);
        using var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true))
        {
            var row = new byte[width * 4];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    long i = (long)y * width + x;
                    row[x * 4] = rgb[i * 3];
                    row[x * 4 + 1] = rgb[i * 3 + 1];
                    row[x * 4 + 2] = rgb[i * 3 + 2];
                    row[x * 4 + 3] = alpha == null ? (byte)255 : alpha[i];
                }

                zlib.WriteByte(0);
                zlib.Write(row);
            }
        }

        Chunk(file, "IDAT", packed.ToArray());
        Chunk(file, "IEND", Array.Empty<byte>());
    }

    private static void Chunk(Stream stream, string type, byte[] data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        stream.Write(number);
        var typed = new byte[4 + data.Length];
        for (int i = 0; i < 4; i++) typed[i] = (byte)type[i];
        data.CopyTo(typed, 4);
        stream.Write(typed);
        BinaryPrimitives.WriteUInt32BigEndian(number, Crc(typed));
        stream.Write(number);
    }

    private static uint Crc(byte[] data)
    {
        uint c = 0xFFFFFFFFu;
        foreach (byte b in data)
        {
            c ^= b;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
        }

        return c ^ 0xFFFFFFFFu;
    }
}

/// <summary>
/// A picture with patches laid over it (PicturePatches). For the 2 km picture, the 500 m patches
/// count too: a 2 km pixel under one is scaled by how much the patch changed the 4 x 4 pixels of the
/// 500 m picture under it, so the map doesn't go back to the old colour when zoomed out.
/// </summary>
public sealed class PatchedPicture : IWorldPicture
{
    private readonly IWorldPicture _inner;
    private readonly List<PicturePatches.Patch> _own;
    private readonly List<PicturePatches.Patch> _finer;
    private readonly IWorldPicture _finerOriginal;
    private readonly HashSet<(int, int)> _cells = new();

    public double PerDegree => _inner.PerDegree;

    /// <param name="finerOriginal">The unpatched finer picture, for scaling by the finer patches; null for none.</param>
    public PatchedPicture(IWorldPicture inner, PicturePatches patches, IWorldPicture finerOriginal = null)
    {
        _inner = inner;
        int perDegree = (int)Math.Round(inner.PerDegree);
        _own = patches.All.Where(p => p.PerDegree == perDegree).ToList();
        _finer = finerOriginal == null ? new() : patches.All.Where(p => p.PerDegree == (int)Math.Round(finerOriginal.PerDegree)).ToList();
        _finerOriginal = finerOriginal;
        foreach (var p in _own.Concat(_finer))
        {
            for (int lat = (int)Math.Floor(p.South); lat <= (int)Math.Floor(p.North); lat++)
            {
                for (int lon = (int)Math.Floor(p.West); lon <= (int)Math.Floor(p.East); lon++) _cells.Add((lat, lon));
            }
        }
    }

    public int Count => _own.Count + _finer.Count;

    public bool TryGet(long x, long y, out byte r, out byte g, out byte b)
    {
        if (!_inner.TryGet(x, y, out r, out g, out b)) return false;
        if (_cells.Count == 0) return true;
        double per = PerDegree;
        int lat = (int)Math.Floor(90.0 - (y + 0.5) / per), lon = (int)Math.Floor((x + 0.5) / per - 180.0);
        if (!_cells.Contains((lat, lon))) return true;

        // Coarser picture: scale by what the finer patches did to the pixels under this one.
        if (_finer.Count > 0)
        {
            int k = (int)Math.Round(_finerOriginal.PerDegree / per);
            double before0 = 0, before1 = 0, before2 = 0, after0 = 0, after1 = 0, after2 = 0;
            bool touched = false;
            for (int dy = 0; dy < k; dy++)
            {
                for (int dx = 0; dx < k; dx++)
                {
                    long fx = x * k + dx, fy = y * k + dy;
                    if (!_finerOriginal.TryGet(fx, fy, out byte or, out byte og, out byte ob)) continue;
                    double ar = or, ag = og, ab = ob;
                    foreach (var p in _finer)
                    {
                        if (!Apply(p, fx, fy, ref ar, ref ag, ref ab)) continue;
                        touched = true;
                    }

                    before0 += ColourTable.SrgbToLinear[or]; before1 += ColourTable.SrgbToLinear[og]; before2 += ColourTable.SrgbToLinear[ob];
                    after0 += ColourTable.SrgbToLinear[(byte)Math.Clamp(Math.Round(ar), 0, 255)];
                    after1 += ColourTable.SrgbToLinear[(byte)Math.Clamp(Math.Round(ag), 0, 255)];
                    after2 += ColourTable.SrgbToLinear[(byte)Math.Clamp(Math.Round(ab), 0, 255)];
                }
            }

            if (touched)
            {
                r = Scale(r, before0 > 0 ? after0 / before0 : 1);
                g = Scale(g, before1 > 0 ? after1 / before1 : 1);
                b = Scale(b, before2 > 0 ? after2 / before2 : 1);
            }
        }

        double fr = r, fg = g, fb = b;
        bool any = false;
        foreach (var p in _own) any |= Apply(p, x, y, ref fr, ref fg, ref fb);
        if (any)
        {
            r = (byte)Math.Clamp(Math.Round(fr), 0, 255);
            g = (byte)Math.Clamp(Math.Round(fg), 0, 255);
            b = (byte)Math.Clamp(Math.Round(fb), 0, 255);
        }

        return true;
    }

    private static bool Apply(PicturePatches.Patch p, long x, long y, ref double r, ref double g, ref double b)
    {
        long px = x - p.X, py = y - p.Y;
        if (px < 0 || py < 0 || px >= p.Width || py >= p.Height) return false;
        long i = py * p.Width + px;
        byte a = p.Alpha[i];
        if (a == 0) return false;
        double t = a / 255.0;
        r += (p.Rgb[i * 3] - r) * t;
        g += (p.Rgb[i * 3 + 1] - g) * t;
        b += (p.Rgb[i * 3 + 2] - b) * t;
        return true;
    }

    /// <summary>An sRGB value scaled in linear light.</summary>
    private static byte Scale(byte v, double factor)
    {
        double linear = ColourTable.SrgbToLinear[v] * factor;
        double s = linear <= 0.0031308 ? linear * 12.92 : 1.055 * Math.Pow(linear, 1 / 2.4) - 0.055;
        return (byte)Math.Clamp(Math.Round(s * 255), 0, 255);
    }
}
