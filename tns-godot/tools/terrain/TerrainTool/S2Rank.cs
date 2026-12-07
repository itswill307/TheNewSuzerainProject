using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Tns.Tools.Terrain;

/// <summary>
/// Surveys every 1 x 1 degree square of land for how much light and dark its ground has within
/// each kind at about level 7 (600 m), the detail the map lacks between the 1 km pattern (to
/// level 6) and the land cover's edges between kinds (levels 7-9):
///
///   terrain s2rank &lt;surface recipe&gt; &lt;bluemarble_500m folder&gt; &lt;sentinel2_squares folder&gt; &lt;out.csv&gt; [--hyde folder] [--threads N]
///
/// For each square, from the land cover (148 m, the recipe's landCover):
/// - land: the share of the square that is land (not water, not missing);
/// - the share of each kind of ground, of the land;
/// - bm: the predictor, from Blue Marble's 500 m picture (July 2004, the whole world): each
///   pixel's brightness over the mean brightness of the pixels of its own kind within about 1 km
///   (5 x 5 pixels), as log2; the spread (root mean square) over the square's land. Water, snow
///   and pixels with too few of their kind round them are left out;
/// - use: the share of the square farmed or grazed in 1940 (HYDE 3.3 cropland + pasture), for
///   weighting where players look;
/// - where the Sentinel-2 square is on disk (download_s2_squares.ps1, CODE_r/g/b.tif, 750 x 750):
///   the truth, the same within-kind measure on Sentinel-2 at 148 m (13 x 13 pixels, about 1 km
///   each way), averaged into 4 x 4 blocks (593 m, level 7: s2_7) and 2 x 2 blocks (296 m,
///   level 8: s2_8), the spread of the block means. Averaging into blocks keeps the light and
///   dark that shows at that level and drops the speckle that would not.
/// The ranking itself (which squares to download) is fitted on this survey's squares with truth.
/// </summary>
public static class S2Rank
{
    private const int CoverPerDegree = 750, PicturePerDegree = 240;

    /// <summary>Ground steeper than this (rise over run, at 463 m) is left out: the bake fades the finer detail there.</summary>
    private const double SteepSlope = 0.15;

    public static int Run(SurfaceRecipe recipe, string blueMarble, string s2Folder, string output, string hyde, int threads)
    {
        using var cover = new LandCover(recipe.Resolve(recipe.LandCover), 2L << 30);
        if (cover.PixelsPerDegree != CoverPerDegree) throw new InvalidDataException($"The land cover is {cover.PixelsPerDegree} pixels per degree, not {CoverPerDegree}.");
        using var picture = new TiledPicture(blueMarble, null, new BlockCache(2L << 30));
        if (Math.Abs(picture.PerDegree - PicturePerDegree) > 0.5) throw new InvalidDataException($"{blueMarble} is {picture.PerDegree} pixels per degree, not {PicturePerDegree}.");
        float[] use = hyde == null ? null : HydeUse(hyde);
        string elevationPath = recipe.Resolve(recipe.Elevation.Path);
        using var elevation = new TiffFolderSource(elevationPath, new BlockCache(2L << 30), recipe.Elevation);

        var rows = new ConcurrentBag<string>();
        int done = 0, truths = 0;
        var squares = Enumerable.Range(-60, 144).SelectMany(lat => Enumerable.Range(-180, 360).Select(lon => (lat, lon))).ToList();
        Parallel.ForEach(squares, new ParallelOptions { MaxDegreeOfParallelism = threads }, square =>
        {
            var (lat, lon) = square;
            int n = Interlocked.Increment(ref done);
            if (n % 5000 == 0) Console.WriteLine($"  {n:N0} of {squares.Count:N0} squares");
            if (!cover.Covers(lon + 0.01, lat + 0.01, lon + 0.99, lat + 0.99)) return;
            var kinds = new byte[CoverPerDegree * CoverPerDegree];
            cover.Read((long)(lon + 180) * CoverPerDegree, (long)(89 - lat) * CoverPerDegree, CoverPerDegree, CoverPerDegree, kinds);
            var counts = new int[Cover.Count];
            foreach (byte k in kinds) if (k < Cover.Count) counts[k]++;
            int land = counts.Sum() - counts[Cover.Water];
            if (land < kinds.Length / 50) return;

            // Blue Marble at 240 per degree, each pixel's kind from the land cover at its centre.
            const int p = PicturePerDegree;
            var lum = new float[p * p];
            var pk = new byte[p * p];
            long px0 = (long)(lon + 180) * p, py0 = (long)(89 - lat) * p;
            for (int y = 0; y < p; y++)
                for (int x = 0; x < p; x++)
                {
                    int cx = (int)((x + 0.5) * CoverPerDegree / p), cy = (int)((y + 0.5) * CoverPerDegree / p);
                    pk[y * p + x] = kinds[cy * CoverPerDegree + cx];
                    if (picture.TryGet(px0 + x, py0 + y, out byte r, out byte g, out byte b))
                        lum[y * p + x] = 0.2126f * Lin(r) + 0.7152f * Lin(g) + 0.0722f * Lin(b);
                }

            // Steep ground is left out of both: there the bake fades the finer detail away
            // (detailFineSlopeStart/End), since the pictures' own shadows would double the game's.
            var steep = new bool[p * p];
            var h = new float[(p + 2) * (p + 2)];
            for (int y = -1; y <= p; y++)
                for (int x = -1; x <= p; x++)
                    h[(y + 1) * (p + 2) + x + 1] = elevation.TrySample(lon + (x + 0.5) / p, lat + 1 - (y + 0.5) / p, out float v) ? Math.Max(v, 0f) : 0f;
            double stepM = 111_195.0 / p, eastM = stepM * Math.Max(Math.Cos((lat + 0.5) * Math.PI / 180), 0.05);
            int flat = 0;
            for (int y = 0; y < p; y++)
                for (int x = 0; x < p; x++)
                {
                    int c = (y + 1) * (p + 2) + x + 1;
                    double sx = (h[c + 1] - h[c - 1]) / (2 * eastM), sy = (h[c + p + 2] - h[c - p - 2]) / (2 * stepM);
                    steep[y * p + x] = Math.Sqrt(sx * sx + sy * sy) > SteepSlope;
                    if (steep[y * p + x]) lum[y * p + x] = 0;
                    else flat++;
                }

            float[] bmRatio = WithinKind(lum, pk, p, p, 2, 6);
            double bm = Spread(bmRatio, p, p, 1);

            string code = Code(lat, lon);
            double s27 = double.NaN, s28 = double.NaN;
            if (File.Exists(Path.Combine(s2Folder, code + "_b.tif")))
            {
                float[] s2 = S2Luminance(s2Folder, code);
                if (s2 != null)
                {
                    for (int i = 0; i < s2.Length; i++)
                        if (steep[(i / CoverPerDegree) * p / CoverPerDegree * p + (i % CoverPerDegree) * p / CoverPerDegree]) s2[i] = 0;
                    float[] ratio = WithinKind(s2, kinds, CoverPerDegree, CoverPerDegree, 6, 20);
                    s27 = Spread(ratio, CoverPerDegree, CoverPerDegree, 4);
                    s28 = Spread(ratio, CoverPerDegree, CoverPerDegree, 2);
                    Interlocked.Increment(ref truths);
                }
            }

            double used = use == null ? double.NaN : UseShare(use, lat, lon);
            var line = new StringBuilder();
            line.Append(CultureInfo.InvariantCulture, $"{lat},{lon},{code},{land / (double)kinds.Length:0.###}");
            for (int k = 0; k < Cover.Count; k++) line.Append(CultureInfo.InvariantCulture, $",{counts[k] / (double)Math.Max(land, 1):0.###}");
            line.Append(CultureInfo.InvariantCulture, $",{flat / (double)(p * p):0.###},{bm:0.####},{used:0.###},{s27:0.####},{s28:0.####}");
            rows.Add(line.ToString());
        });

        var header = "lat,lon,code,land," + string.Join(",", Cover.Names.Take(Cover.Count)) + ",flat,bm,use,s2_7,s2_8";
        File.WriteAllLines(output, new[] { header }.Concat(rows.OrderBy(r => r, StringComparer.Ordinal)));
        Console.WriteLine($"{rows.Count:N0} squares of land, {truths} with Sentinel-2, written to {output}");
        return 0;
    }

    private static float Lin(byte v) { double s = v / 255.0; return (float)(s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4)); }

    public static string Code(int lat, int lon) =>
        $"{(lat < 0 ? 'S' : 'N')}{Math.Abs(lat):00}{(lon < 0 ? 'W' : 'E')}{Math.Abs(lon):000}";

    /// <summary>log2 of each pixel's brightness over the mean of its own kind's within radius; NaN where it doesn't count.</summary>
    public static float[] WithinKind(float[] lum, byte[] kinds, int w, int h, int radius, int minSame, double limit = 1)
    {
        var result = new float[w * h];
        Array.Fill(result, float.NaN);
        int sw = w + 1;
        var sum = new double[Cover.Count][];
        var count = new int[Cover.Count][];
        for (int k = 0; k < Cover.Count; k++)
        {
            if (k == Cover.Water || k == Cover.Snow) continue;
            sum[k] = new double[sw * (h + 1)];
            count[k] = new int[sw * (h + 1)];
        }

        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x, a = (y + 1) * sw + x + 1;
                byte kind = kinds[i];
                for (int k = 0; k < Cover.Count; k++)
                {
                    if (sum[k] == null) continue;
                    bool here = kind == k && lum[i] > 0;
                    sum[k][a] = sum[k][a - 1] + sum[k][a - sw] - sum[k][a - sw - 1] + (here ? Math.Log2(lum[i]) : 0);
                    count[k][a] = count[k][a - 1] + count[k][a - sw] - count[k][a - sw - 1] + (here ? 1 : 0);
                }
            }

        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x, k = kinds[i];
                if (k >= Cover.Count || sum[k] == null || lum[i] <= 0) continue;
                int x0 = Math.Max(x - radius, 0), x1 = Math.Min(x + radius + 1, w), y0 = Math.Max(y - radius, 0), y1 = Math.Min(y + radius + 1, h);
                int c = count[k][y1 * sw + x1] - count[k][y0 * sw + x1] - count[k][y1 * sw + x0] + count[k][y0 * sw + x0];
                if (c < minSame) continue;
                double mean = (sum[k][y1 * sw + x1] - sum[k][y0 * sw + x1] - sum[k][y1 * sw + x0] + sum[k][y0 * sw + x0]) / c;
                result[i] = (float)Math.Clamp(Math.Log2(lum[i]) - mean, -limit, limit);
            }

        return result;
    }

    /// <summary>The root mean square of the means of block x block cells (at least half known); NaN if none.</summary>
    public static double Spread(float[] values, int w, int h, int block)
    {
        double total = 0;
        int cells = 0;
        for (int by = 0; by + block <= h; by += block)
            for (int bx = 0; bx + block <= w; bx += block)
            {
                double s = 0;
                int c = 0;
                for (int y = by; y < by + block; y++)
                    for (int x = bx; x < bx + block; x++)
                    {
                        float v = values[y * w + x];
                        if (float.IsNaN(v)) continue;
                        s += v;
                        c++;
                    }

                if (c * 2 < block * block) continue;
                double m = s / c;
                total += m * m;
                cells++;
            }

        return cells == 0 ? double.NaN : Math.Sqrt(total / cells);
    }

    private static float[] S2Luminance(string folder, string code)
    {
        var bands = new float[3][];
        var cache = new BlockCache(64L << 20);
        string[] names = { "r", "g", "b" };
        for (int c = 0; c < 3; c++)
        {
            using TiffFile file = TiffFile.Open(Path.Combine(folder, $"{code}_{names[c]}.tif"));
            if (file.Width != CoverPerDegree || file.Height != CoverPerDegree) return null;
            bands[c] = new float[CoverPerDegree * CoverPerDegree];
            file.ReadWindow(0, 0, CoverPerDegree, CoverPerDegree, bands[c], cache);
        }

        var lum = new float[CoverPerDegree * CoverPerDegree];
        for (int i = 0; i < lum.Length; i++)
            lum[i] = bands[0][i] > 0 && bands[1][i] > 0 && bands[2][i] > 0 ? 0.2126f * bands[0][i] + 0.7152f * bands[1][i] + 0.0722f * bands[2][i] : 0f;
        return lum;
    }

    /// <summary>HYDE 1940 cropland + pasture, km2 per 5 arc-minute cell, from the supplied .f32 cache folder.</summary>
    private static float[] HydeUse(string folder)
    {
        const int count = 4320 * 2160;
        var total = new float[count];
        foreach (string name in new[] { "cropland1940AD.f32", "pasture1940AD.f32" })
        {
            byte[] bytes = File.ReadAllBytes(Path.Combine(folder, name));
            if (bytes.Length != 16 + count * 4) throw new InvalidDataException($"{name} is not a 4320 x 2160 HYDE copy.");
            var values = new float[count];
            Buffer.BlockCopy(bytes, 16, values, 0, count * 4);
            for (int i = 0; i < count; i++) if (values[i] > 0) total[i] += values[i];
        }

        return total;
    }

    private static double UseShare(float[] use, int lat, int lon)
    {
        double used = 0, area = 0;
        for (int dy = 0; dy < 12; dy++)
        {
            int row = (89 - lat) * 12 + dy;
            double latitude = lat + 1 - (dy + 0.5) / 12.0;
            double cell = Math.Pow(111.195 / 12, 2) * Math.Cos(latitude * Math.PI / 180);
            for (int dx = 0; dx < 12; dx++)
            {
                int column = (lon + 180) * 12 + dx;
                used += use[row * 4320 + column];
                area += cell;
            }
        }

        return Math.Clamp(used / area, 0, 1);
    }
}
