using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Tns.Tools.Terrain;

/// <summary>
/// Measures how much of the snow on the ground shows through the trees (a test, not part of the bake):
///
///   terrain forestsnow &lt;blue marble png&gt; &lt;snow tif folder&gt; &lt;surface recipe&gt; &lt;output folder&gt; --month 2
///       [--min-snow 0.95] [--min-tree 0.6]
///
/// Blue Marble's winter pictures (download_bluemarble_months.ps1) show the snow as it looks from
/// above. NASA's monthly snow cover (snow_YYYY_MM.tif, as for terrain snow) says how much of the
/// ground is under snow. Where the ground is almost all snowy, each 0.05 degree cell gives:
///
///   seen = (Blue Marble - snow-free) / (open snow - snow-free)
///
/// in linear light (luminance), where snow-free is the cell's colour that month without snow
/// (month_MM.png beside the recipe's colourImage, which is on the same tone as Blue Marble) and open
/// snow is the median Blue Marble colour of nearby snowy cells with no trees (grass, crops, bare
/// ground, moss): so Blue Marble's own snow sets the white, and its grey low-sun snow cancels out.
/// The trees' share is what is left after the other kinds take theirs at Snow.Visibility:
///
///   tree visibility = (seen - sum of other kinds' share x visibility) / tree share
///
/// Writes forest_visibility_MM.png (grey: the measured value, 0-1; dark blue: not measured) and
/// prints the spread by region, latitude and tree share.
/// </summary>
public static class ForestSnow
{
    private const int Width = Snow.Width, Height = Snow.Height;
    private const int TileDeg = 5;

    private static readonly (string Name, double W, double S, double E, double N)[] Regions =
    {
        ("Scandinavia", 5, 58, 32, 71),
        ("European Russia", 32, 52, 60, 66),
        ("West Siberia", 60, 54, 90, 67),
        ("East Siberia (larch)", 100, 55, 135, 70),
        ("Russian Far East", 135, 45, 165, 64),
        ("Alaska", -165, 59, -140, 69),
        ("Canada west", -125, 52, -100, 63),
        ("Canada east", -95, 46, -55, 56),
        ("US north and Great Lakes", -97, 42, -75, 49),
        ("Alps and central Europe", 5, 44, 25, 52),
    };

    public static int Run(string bluemarblePath, string snowFolder, SurfaceRecipe recipe, string output, int month, double minSnow, double minTree, int threads)
    {
        Directory.CreateDirectory(output);
        var options = new ParallelOptions { MaxDegreeOfParallelism = threads };

        // Blue Marble's luminance, averaged into the 0.05 degree cells (linear light).
        byte[] picture = PngImage.ReadRgb(bluemarblePath, out int bw, out int bh);
        if (bw % Width != 0 || bh % Height != 0 || bw / Width != bh / Height)
            throw new InvalidDataException($"{bluemarblePath} is {bw} x {bh}; it must be a whole multiple of {Width} x {Height}.");
        int step = bw / Width;
        var seen = new float[(long)Width * Height];
        Parallel.For(0, Height, options, y =>
        {
            for (int x = 0; x < Width; x++)
            {
                double sum = 0;
                for (int dy = 0; dy < step; dy++)
                    for (int dx = 0; dx < step; dx++)
                    {
                        long i = ((long)(y * step + dy) * bw + x * step + dx) * 3;
                        sum += Luminance(picture[i], picture[i + 1], picture[i + 2]);
                    }

                seen[(long)y * Width + x] = (float)(sum / (step * step));
            }
        });
        picture = null;
        Console.WriteLine($"  Blue Marble: {Path.GetFileName(bluemarblePath)}, {step} x {step} pixels a cell");

        // The same month without snow, on the same tone.
        string monthPath = Path.Combine(Path.GetDirectoryName(recipe.Resolve(recipe.ColourImage))!, $"month_{month:00}.png");
        byte[] snowFree = PngImage.ReadRgb(monthPath, out int mw, out int mh);
        if (mw != Width || mh != Height) throw new InvalidDataException($"{monthPath} is {mw} x {mh}, not {Width} x {Height}.");
        Console.WriteLine($"  snow-free colour: {monthPath}");

        // The ground's snow that month, the average of the years that saw it.
        float[] ground = GroundSnow(snowFolder, month);

        // Each cell's kinds of ground, only where the ground is snowy enough to measure.
        using var cover = new LandCover(recipe.Resolve(recipe.LandCover), 1L << 30);
        double pixelsPerCell = cover.PixelsPerDegree / (double)(Width / 360);
        long Edge(int cell) => (long)Math.Round(cell * pixelsPerCell);
        var shares = new float[(long)Width * Height][];
        Parallel.For(0, Height, options, y =>
        {
            int first = -1, last = -1;
            for (int x = 0; x < Width; x++)
                if (ground[(long)y * Width + x] >= minSnow) { if (first < 0) first = x; last = x; }
            if (first < 0) return;
            long top = Edge(y), left = Edge(first);
            int rows = (int)(Edge(y + 1) - top), columns = (int)(Edge(last + 1) - left);
            var classes = new byte[rows * columns];
            cover.Read(left, top, columns, rows, classes);
            var counts = new int[Cover.Count];
            for (int x = first; x <= last; x++)
            {
                long i = (long)y * Width + x;
                if (ground[i] < minSnow) continue;
                Array.Clear(counts);
                int a = (int)(Edge(x) - left), b = (int)(Edge(x + 1) - left), land = 0;
                for (int r = 0; r < rows; r++)
                    for (int c = a; c < b; c++)
                    {
                        byte k = classes[r * columns + c];
                        if (k >= Cover.Count || k == Cover.Water) continue;
                        counts[k]++;
                        land++;
                    }

                // Cells that are mostly water are left out: their colour is the lake's.
                if (land < 0.8 * rows * (b - a)) continue;
                var share = new float[Cover.Count];
                for (int k = 0; k < Cover.Count; k++) share[k] = counts[k] / (float)land;
                shares[i] = share;
            }
        });

        // Open snow's colour in each 5 degree tile: the median of its snowy cells without trees.
        int tilesX = 360 / TileDeg, tilesY = 180 / TileDeg;
        var openLists = new List<float>[tilesX * tilesY];
        for (int t = 0; t < openLists.Length; t++) openLists[t] = new List<float>();
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
            {
                long i = (long)y * Width + x;
                float[] s = shares[i];
                if (s == null) continue;
                if (s[Cover.Grass] + s[Cover.Crop] + s[Cover.Bare] + s[Cover.Moss] < 0.9f) continue;
                openLists[Tile(x, y)].Add(seen[i]);
            }

        var open = new float[openLists.Length];
        for (int t = 0; t < open.Length; t++) open[t] = openLists[t].Count >= 20 ? Median(openLists[t]) : float.NaN;
        float OpenNear(int x, int y)
        {
            float own = open[Tile(x, y)];
            if (!float.IsNaN(own)) return own;
            int tx = x * 360 / Width / TileDeg, ty = y * 180 / Height / TileDeg;
            double sum = 0;
            int n = 0;
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    int nx = (tx + dx + tilesX) % tilesX, ny = ty + dy;
                    if (ny < 0 || ny >= tilesY || float.IsNaN(open[ny * tilesX + nx])) continue;
                    sum += open[ny * tilesX + nx];
                    n++;
                }

            return n > 0 ? (float)(sum / n) : float.NaN;
        }

        // The trees' visibility in each forest cell.
        var visibility = new float[(long)Width * Height];
        Array.Fill(visibility, float.NaN);
        int tooDark = 0;
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
            {
                long i = (long)y * Width + x;
                float[] s = shares[i];
                if (s == null || s[Cover.Tree] < minTree) continue;
                float white = OpenNear(x, y);
                if (float.IsNaN(white)) continue;
                double free = Luminance(snowFree[i * 3], snowFree[i * 3 + 1], snowFree[i * 3 + 2]);
                if (white - free < 0.15) { tooDark++; continue; }
                double fraction = (seen[i] - free) / (white - free);
                double others = 0;
                for (int k = 0; k < Cover.Count; k++)
                    if (k != Cover.Tree) others += s[k] * Snow.Visibility[k];
                visibility[i] = (float)((fraction - others) / s[Cover.Tree]);
            }

        WriteMap(Path.Combine(output, $"forest_visibility_{month:00}.png"), visibility);
        Report(visibility, shares, open, tooDark, month);
        return 0;
    }

    /// <summary>
    /// terrain forestmap &lt;out.png&gt; &lt;measured.png&gt; [more measured.png...]: one smooth world map of
    /// the trees' visibility of snow, from forestsnow's measured maps. The first map counts where it
    /// was measured; each other fills where the first has nothing, moved by its usual difference from
    /// the first (a lower sun hides more snow under the trees). Readings of 0 or 1 and above are left
    /// out as faults (mountain shadow, lake ice). The values are smoothed over about
    /// <paramref name="radiusKm"/>; places without readings near take the nearest ones, filled
    /// smoothly (<paramref name="fallback"/> only if nothing was measured at all).
    /// Grey 0-255 for 0-1, 7200 x 3600.
    /// </summary>
    public static int Combine(string output, IReadOnlyList<string> measured, double radiusKm, double fallback)
    {
        long n = (long)Width * Height;
        var value = new float[n];
        Array.Fill(value, float.NaN);
        float[] first = null;
        foreach (string path in measured)
        {
            float[] map = ReadMeasured(path);
            if (first == null)
            {
                first = map;
                Array.Copy(map, value, n);
                Console.WriteLine($"  {Path.GetFileName(path)}: {map.Count(v => !float.IsNaN(v)):N0} cells");
                continue;
            }

            var differences = new List<float>();
            for (long i = 0; i < n; i++)
                if (!float.IsNaN(first[i]) && !float.IsNaN(map[i])) differences.Add(first[i] - map[i]);
            float offset = differences.Count > 1000 ? Median(differences) : 0f;
            int filled = 0;
            for (long i = 0; i < n; i++)
                if (float.IsNaN(value[i]) && !float.IsNaN(map[i])) { value[i] = Math.Clamp(map[i] + offset, 0.05f, 0.95f); filled++; }
            Console.WriteLine($"  {Path.GetFileName(path)}: {filled:N0} more cells, moved by {offset:+0.00;-0.00} (median over {differences.Count:N0} cells measured in both)");
        }

        // Smoothed where enough readings are near (a tenth of the cells under the tent); elsewhere
        // filled smoothly from the nearest of those, as the timeless picture fills its gaps.
        float[] near = Smooth(value, radiusKm, out float[] nearWeight);
        var known = new bool[n];
        int measuredNear = 0;
        for (long i = 0; i < n; i++)
            if (nearWeight[i] >= 0.1f) { known[i] = true; measuredNear++; }
            else near[i] = 0;
        if (measuredNear == 0) Array.Fill(near, (float)fallback);
        else Timeless.PushPull(near, known, Width, Height);

        var canvas = new Canvas(Width, Height, (0, 0, 0));
        double sumNear = 0, sumFilled = 0;
        for (long i = 0; i < n; i++)
        {
            float v = Math.Clamp(near[i], 0.05f, 0.95f);
            if (known[i]) sumNear += v; else sumFilled += v;
            byte g = (byte)Math.Round(v * 255);
            canvas.Set((int)(i % Width), (int)(i / Width), (g, g, g));
        }

        canvas.SavePng(output);
        Console.WriteLine($"  measured nearby: {measuredNear:N0} cells, average {sumNear / Math.Max(measuredNear, 1):0.00}; filled from the nearest: {n - measuredNear:N0}, average {sumFilled / Math.Max(n - measuredNear, 1):0.00}");
        Console.WriteLine($"Forest snow map written to {output}");
        return 0;
    }

    /// <summary>A measured map from forestsnow: NaN where not measured or where the reading is a fault (0, or 1 and above).</summary>
    private static float[] ReadMeasured(string path)
    {
        byte[] rgb = PngImage.ReadRgb(path, out int w, out int h);
        if (w != Width || h != Height) throw new InvalidDataException($"{path} is {w} x {h}, not {Width} x {Height}.");
        var map = new float[(long)Width * Height];
        for (long i = 0; i < map.Length; i++)
        {
            byte r = rgb[i * 3], b = rgb[i * 3 + 2];
            bool unmeasured = r == 0 && b == 64;
            map[i] = unmeasured || r == 0 || r == 255 ? float.NaN : r / 255f;
        }

        return map;
    }

    /// <summary>
    /// The average of the known values round each cell, weighted by a tent about radiusKm wide in
    /// each direction (two box passes; columns widen towards the poles so the radius stays in km).
    /// <paramref name="weight"/> is the share of known cells under the tent.
    /// </summary>
    private static float[] Smooth(float[] value, double radiusKm, out float[] weight)
    {
        long n = (long)Width * Height;
        var sum = new float[n];
        var known = new float[n];
        for (long i = 0; i < n; i++)
            if (!float.IsNaN(value[i])) { sum[i] = value[i]; known[i] = 1; }

        const double kmPerCell = 111.32 * 360 / Width;
        int halfRows = Math.Max(1, (int)Math.Round(radiusKm / kmPerCell / 2));
        for (int pass = 0; pass < 2; pass++)
        {
            BoxColumns(sum, halfRows);
            BoxColumns(known, halfRows);
            Parallel.For(0, Height, y =>
            {
                double cos = Math.Max(Math.Cos((90 - (y + 0.5) * 180.0 / Height) * Math.PI / 180), 0.02);
                int half = (int)Math.Min(Width / 2 - 1, Math.Max(1, Math.Round(radiusKm / (kmPerCell * cos) / 2)));
                BoxRow(sum, y, half);
                BoxRow(known, y, half);
            });
        }

        weight = known;
        var result = new float[n];
        for (long i = 0; i < n; i++) result[i] = known[i] > 1e-3f ? sum[i] / known[i] : 0f;
        return result;
    }

    private static void BoxRow(float[] a, int y, int half)
    {
        var copy = new float[Width];
        Array.Copy(a, (long)y * Width, copy, 0, Width);
        double run = 0;
        for (int d = -half; d <= half; d++) run += copy[(d + Width) % Width];
        for (int x = 0; x < Width; x++)
        {
            a[(long)y * Width + x] = (float)(run / (2 * half + 1));
            run += copy[(x + half + 1) % Width] - copy[(x - half + Width) % Width];
        }
    }

    private static void BoxColumns(float[] a, int half)
    {
        Parallel.For(0, Width, x =>
        {
            var copy = new float[Height];
            for (int y = 0; y < Height; y++) copy[y] = a[(long)y * Width + x];
            for (int y = 0; y < Height; y++)
            {
                double s = 0;
                int count = 0;
                for (int d = Math.Max(0, y - half); d <= Math.Min(Height - 1, y + half); d++) { s += copy[d]; count++; }
                a[(long)y * Width + x] = (float)(s / count);
            }
        });
    }

    private static int Tile(int x, int y) => (y * 180 / Height / TileDeg) * (360 / TileDeg) + x * 360 / Width / TileDeg;

    private static double Luminance(byte r, byte g, byte b) =>
        0.2126 * ColourTable.SrgbToLinear[r] + 0.7152 * ColourTable.SrgbToLinear[g] + 0.0722 * ColourTable.SrgbToLinear[b];

    private static float Median(List<float> values)
    {
        var sorted = values.OrderBy(v => v).ToList();
        return sorted[sorted.Count / 2];
    }

    private static float[] GroundSnow(string folder, int month)
    {
        var files = Directory.EnumerateFiles(folder, $"snow_*_{month:00}.tif").OrderBy(p => p).ToList();
        if (files.Count == 0) throw new FileNotFoundException($"No snow_YYYY_{month:00}.tif in {folder}.");
        long n = (long)Width * Height;
        var sum = new float[n];
        var count = new byte[n];
        var cache = new BlockCache(256L << 20);
        var values = new float[n];
        foreach (string path in files)
        {
            using TiffFile file = TiffFile.Open(path);
            file.ReadWindow(0, 0, Width, Height, values, cache);
            for (long i = 0; i < n; i++)
                if (values[i] <= 100) { sum[i] += values[i] / 100f; count[i]++; }
        }

        for (long i = 0; i < n; i++) sum[i] = count[i] > 0 ? sum[i] / count[i] : 0;
        Console.WriteLine($"  ground snow: {files.Count} years of month {month}");
        return sum;
    }

    private static void WriteMap(string path, float[] visibility)
    {
        var canvas = new Canvas(Width, Height, (0, 0, 64));
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
            {
                float v = visibility[(long)y * Width + x];
                if (float.IsNaN(v)) continue;
                byte g = (byte)Math.Round(Math.Clamp(v, 0f, 1f) * 255);
                canvas.Set(x, y, (g, g, g));
            }

        canvas.SavePng(path);
        Console.WriteLine($"  map: {path}");
    }

    private static void Report(float[] visibility, float[][] shares, float[] open, int tooDark, int month)
    {
        var all = new List<float>();
        var byRegion = Regions.Select(_ => new List<float>()).ToArray();
        var byLatitude = new List<float>[18];
        var byShare = new List<float>[4];
        for (int k = 0; k < byLatitude.Length; k++) byLatitude[k] = new List<float>();
        for (int k = 0; k < byShare.Length; k++) byShare[k] = new List<float>();
        for (int y = 0; y < Height; y++)
        {
            double lat = 90 - (y + 0.5) * 180.0 / Height;
            for (int x = 0; x < Width; x++)
            {
                long i = (long)y * Width + x;
                float v = visibility[i];
                if (float.IsNaN(v)) continue;
                double lon = (x + 0.5) * 360.0 / Width - 180;
                all.Add(v);
                for (int r = 0; r < Regions.Length; r++)
                    if (lon >= Regions[r].W && lon < Regions[r].E && lat >= Regions[r].S && lat < Regions[r].N) byRegion[r].Add(v);
                byLatitude[(int)((90 - lat) / 10)].Add(v);
                float tree = shares[i][Cover.Tree];
                byShare[Math.Clamp((int)((tree - 0.6f) / 0.1f), 0, 3)].Add(v);
            }
        }

        static string Spread(List<float> v)
        {
            if (v.Count < 30) return $"{v.Count,7:N0} cells (too few)";
            var s = v.OrderBy(a => a).ToList();
            float Q(double q) => s[(int)Math.Min(s.Count - 1, q * s.Count)];
            return $"{v.Count,7:N0} cells   median {Q(0.5),5:0.00}   middle half {Q(0.25),5:0.00} to {Q(0.75),5:0.00}";
        }

        Console.WriteLine();
        Console.WriteLine($"Tree visibility of snow, month {month} (the game uses {Snow.Visibility[Cover.Tree]:0.00}):");
        Console.WriteLine($"  everywhere measured      {Spread(all)}");
        Console.WriteLine("By region:");
        for (int r = 0; r < Regions.Length; r++) Console.WriteLine($"  {Regions[r].Name,-26}{Spread(byRegion[r])}");
        Console.WriteLine("By latitude:");
        for (int k = 0; k < byLatitude.Length; k++)
            if (byLatitude[k].Count > 0)
            {
                int north = 90 - k * 10;
                string band = north > 0 ? $"{north - 10}-{north} N" : $"{-north}-{-north + 10} S";
                Console.WriteLine($"  {band,-26}{Spread(byLatitude[k])}");
            }

        Console.WriteLine("By tree share of the cell (should not change much if the sum is right):");
        for (int k = 0; k < byShare.Length; k++)
            Console.WriteLine($"  {60 + k * 10}-{(k == 3 ? 100 : 70 + k * 10)}% trees{"",-15}{Spread(byShare[k])}");
        Console.WriteLine($"Open snow measured in {open.Count(o => !float.IsNaN(o))} tiles of {TileDeg} degrees, luminance median {Median(open.Where(o => !float.IsNaN(o)).DefaultIfEmpty(float.NaN).ToList()):0.00}; {tooDark:N0} forest cells skipped where open snow was barely brighter than the forest.");
    }
}
