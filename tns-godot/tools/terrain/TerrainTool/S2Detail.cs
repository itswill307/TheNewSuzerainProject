using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Tns.Tools.Terrain;

/// <summary>
/// Turns the downloaded Sentinel-2 squares (download_s2_squares.ps1) into the finer detail a
/// surface recipe reads as detailFineImages:
///
///   terrain s2detail &lt;surface recipe&gt; &lt;sentinel2_squares folder&gt; &lt;output folder&gt; [--threads N]
///
/// For each square, CODE_r.tif (one band, 750 x 750, the land cover's own grid): the light and
/// dark of the ground within its kind, as a ratio byte (128 + 64 log2 ratio, so 128 is no
/// change): each pixel's brightness over the mean brightness of the pixels of its own kind within
/// about 2 km (13 x 13 pixels), clamped to half and double. Only brightness: the months give the
/// colour. The edges between kinds, which the land cover already draws, add nothing, so the detail
/// cannot smear them (the first test, which used Sentinel-2 as a picture, did).
///
/// Pixels flagged as water or snow, or with fewer than 20 of their kind round them, are 0, no data.
/// Snow includes bright patches in the Sentinel-2 composite. The bake counts 128 as "no change"
/// and leaves 0 out. The window reaches
/// into neighbouring squares that are on disk, so squares join without a seam; towards a
/// neighbour that is not, the ratio fades to 1 over the last 4 km. Also writes squares.csv, the
/// squares done, for the recipe's detailFineSquares.
/// </summary>
public static class S2Detail
{
    internal const int Size = 750;
    private const int Radius = 6, MinSame = 20, Fade = 26;

    public static int Run(SurfaceRecipe recipe, string input, string output, int threads)
    {
        using var cover = new LandCover(recipe.Resolve(recipe.LandCover), 2L << 30);
        if (cover.PixelsPerDegree != Size) throw new InvalidDataException($"The land cover is {cover.PixelsPerDegree} pixels per degree; the Sentinel-2 squares are {Size}.");
        Directory.CreateDirectory(output);
        var squares = new HashSet<(int Lat, int Lon)>();
        foreach (string path in Directory.EnumerateFiles(input, "*_b.tif"))
        {
            string code = Path.GetFileName(path)[..7];
            int lat = int.Parse(code[1..3], CultureInfo.InvariantCulture) * (code[0] == 'S' ? -1 : 1);
            int lon = int.Parse(code[4..7], CultureInfo.InvariantCulture) * (code[3] == 'W' ? -1 : 1);
            squares.Add((lat, lon));
        }

        Console.WriteLine($"  {squares.Count} Sentinel-2 squares in {input}");
        int done = 0;
        Parallel.ForEach(squares, new ParallelOptions { MaxDegreeOfParallelism = threads }, square =>
        {
            var (lat, lon) = square;
            const int w = Size + 2 * Radius;
            var lum = new float[w * w];
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    int nlat = lat - dy, nlon = (lon + dx + 540) % 360 - 180;
                    if (!squares.Contains((nlat, nlon))) continue;
                    // Only the part of the neighbour inside the window.
                    int x0 = dx < 0 ? Size - Radius : 0, x1 = dx > 0 ? Radius : Size;
                    int y0 = dy < 0 ? Size - Radius : 0, y1 = dy > 0 ? Radius : Size;
                    float[] l = Luminance(input, nlat, nlon);
                    if (l == null) continue;
                    for (int y = y0; y < y1; y++)
                    {
                        int wy = y + dy * Size + Radius;
                        for (int x = x0; x < x1; x++)
                        {
                            int wx = x + dx * Size + Radius;
                            lum[wy * w + wx] = l[y * Size + x];
                        }
                    }
                }

            var kinds = new byte[w * w];
            cover.Read((long)(lon + 180) * Size - Radius, (long)(89 - lat) * Size - Radius, w, w, kinds);
            float[] ratio = S2Rank.WithinKind(lum, kinds, w, w, Radius, MinSame);

            bool north = squares.Contains((lat + 1, lon)), south = squares.Contains((lat - 1, lon));
            bool west = squares.Contains((lat, (lon + 359 + 180) % 360 - 180)), east = squares.Contains((lat, (lon + 1 + 180) % 360 - 180));
            var bytes = new byte[Size * Size];
            for (int y = 0; y < Size; y++)
                for (int x = 0; x < Size; x++)
                {
                    float v = ratio[(y + Radius) * w + x + Radius];
                    if (float.IsNaN(v)) { bytes[y * Size + x] = 0; continue; }
                    float fade = 1f;
                    if (!north) fade = Math.Min(fade, (y + 0.5f) / Fade);
                    if (!south) fade = Math.Min(fade, (Size - y - 0.5f) / Fade);
                    if (!west) fade = Math.Min(fade, (x + 0.5f) / Fade);
                    if (!east) fade = Math.Min(fade, (Size - x - 0.5f) / Fade);
                    fade = Math.Clamp(fade, 0f, 1f);
                    bytes[y * Size + x] = (byte)Math.Clamp(Math.Round(128 + 64 * v * fade), 1, 255);
                }

            TiffFile.WriteByteGeoTiff(Path.Combine(output, S2Rank.Code(lat, lon) + "_r.tif"), Size, Size, bytes, lon, lat + 1, 1.0 / Size);
            int n = Interlocked.Increment(ref done);
            if (n % 250 == 0) Console.WriteLine($"  {n} of {squares.Count}");
        });

        File.WriteAllLines(Path.Combine(output, "squares.csv"),
            new[] { "# The Sentinel-2 squares with finer detail (terrain s2detail): lat,lon of each south-west corner." }
                .Concat(squares.OrderBy(s => s.Lat).ThenBy(s => s.Lon).Select(s => $"{s.Lat},{s.Lon}")));
        Console.WriteLine($"Finer detail for {squares.Count} squares written to {output}");
        return 0;
    }

    internal static float[] Luminance(string folder, int lat, int lon)
    {
        float[][] bands = ReadBands(folder, lat, lon);
        if (bands == null) return null;

        // Use each row's latitude so the brightness threshold joins continuously across squares.
        var lum = new float[Size * Size];
        for (int y = 0; y < Size; y++)
        {
            var snow = S2SnowMask.AtLatitude(lat + 1f - (y + 0.5f) / Size);
            for (int i = y * Size; i < (y + 1) * Size; i++)
            {
                float r = bands[0][i], g = bands[1][i], b = bands[2][i];
                if (!(r > 0 && g > 0 && b > 0) || snow.Matches(r, g, b)) continue;
                lum[i] = 0.2126f * r + 0.7152f * g + 0.0722f * b;
            }
        }
        return lum;
    }

    internal static float[][] ReadBands(string folder, int lat, int lon)
    {
        string code = S2Rank.Code(lat, lon);
        var bands = new float[3][];
        var cache = new BlockCache(16L << 20);
        string[] names = { "r", "g", "b" };
        for (int c = 0; c < 3; c++)
        {
            string path = Path.Combine(folder, $"{code}_{names[c]}.tif");
            if (!File.Exists(path)) return null;
            using TiffFile file = TiffFile.Open(path);
            if (file.Width != Size || file.Height != Size) return null;
            bands[c] = new float[Size * Size];
            file.ReadWindow(0, 0, Size, Size, bands[c], cache);
        }
        return bands;
    }
}
