using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Tns.Tools.Terrain;

/// <summary>
/// A colour picture of the world in plain latitude/longitude, read a pixel at a time. Pixel
/// (0, 0) is the north-west corner of the world; x runs east and wraps round, y runs south.
/// </summary>
public interface IWorldPicture
{
    /// <summary>Pixels per degree.</summary>
    double PerDegree { get; }

    /// <summary>The sRGB colour of a pixel, or false where the picture has nothing.</summary>
    bool TryGet(long x, long y, out byte r, out byte g, out byte b);
}

/// <summary>A whole-world picture held in memory, such as the 21600 x 10800 Blue Marble.</summary>
public sealed class ImagePicture : IWorldPicture
{
    private readonly byte[] _rgb;
    private readonly int _width, _height;

    public ImagePicture(byte[] rgb, int width, int height)
    {
        _rgb = rgb;
        _width = width;
        _height = height;
    }

    public double PerDegree => _width / 360.0;

    public bool TryGet(long x, long y, out byte r, out byte g, out byte b)
    {
        r = g = b = 0;
        if (y < 0 || y >= _height) return false;
        x = ((x % _width) + _width) % _width;
        long at = (y * _width + x) * 3;
        r = _rgb[at];
        g = _rgb[at + 1];
        b = _rgb[at + 2];
        return true;
    }
}

/// <summary>
/// Sharper pictures of parts of the world, such as the 500 m Blue Marble tiles, read from disk
/// as needed; anywhere they do not cover, a coarser whole-world picture.
///
/// Each part is three single-band GeoTIFFs in plain latitude/longitude, named NAME_r.tif,
/// NAME_g.tif and NAME_b.tif (convert a JPEG with gdal_translate -b 1, -b 2, -b 3, giving
/// its bounds with -a_ullr west north east south). A part with only NAME_r.tif is grey: its one
/// band is read as red, green and blue (terrain s2detail writes these); one with NAME_r.tif and
/// NAME_g.tif only reads green as blue too (terrain s2mid: a correction and its weight). All parts
/// must have the same pixel size.
/// </summary>
public sealed class TiledPicture : IWorldPicture, IDisposable
{
    private sealed record Part(double West, double North, double East, double South, TiffFile R, TiffFile G, TiffFile B);

    private readonly List<Part> _parts = new();
    // The parts touching each whole degree, so a lookup among thousands of parts checks only a few.
    private readonly Dictionary<(int Lat, int Lon), List<Part>> _byDegree = new();
    private readonly IWorldPicture _fallback;
    private readonly BlockCache _cache;
    private readonly double _fallbackRatio;

    public double PerDegree { get; }

    public TiledPicture(string folder, IWorldPicture fallback, BlockCache cache)
    {
        _fallback = fallback;
        _cache = cache;
        foreach (string red in Directory.EnumerateFiles(folder, "*_r.tif").OrderBy(p => p))
        {
            string stem = red[..^"_r.tif".Length];
            TiffFile r = TiffFile.Open(red);
            bool grey = !File.Exists(stem + "_g.tif");
            TiffFile g = grey ? r : TiffFile.Open(stem + "_g.tif");
            TiffFile b = grey ? r : File.Exists(stem + "_b.tif") ? TiffFile.Open(stem + "_b.tif") : g;
            if (!r.HasGeoreference) throw new InvalidDataException($"{red} has no position; give it one with gdal_translate -a_ullr.");
            double west = r.OriginX, north = r.OriginY;
            var part = new Part(west, north, west + r.Width * r.PixelSizeX, north - r.Height * r.PixelSizeY, r, g, b);
            _parts.Add(part);
            for (int lat = (int)Math.Floor(part.South); lat < (int)Math.Ceiling(part.North); lat++)
                for (int lon = (int)Math.Floor(part.West); lon < (int)Math.Ceiling(part.East); lon++)
                {
                    if (!_byDegree.TryGetValue((lat, lon), out var list)) _byDegree[(lat, lon)] = list = new List<Part>();
                    list.Add(part);
                }
        }

        if (_parts.Count == 0) throw new InvalidDataException($"No sharp pictures (*_r.tif, *_g.tif, *_b.tif) in {folder}.");
        PerDegree = Math.Round(1.0 / _parts[0].R.PixelSizeX);
        _fallbackRatio = fallback == null ? 0 : fallback.PerDegree / PerDegree;
    }

    public int PartCount => _parts.Count;

    public bool TryGet(long x, long y, out byte r, out byte g, out byte b)
    {
        double longitude = -180.0 + (x + 0.5) / PerDegree;
        longitude = ((longitude + 180.0) % 360.0 + 360.0) % 360.0 - 180.0;
        double latitude = 90.0 - (y + 0.5) / PerDegree;
        // A latitude on a whole degree belongs to the part below it (parts take (south, north]).
        int cellLat = (int)Math.Ceiling(latitude) - 1, cellLon = (int)Math.Floor(longitude);
        if (_byDegree.TryGetValue((cellLat, cellLon), out var parts))
        foreach (Part part in parts)
        {
            if (longitude < part.West || longitude >= part.East || latitude > part.North || latitude <= part.South) continue;
            int px = Math.Clamp((int)((longitude - part.West) * PerDegree), 0, part.R.Width - 1);
            int py = Math.Clamp((int)((part.North - latitude) * PerDegree), 0, part.R.Height - 1);
            r = Read(part.R, px, py);
            g = Read(part.G, px, py);
            b = Read(part.B, px, py);
            return true;
        }

        if (_fallback != null)
            return _fallback.TryGet((long)Math.Floor(x * _fallbackRatio), (long)Math.Floor(y * _fallbackRatio), out r, out g, out b);
        r = g = b = 0;
        return false;
    }

    public void Dispose()
    {
        foreach (var part in _parts)
        {
            part.R.Dispose();
            if (part.G != part.R) part.G.Dispose();
            if (part.B != part.R && part.B != part.G) part.B.Dispose();
        }
    }

    // The blocks each thread used last, a few per thread: the shared cache takes a lock, and asking
    // it for every pixel of every band had the detail bake's threads mostly waiting on each other.
    private const int Recent = 8;
    [ThreadStatic] private static TiffFile[] _recentFile;
    [ThreadStatic] private static int[] _recentIndex;
    [ThreadStatic] private static float[][] _recentBlock;
    [ThreadStatic] private static int _recentNext;

    private byte Read(TiffFile file, int x, int y)
    {
        int column = x / file.BlockWidth, row = y / file.BlockHeight;
        int index = row * file.BlocksAcross + column;
        _recentFile ??= new TiffFile[Recent];
        _recentIndex ??= new int[Recent];
        _recentBlock ??= new float[Recent][];
        float[] block = null;
        for (int i = 0; i < Recent; i++)
        {
            if (ReferenceEquals(_recentFile[i], file) && _recentIndex[i] == index)
            {
                block = _recentBlock[i];
                break;
            }
        }

        if (block == null)
        {
            block = _cache.Get(file, index);
            int slot = _recentNext;
            _recentNext = (slot + 1) % Recent;
            _recentFile[slot] = file;
            _recentIndex[slot] = index;
            _recentBlock[slot] = block;
        }

        return (byte)Math.Clamp(block[(y - row * file.BlockHeight) * file.BlockWidth + (x - column * file.BlockWidth)], 0f, 255f);
    }
}

/// <summary>
/// Several pictures of the same grid (months of Blue Marble), each pixel taken whole from the
/// picture whose brightness there is the median of all of them: seams, haze and dust that are in
/// only a few of the pictures drop out, and no colour is made up by mixing channels.
/// </summary>
public sealed class MedianPicture : IWorldPicture
{
    private readonly List<IWorldPicture> _pictures;

    public MedianPicture(List<IWorldPicture> pictures) => _pictures = pictures;

    public double PerDegree => _pictures[0].PerDegree;

    public bool TryGet(long x, long y, out byte r, out byte g, out byte b)
    {
        Span<int> bright = stackalloc int[8];
        Span<int> order = stackalloc int[8];
        Span<byte> rs = stackalloc byte[8], gs = stackalloc byte[8], bs = stackalloc byte[8];
        int n = 0;
        for (int i = 0; i < _pictures.Count && n < 8; i++)
        {
            if (!_pictures[i].TryGet(x, y, out rs[n], out gs[n], out bs[n])) continue;
            bright[n] = rs[n] * 3 + gs[n] * 6 + bs[n];
            order[n] = n;
            n++;
        }

        r = g = b = 0;
        if (n == 0) return false;
        for (int i = 1; i < n; i++)
        {
            for (int j = i; j > 0 && bright[order[j]] < bright[order[j - 1]]; j--) (order[j], order[j - 1]) = (order[j - 1], order[j]);
        }

        int m = order[(n - 1) / 2];
        r = rs[m];
        g = gs[m];
        b = bs[m];
        return true;
    }
}
