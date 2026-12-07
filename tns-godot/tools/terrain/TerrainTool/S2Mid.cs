using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Tns.Tools.Terrain;

/// <summary>
/// The light and dark within each kind of ground at mid range (about 1 to 12 km), from Sentinel-2
/// in place of the 1 km albedo pattern, for a surface recipe's detailMidImages:
///
///   terrain s2mid &lt;surface recipe&gt; &lt;sentinel2_squares folder&gt; &lt;output folder&gt; [--region w,s,e,n;...] [--radius px (81, about 12 km)] [--threads N] [--across-kinds]
///
/// For each square, CODE_r.tif (one band, 750 x 750, the land cover's grid): a correction byte,
/// 128 + 64 log2, 0 for no data; and CODE_g.tif: how much of it to use, 0-255 for 0-1. Both Sentinel-2 and the recipe's detail picture (the 1 km albedo pattern) are
/// turned into each pixel's brightness over the mean brightness of its own kind within the radius
/// (WithinKind, linear light, water, snow and unknown ground left out). The bright-snow mask shared
/// with s2detail excludes the same samples from both pictures. The correction divides the
/// Sentinel-2 ratio by the picture's ratio, so the baked detail keeps the picture's colour and
/// anything coarser than the radius. Sentinel-2 supplies the light and dark within a kind. With
/// --across-kinds all land is one kind. Towards a square this run does not write (not on disk, or
/// outside --region) its weight fades to nothing over MidFade pixels, and it fades as the land
/// share of a level 6 footprint falls. Also writes squares.csv and
/// stats.csv (per square, the spread of both within-kind ratios averaged over level 6 samples, about 8 x 8 pixels).
/// </summary>
public static class S2Mid
{
    // Footprint: a level 6 sample, 2.8125 / 256 degree, about 8 pixels.
    private const int Size = 750, MidFade = 100, Block = 8, Footprint = 8;

    public static int Run(SurfaceRecipe recipe, string input, string output, List<(double W, double S, double E, double N)> region, int radius, int threads, bool acrossKinds = false)
    {
        using var cover = new LandCover(recipe.Resolve(recipe.LandCover), 2L << 30);
        if (cover.PixelsPerDegree != Size) throw new InvalidDataException($"The land cover is {cover.PixelsPerDegree} pixels per degree; the Sentinel-2 squares are {Size}.");
        using var picture = new TiledPicture(recipe.Resolve(recipe.DetailImages), null, new BlockCache(1L << 30));
        if (radius + Footprint / 2 >= Size) throw new ArgumentException($"--radius must be below {Size - Footprint / 2}.");
        int minSame = Math.Max(50, (int)(Math.PI * radius * radius * 0.05));
        Directory.CreateDirectory(output);

        var squares = new HashSet<(int Lat, int Lon)>();
        foreach (string path in Directory.EnumerateFiles(input, "*_b.tif"))
        {
            string code = Path.GetFileName(path)[..7];
            int lat = int.Parse(code[1..3], CultureInfo.InvariantCulture) * (code[0] == 'S' ? -1 : 1);
            int lon = int.Parse(code[4..7], CultureInfo.InvariantCulture) * (code[3] == 'W' ? -1 : 1);
            squares.Add((lat, lon));
        }

        bool Inside((int Lat, int Lon) s) => region == null || region.Any(b => s.Lon + 0.5 > b.W && s.Lon + 0.5 < b.E && s.Lat + 0.5 > b.S && s.Lat + 0.5 < b.N);
        // Only squares in the region are written; their neighbours on disk still give the margins,
        // and the edge of the region fades like the edge of the data.
        var todo = squares.Where(Inside).ToList();
        var written = new HashSet<(int, int)>(todo);
        Console.WriteLine($"  {todo.Count} squares to do of {squares.Count} on disk, radius {radius} px ({radius * 0.148:0} km), at least {minSame} of a kind");

        var stats = new List<string>();
        int done = 0;
        Parallel.ForEach(todo, new ParallelOptions { MaxDegreeOfParallelism = threads }, square =>
        {
            var (lat, lon) = square;
            // The margin: the window round the edge pixels, and the footprint round the window's own edge.
            int margin = radius + Footprint / 2, w = Size + 2 * margin;
            var s2 = new float[w * w];
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    int nlat = lat - dy, nlon = (lon + dx + 540) % 360 - 180;
                    if (!squares.Contains((nlat, nlon))) continue;
                    int x0 = dx < 0 ? Size - margin : 0, x1 = dx > 0 ? margin : Size;
                    int y0 = dy < 0 ? Size - margin : 0, y1 = dy > 0 ? margin : Size;
                    float[] l = S2Detail.Luminance(input, nlat, nlon);
                    if (l == null) continue;
                    for (int y = y0; y < y1; y++)
                    {
                        int wy = y + dy * Size + margin;
                        for (int x = x0; x < x1; x++) s2[wy * w + x + dx * Size + margin] = l[y * Size + x];
                    }
                }

            var kinds = new byte[w * w];
            long left = (long)(lon + 180) * Size - margin, top = (long)(89 - lat) * Size - margin;
            cover.Read(left, top, w, w, kinds);
            // --across-kinds: one kind for all land, so a footprint's brightness is all its land, as the
            // level 6 sample of the picture is: its blur of thin woods along streams keeps the valleys.
            // Water, snow and unknown ground stay out of both the footprint and the window: a lake in
            // the footprint would darken the bank, and one in the window would brighten the shore.
            if (acrossKinds)
            {
                byte land = (byte)Enumerable.Range(0, Cover.Count).First(k => k != Cover.Water && k != Cover.Snow);
                for (int i = 0; i < kinds.Length; i++)
                    if (kinds[i] != Cover.Snow && kinds[i] != Cover.Water && kinds[i] != Cover.Unknown) kinds[i] = land;
            }

            float[] alb = PictureLuminance(picture, left, top, w);
            // Compare like with like: only where both have a value.
            for (int i = 0; i < s2.Length; i++)
            {
                if (s2[i] <= 0 || alb[i] <= 0) { s2[i] = 0; alb[i] = 0; }
            }

            // What a level 6 sample sees: the mean brightness, in linear light, of the pixels of
            // each pixel's own kind in the footprint round it; and how much of the footprint that
            // kind is (purity), so mixed footprints and coasts get less of the correction.
            float[] purity = KindFootprint(s2, alb, kinds, w, Footprint / 2);
            float[] rs = S2Rank.WithinKind(s2, kinds, w, w, radius, minSame, double.PositiveInfinity);
            float[] ra = S2Rank.WithinKind(alb, kinds, w, w, radius, minSame, double.PositiveInfinity);

            // Fade toward squares this run does not write (the edge of the data or of the region),
            // so the baked map has no step there.
            bool north = written.Contains((lat + 1, lon)), south = written.Contains((lat - 1, lon));
            bool west = written.Contains((lat, (lon + 359 + 180) % 360 - 180)), east = written.Contains((lat, (lon + 1 + 180) % 360 - 180));
            // The correction (red) and how much of it to use (green, 0-255 for 0-1: the fade toward
            // the edge times the share of land in the footprint) are kept apart, so the baker can
            // tell "no change" (128 at full weight) from "faded out" (weight 0) and take the same
            // share off the finer layer's overlap.
            var bytes = new byte[Size * Size];
            var weights = new byte[Size * Size];
            for (int y = 0; y < Size; y++)
                for (int x = 0; x < Size; x++)
                {
                    int i = (y + margin) * w + x + margin;
                    float vs = rs[i], va = ra[i];
                    // 0 is no data (water, snow, too little of the kind round it); 128 is no change.
                    if (float.IsNaN(vs) || float.IsNaN(va)) continue;
                    float fade = 1f;
                    if (!north) fade = Math.Min(fade, (y + 0.5f) / MidFade);
                    if (!south) fade = Math.Min(fade, (Size - y - 0.5f) / MidFade);
                    if (!west) fade = Math.Min(fade, (x + 0.5f) / MidFade);
                    if (!east) fade = Math.Min(fade, (Size - x - 0.5f) / MidFade);
                    float weight = Math.Clamp(fade, 0f, 1f) * SmoothStep(0.5f, 0.9f, purity[i]);
                    bytes[y * Size + x] = (byte)Math.Clamp(Math.Round(128 + 64 * Math.Clamp(vs - va, -1f, 1f)), 1, 255);
                    weights[y * Size + x] = (byte)Math.Round(255 * weight);
                }

            string stem = Path.Combine(output, S2Rank.Code(lat, lon));
            TiffFile.WriteByteGeoTiff(stem + "_r.tif", Size, Size, bytes, lon, lat + 1, 1.0 / Size);
            TiffFile.WriteByteGeoTiff(stem + "_g.tif", Size, Size, weights, lon, lat + 1, 1.0 / Size);

            // The spread of each over level 6 samples (about 8 x 8 pixels): what mid-range views see.
            double ss = 0, sa = 0, sm = 0, sx = 0; int n = 0;
            for (int by = 0; by + Block <= Size; by += Block)
                for (int bx = 0; bx + Block <= Size; bx += Block)
                {
                    double a = 0, b = 0; int c = 0;
                    for (int y = by; y < by + Block; y++)
                        for (int x = bx; x < bx + Block; x++)
                        {
                            int i = (y + margin) * w + x + margin;
                            if (float.IsNaN(rs[i]) || float.IsNaN(ra[i]) || purity[i] < 0.9f) continue;
                            a += rs[i]; b += ra[i]; c++;
                        }

                    if (c < Block * Block / 2) continue;
                    a /= c; b /= c;
                    ss += a * a; sa += b * b; sm += (a - b) * (a - b); sx += a * b; n++;
                }

            if (n > 50)
            {
                lock (stats) stats.Add(string.Format(CultureInfo.InvariantCulture, "{0},{1},{2},{3:0.####},{4:0.####},{5:0.####},{6:0.###},{7}",
                    lat, lon, S2Rank.Code(lat, lon), Math.Sqrt(ss / n), Math.Sqrt(sa / n), Math.Sqrt(sm / n), sx / Math.Sqrt(ss * sa), n));
            }

            int k = Interlocked.Increment(ref done);
            if (k % 50 == 0) Console.WriteLine($"  {k} of {todo.Count}");
        });

        File.WriteAllLines(Path.Combine(output, "squares.csv"),
            new[] { "# The Sentinel-2 squares with mid-range detail (terrain s2mid): lat,lon of each south-west corner." }
                .Concat(written.OrderBy(s => s.Item1).ThenBy(s => s.Item2).Select(s => $"{s.Item1},{s.Item2}")));
        File.WriteAllLines(Path.Combine(output, "stats.csv"),
            new[] { "lat,lon,code,s2_rms,picture_rms,correction_rms,correlation,samples" }.Concat(stats.OrderBy(s => s)));
        Console.WriteLine($"Mid-range detail for {todo.Count} squares written to {output}");
        return 0;
    }

    /// <summary>
    /// The detail picture's brightness in linear light over a window of the 750 px/deg grid, read
    /// bilinearly from its own coarser grid (120 px/deg for the 1 km pattern).
    /// </summary>
    private static float[] PictureLuminance(TiledPicture picture, long left, long top, int w)
    {
        double ratio = picture.PerDegree / Size;
        long px0 = (long)Math.Floor((left + 0.5) * ratio - 0.5) - 1, py0 = (long)Math.Floor((top + 0.5) * ratio - 0.5) - 1;
        int pw = (int)Math.Ceiling(w * ratio) + 4;
        var coarse = new float[pw * pw];
        for (int y = 0; y < pw; y++)
            for (int x = 0; x < pw; x++)
            {
                long gx = ((px0 + x) % (long)(360 * picture.PerDegree) + (long)(360 * picture.PerDegree)) % (long)(360 * picture.PerDegree);
                coarse[y * pw + x] = picture.TryGet(gx, py0 + y, out byte r, out byte g, out byte b)
                    ? 0.2126f * Lin(r) + 0.7152f * Lin(g) + 0.0722f * Lin(b) : 0f;
            }

        var fine = new float[w * w];
        for (int y = 0; y < w; y++)
        {
            double fy = (top + y + 0.5) * ratio - 0.5 - py0;
            int iy = Math.Clamp((int)Math.Floor(fy), 0, pw - 2);
            float ty = (float)(fy - iy);
            for (int x = 0; x < w; x++)
            {
                double fx = (left + x + 0.5) * ratio - 0.5 - px0;
                int ix = Math.Clamp((int)Math.Floor(fx), 0, pw - 2);
                float tx = (float)(fx - ix);
                float a = coarse[iy * pw + ix], b = coarse[iy * pw + ix + 1], c = coarse[(iy + 1) * pw + ix], d = coarse[(iy + 1) * pw + ix + 1];
                // A missing corner leaves the pixel without a value rather than darkening it.
                fine[y * w + x] = a > 0 && b > 0 && c > 0 && d > 0 ? (a + (b - a) * tx) * (1 - ty) + (c + (d - c) * tx) * ty : 0f;
            }
        }

        return fine;
    }

    /// <summary>
    /// Replaces each known pixel of <paramref name="a"/> and <paramref name="b"/> (0 = unknown)
    /// by the mean of the known pixels of its own kind within <paramref name="half"/> pixels, and
    /// returns the share of the footprint that is that kind (water and unknown pixels counting
    /// against it).
    /// </summary>
    private static float[] KindFootprint(float[] a, float[] b, byte[] kinds, int w, int half)
    {
        int sw = w + 1;
        var purity = new float[w * w];
        var outA = new float[w * w];
        var outB = new float[w * w];
        var sumA = new double[sw * sw];
        var sumB = new double[sw * sw];
        var count = new int[sw * sw];
        foreach (byte kind in kinds.Distinct())
        {
            if (kind == Cover.Water || kind == Cover.Snow || kind == Cover.Unknown) continue;
            for (int y = 0; y < w; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x, s = (y + 1) * sw + x + 1;
                    bool here = kinds[i] == kind && a[i] > 0;
                    sumA[s] = sumA[s - 1] + sumA[s - sw] - sumA[s - sw - 1] + (here ? a[i] : 0);
                    sumB[s] = sumB[s - 1] + sumB[s - sw] - sumB[s - sw - 1] + (here ? b[i] : 0);
                    count[s] = count[s - 1] + count[s - sw] - count[s - sw - 1] + (here ? 1 : 0);
                }

            for (int y = 0; y < w; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    if (kinds[i] != kind || a[i] <= 0) continue;
                    int x0 = Math.Max(x - half, 0), x1 = Math.Min(x + half + 1, w), y0 = Math.Max(y - half, 0), y1 = Math.Min(y + half + 1, w);
                    int c = count[y1 * sw + x1] - count[y0 * sw + x1] - count[y1 * sw + x0] + count[y0 * sw + x0];
                    outA[i] = (float)((sumA[y1 * sw + x1] - sumA[y0 * sw + x1] - sumA[y1 * sw + x0] + sumA[y0 * sw + x0]) / c);
                    outB[i] = (float)((sumB[y1 * sw + x1] - sumB[y0 * sw + x1] - sumB[y1 * sw + x0] + sumB[y0 * sw + x0]) / c);
                    purity[i] = c / (float)((x1 - x0) * (y1 - y0));
                }
        }

        Array.Copy(outA, a, a.Length);
        Array.Copy(outB, b, b.Length);
        return purity;
    }

    private static float SmoothStep(float a, float b, float x)
    {
        float t = Math.Clamp((x - a) / (b - a), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private static float Lin(byte v) { double s = v / 255.0; return (float)(s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4)); }
}
