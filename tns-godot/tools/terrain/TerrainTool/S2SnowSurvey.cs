using System;
using System.Collections.Concurrent;
using System.IO;
using Tns.Core.Terrain;

namespace Tns.Tools.Terrain;

/// <summary>Checks older detail bakes against their RGB source before accepting high-scoring tiles.</summary>
internal sealed class S2SnowSurvey
{
    private const int Step = 10, Cells = S2Detail.Size / Step, Stride = Cells + 1;
    private readonly string _folder;
    private readonly ConcurrentDictionary<(int Lat, int Lon), Lazy<Square>> _squares = new();
    private sealed record Square(int[] Known, int[] Snow);

    public S2SnowSurvey(string folder)
    {
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException(folder);
        _folder = folder;
    }

    public double? Fraction(TileId tile)
    {
        int known = 0, snow = 0;
        for (int lat = (int)Math.Floor(tile.South); lat < tile.North; lat++)
        {
            for (int lon = (int)Math.Floor(tile.West); lon < tile.East; lon++)
            {
                Square square = _squares.GetOrAdd((lat, lon), key => new Lazy<Square>(() => Read(key.Lat, key.Lon))).Value;
                if (square == null) continue;
                int x0 = Index(tile.West - lon), x1 = Index(tile.East - lon);
                int y0 = Index(lat + 1 - tile.North), y1 = Index(lat + 1 - tile.South);
                known += Count(square.Known, x0, y0, x1, y1);
                snow += Count(square.Snow, x0, y0, x1, y1);
            }
        }
        return known == 0 ? null : snow / (double)known;
    }

    private static int Index(double fraction) => Math.Clamp((int)Math.Ceiling(fraction * Cells - 0.5), 0, Cells);

    private static int Count(int[] sum, int x0, int y0, int x1, int y1) =>
        sum[y1 * Stride + x1] - sum[y0 * Stride + x1] - sum[y1 * Stride + x0] + sum[y0 * Stride + x0];

    private Square Read(int lat, int lon)
    {
        float[][] bands = S2Detail.ReadBands(_folder, lat, lon);
        if (bands == null) return null;
        var known = new int[Stride * Stride];
        var snow = new int[Stride * Stride];
        for (int y = 0; y < Cells; y++)
        {
            int rowKnown = 0, rowSnow = 0;
            int yt = y * Step + Step / 2;
            var mask = S2SnowMask.AtLatitude(lat + 1f - (yt + 0.5f) / S2Detail.Size);
            for (int x = 0; x < Cells; x++)
            {
                int i = yt * S2Detail.Size + x * Step + Step / 2;
                float r = bands[0][i], g = bands[1][i], b = bands[2][i];
                if (r > 0 && g > 0 && b > 0)
                {
                    rowKnown++;
                    if (mask.Matches(r, g, b)) rowSnow++;
                }
                int above = y * Stride + x + 1;
                known[above + Stride] = known[above] + rowKnown;
                snow[above + Stride] = snow[above] + rowSnow;
            }
        }
        return new(known, snow);
    }
}
