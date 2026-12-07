using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace Tns.Tools.Terrain;

/// <summary>
/// A timeless recipe: how to make the colour picture of a typical year, without snow, from the
/// ECMWF albedo climatology (download_brdf_climatology.ps1, then prepare_brdf_climatology.ps1).
/// Stored as JSON (comments allowed). Paths are relative to the recipe file.
/// </summary>
public sealed class TimelessRecipe
{
    public string Name { get; set; } = "Timeless colour";

    /// <summary>Folder of the prepared GeoTIFFs (brdf_B1_m01_isotropic.tif and so on).</summary>
    public string Climatology { get; set; }

    /// <summary>Folder for the results (the picture, its linear colour, the support map).</summary>
    public string Output { get; set; }

    /// <summary>The sun's angle from straight up, in degrees, for every place and month; looking straight down.</summary>
    public double SolarZenithDeg { get; set; } = 45;

    /// <summary>
    /// How much each month counts in the typical year, by the quality status ECMWF gives each
    /// value: [first status, last status, weight]. Statuses not listed count 0.
    /// </summary>
    public List<double[]> QualityWeights { get; set; } = new()
    {
        new double[] { 0, 0, 1 }, new double[] { 1, 1, 0.75 },
        new double[] { 2, 3, 0.5 }, new double[] { 4, 5, 0.25 }, new double[] { 6, 8, 0.1 }, new double[] { 24, 26, 0.5 },
    };

    /// <summary>The quality layer to read (the name of the layer inside ECMWF's quality files).</summary>
    public string QualityLayer { get; set; }

    /// <summary>
    /// The tone curve (CSV: reflectance, then the red, green and blue the picture shows for it, as
    /// linear light 0 to 1). Made from ToneReference if the file is missing, or with --retone.
    /// </summary>
    public string Tone { get; set; }

    /// <summary>The picture the tone curve is fitted to (Blue Marble's 2 km July, the look the map had), and its month.</summary>
    public string ToneReference { get; set; }
    public int ToneMonth { get; set; } = 7;

    /// <summary>A folder of 1 km albedo GeoTIFFs (NAME_B1_m07.tif) for the sharper picture (--pattern, TimelessPattern).</summary>
    public string Pattern { get; set; }

    /// <summary>Where --pattern writes the sharper picture's parts, for a surface recipe's detailImages.</summary>
    public string PatternOutput { get; set; }

    [JsonIgnore] public string FilePath { get; private set; }

    public string Resolve(string path) => path == null ? null : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(FilePath)!, path));

    public static TimelessRecipe Load(string path)
    {
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
        TimelessRecipe recipe = JsonSerializer.Deserialize<TimelessRecipe>(File.ReadAllText(path), options)
            ?? throw new InvalidDataException("The recipe file is empty.");
        recipe.FilePath = Path.GetFullPath(path);
        if (string.IsNullOrWhiteSpace(recipe.Climatology) || string.IsNullOrWhiteSpace(recipe.Output) || string.IsNullOrWhiteSpace(recipe.Tone))
            throw new InvalidDataException("A timeless recipe needs \"climatology\", \"output\" and \"tone\".");
        return recipe;
    }
}

/// <summary>
/// The colour of each place in a typical year, without snow (terrain timeless).
///
/// The source is ECMWF's albedo climatology: for every month, NASA's snow-free MODIS fits of
/// 2017-2021 averaged, with the gaps filled (MCD43GF). Each value is a small model of how the
/// ground reflects light: three numbers per colour band (isotropic, volumetric, geometric) for
/// the RossThick-LiSparseReciprocal kernels. The colour is what that model gives looking straight
/// down with the sun at SolarZenithDeg, the same for every place and month, so the season's sun
/// never shows as a ground colour. MODIS bands 1, 4 and 3 are red, green and blue.
///
/// The typical year is the geometric mean of the months, colour by colour, each month counting by
/// how much of it was really seen (QualityWeights): a short monsoon and a long dry season each
/// count by their months, not by how often the sky was clear. Where no month counts, all months
/// count the same (the support map marks those places).
///
/// The tone curve turns reflectance into the picture's colour; it is fitted once, as the median
/// Blue Marble colour for each reflectance in the same month, so the map keeps its familiar look
/// without taking any of Blue Marble's seams or haze, and it is a small CSV a person can edit.
/// Sea, where the climatology has no value, is filled from the nearest land so averaging near
/// coasts stays clean (the water itself comes from the land cover and the heights).
///
/// Results, in Output:
///   timeless.png         the picture (sRGB, 7200 x 3600, 0.05 degree), the surface recipe's colourImage
///   timeless_{r,g,b}.tif its linear colour before the tone curve (NaN at sea), to inspect or edit
///   support.png          grey: how many months counted (white: all 12); red: no month counted
///   month_MM.png         with --months: each month through the same tone curve, for checking
/// </summary>
public static class Timeless
{
    public const int Width = 7200, Height = 3600;
    private const double Step = 0.05;
    private static readonly int[] Bands = { 1, 4, 3 }; // MODIS bands for red, green, blue

    public static int Run(string recipePath, bool retone, bool months, bool pattern = false)
    {
        TimelessRecipe recipe = TimelessRecipe.Load(recipePath);
        if (pattern) return TimelessPattern.Run(recipe);
        string folder = recipe.Resolve(recipe.Climatology), output = recipe.Resolve(recipe.Output);
        Directory.CreateDirectory(output);
        var (kVol, kGeo) = Kernels(recipe.SolarZenithDeg);
        Console.WriteLine($"Timeless colour from {folder}");
        Console.WriteLine($"  sun {recipe.SolarZenithDeg:0.#} degrees from straight up: reflectance = isotropic {kVol:+0.00000;-0.00000} x volumetric {kGeo:+0.00000;-0.00000} x geometric");
        var (v0, g0) = Kernels(0);
        if (Math.Abs(v0) > 1e-9 || Math.Abs(g0) > 1e-9) throw new InvalidOperationException($"The kernels should be 0 with the sun straight up, got {v0}, {g0}.");

        long n = (long)Width * Height;
        var logSum = new double[3][] { new double[n], new double[n], new double[n] };
        var plainSum = new double[3][] { new double[n], new double[n], new double[n] };
        var weightSum = new float[n];
        var monthsSeen = new byte[n];
        float[][] toneMonth = null;
        var monthColours = months ? new float[12][][] : null;
        int monthsFound = 0;
        bool anyQuality = false;
        var cache = new BlockCache(1L << 30);

        for (int month = 1; month <= 12; month++)
        {
            var rgb = new float[3][];
            bool complete = true;
            for (int c = 0; c < 3 && complete; c++)
            {
                rgb[c] = Reflectance(folder, Bands[c], month, kVol, kGeo, cache);
                complete = rgb[c] != null;
            }

            if (!complete) { Console.WriteLine($"  month {month:00}: not all files there, left out"); continue; }
            monthsFound++;
            float[] weight = MonthWeight(recipe, folder, month, cache, out bool hasQuality);
            anyQuality |= hasQuality;
            Parallel.For(0, Height, y =>
            {
                for (int x = 0; x < Width; x++)
                {
                    long i = (long)y * Width + x;
                    float r = rgb[0][i], g = rgb[1][i], b = rgb[2][i];
                    if (!(r > 0 && g > 0 && b > 0)) continue;
                    float w = weight[i];
                    monthsSeen[i]++;
                    for (int c = 0; c < 3; c++)
                    {
                        double l = Math.Log(Math.Min(rgb[c][i], 1f));
                        logSum[c][i] += w * l;
                        plainSum[c][i] += l;
                    }

                    weightSum[i] += w;
                }
            });
            if (month == recipe.ToneMonth) toneMonth = rgb;
            if (monthColours != null) monthColours[month - 1] = rgb;
            Console.WriteLine($"  month {month:00}: read{(hasQuality ? ", weighted by quality" : ", no quality file: counts fully")}");
        }

        if (monthsFound == 0) throw new InvalidDataException($"No complete month in {folder}. Run prepare_brdf_climatology.ps1 first.");
        if (!anyQuality) Console.WriteLine("  no quality files: every month counted fully");

        // The typical year, linear light.
        var base3 = new float[3][] { new float[n], new float[n], new float[n] };
        var support = new byte[n * 3];
        long land = 0, unsupported = 0;
        Parallel.For(0, Height, () => (0L, 0L), (y, _, acc) =>
        {
            for (int x = 0; x < Width; x++)
            {
                long i = (long)y * Width + x;
                if (monthsSeen[i] == 0) { for (int c = 0; c < 3; c++) base3[c][i] = float.NaN; continue; }
                acc.Item1++;
                bool weighted = weightSum[i] > 1e-6f;
                if (!weighted) acc.Item2++;
                for (int c = 0; c < 3; c++)
                    base3[c][i] = (float)Math.Exp(weighted ? logSum[c][i] / weightSum[i] : plainSum[c][i] / monthsSeen[i]);
                byte grey = (byte)Math.Round(Math.Min(weightSum[i], 12f) / 12f * 255);
                support[i * 3] = weighted ? grey : (byte)220;
                support[i * 3 + 1] = weighted ? grey : (byte)40;
                support[i * 3 + 2] = weighted ? grey : (byte)40;
            }

            return acc;
        }, acc => { lock (support) { land += acc.Item1; unsupported += acc.Item2; } });
        Console.WriteLine($"  land: {land:N0} pixels; with no month counted (all months used): {unsupported:N0} ({(double)unsupported / Math.Max(land, 1):0.0%})");

        // The tone curve: fitted, or read.
        string tonePath = recipe.Resolve(recipe.Tone);
        if (retone || !File.Exists(tonePath))
        {
            if (toneMonth == null) throw new InvalidDataException($"Fitting the tone curve needs month {recipe.ToneMonth}, which is missing.");
            if (string.IsNullOrWhiteSpace(recipe.ToneReference)) throw new InvalidDataException("Fitting the tone curve needs \"toneReference\".");
            FitTone(toneMonth, recipe.Resolve(recipe.ToneReference), tonePath);
        }

        ToneCurve tone = ToneCurve.Load(tonePath);
        Console.WriteLine($"  tone curve: {tonePath} ({tone.Points} points)");

        foreach (var (c, name) in new[] { (0, "r"), (1, "g"), (2, "b") })
            TiffFile.WriteFloatGeoTiff(Path.Combine(output, $"timeless_{name}.tif"), Width, Height, base3[c], -180, 90, Step);
        PicturePatches.WriteRgba(Path.Combine(output, "support.png"), Width, Height, support, null);
        PicturePatches.WriteRgba(Path.Combine(output, "timeless.png"), Width, Height, Picture(base3, tone), null);
        if (monthColours != null)
        {
            for (int m = 0; m < 12; m++)
                if (monthColours[m] != null) PicturePatches.WriteRgba(Path.Combine(output, $"month_{m + 1:00}.png"), Width, Height, Picture(monthColours[m], tone), null);
        }

        Console.WriteLine($"  written to {output}");
        return 0;
    }

    /// <summary>
    /// The RossThick and LiSparseReciprocal kernels for a view straight down and the sun at the
    /// given angle (MODIS BRDF, h/b = 2, b/r = 1). Both are 0 with the sun straight up.
    /// </summary>
    public static (double Vol, double Geo) Kernels(double solarZenithDeg)
    {
        double ts = solarZenithDeg * Math.PI / 180, tv = 0, phi = 0;
        double cosXi = Math.Cos(ts) * Math.Cos(tv) + Math.Sin(ts) * Math.Sin(tv) * Math.Cos(phi);
        double xi = Math.Acos(Math.Clamp(cosXi, -1, 1));
        double vol = ((Math.PI / 2 - xi) * cosXi + Math.Sin(xi)) / (Math.Cos(ts) + Math.Cos(tv)) - Math.PI / 4;

        const double hb = 2, br = 1;
        double tsp = Math.Atan(br * Math.Tan(ts)), tvp = Math.Atan(br * Math.Tan(tv));
        double cosXip = Math.Cos(tsp) * Math.Cos(tvp) + Math.Sin(tsp) * Math.Sin(tvp) * Math.Cos(phi);
        double d = Math.Sqrt(Math.Max(0, Math.Tan(tsp) * Math.Tan(tsp) + Math.Tan(tvp) * Math.Tan(tvp) - 2 * Math.Tan(tsp) * Math.Tan(tvp) * Math.Cos(phi)));
        double secS = 1 / Math.Cos(tsp), secV = 1 / Math.Cos(tvp);
        double cost = hb * Math.Sqrt(d * d + Math.Pow(Math.Tan(tsp) * Math.Tan(tvp) * Math.Sin(phi), 2)) / (secS + secV);
        double t = Math.Acos(Math.Clamp(cost, -1, 1));
        double overlap = (t - Math.Sin(t) * Math.Cos(t)) * (secS + secV) / Math.PI;
        double geo = overlap - secS - secV + 0.5 * (1 + cosXip) * secS * secV;
        return (vol, geo);
    }

    /// <summary>One band's reflectance for a month, on the plain 0.05 degree grid (NaN at sea); null if a file is missing.</summary>
    private static float[] Reflectance(string folder, int band, int month, double kVol, double kGeo, BlockCache cache)
    {
        var parts = new float[3][];
        string[] names = { "isotropic", "volumetric", "geometric" };
        double west = -180, north = 90;
        for (int p = 0; p < 3; p++)
        {
            string path = Path.Combine(folder, $"brdf_B{band}_m{month:00}_{names[p]}.tif");
            if (!File.Exists(path)) return null;
            using TiffFile file = TiffFile.Open(path);
            if (file.Width != Width || file.Height != Height) throw new InvalidDataException($"{path} is {file.Width} x {file.Height}, not {Width} x {Height}.");
            parts[p] = new float[(long)Width * Height];
            file.ReadWindow(0, 0, Width, Height, parts[p], cache);
            if (file.HasGeoreference) { west = file.OriginX; north = file.OriginY; }
        }

        long n = (long)Width * Height;
        var raw = new float[n];
        for (long i = 0; i < n; i++)
        {
            float iso = parts[0][i], vol = parts[1][i], geo = parts[2][i];
            raw[i] = iso < 0 || vol < 0 || geo < 0 ? float.NaN : (float)((iso + kVol * vol + kGeo * geo) * 1e-4);
        }

        return ToPlainGrid(raw, west, north);
    }

    /// <summary>
    /// Moves a grid whose corner is at (west, north) onto the plain 0.05 degree grid (corner at
    /// 180 W, 90 N), by bilinear weights over the known neighbours. The climatology sits 1/240
    /// degree inside, a twelfth of a pixel, so plain pixel x reads source pixel x - 1/12 (its
    /// centre lies that far west of the source's pixel x).
    /// </summary>
    private static float[] ToPlainGrid(float[] source, double west, double north)
    {
        double sx = (west + 180) / Step, sy = (90 - north) / Step;
        if (Math.Abs(sx) < 1e-6 && Math.Abs(sy) < 1e-6) return source;
        var o = new float[source.Length];
        Parallel.For(0, Height, y =>
        {
            double v = y - sy;
            int y0 = (int)Math.Floor(v);
            double fy = v - y0;
            for (int x = 0; x < Width; x++)
            {
                double u = x - sx;
                int x0 = (int)Math.Floor(u);
                double fx = u - x0, sum = 0, wsum = 0;
                for (int k = 0; k < 4; k++)
                {
                    int xx = x0 + k % 2, yy = y0 + k / 2;
                    if (yy < 0 || yy >= Height) continue;
                    xx = (xx % Width + Width) % Width;
                    float s = source[(long)yy * Width + xx];
                    if (float.IsNaN(s)) continue;
                    double w = (k % 2 == 0 ? 1 - fx : fx) * (k / 2 == 0 ? 1 - fy : fy);
                    sum += w * s; wsum += w;
                }

                o[(long)y * Width + x] = wsum > 0.25 ? (float)(sum / wsum) : float.NaN;
            }
        });
        return o;
    }

    /// <summary>How much a month counts at each place: the least of its three bands' quality weights (1 everywhere without quality files).</summary>
    private static float[] MonthWeight(TimelessRecipe recipe, string folder, int month, BlockCache cache, out bool hasQuality)
    {
        long n = (long)Width * Height;
        var weight = new float[n];
        Array.Fill(weight, 1f);
        hasQuality = false;
        var lookup = new float[256];
        foreach (double[] range in recipe.QualityWeights)
            for (int s = (int)range[0]; s <= (int)range[1] && s < 256; s++) lookup[s] = (float)range[2];
        var missing = new List<int>();
        foreach (int band in Bands)
        {
            string path = QualityPath(recipe, folder, band, month);
            if (path == null) { missing.Add(band); continue; }
            hasQuality = true;
            using TiffFile file = TiffFile.Open(path);
            var q = new float[n];
            file.ReadWindow(0, 0, Width, Height, q, cache);
            q = ToPlainGridNearest(q, file.OriginX, file.OriginY);
            for (long i = 0; i < n; i++)
            {
                float s = q[i];
                float w = s >= 0 && s < 256 ? lookup[(int)s] : 0;
                if (w < weight[i]) weight[i] = w;
            }
        }

        // Some bands with quality and some without: the missing ones count fully, which is
        // almost certainly a download that stopped. Said aloud rather than taken quietly.
        if (hasQuality && missing.Count > 0)
            Console.WriteLine($"  WARNING month {month:00}: no quality file for band(s) {string.Join(", ", missing)}; only the others weight it");

        return weight;
    }

    private static string QualityPath(TimelessRecipe recipe, string folder, int band, int month)
    {
        // ECMWF's quality files hold a single layer, converted to quality_B1_m07.tif.
        string single = Path.Combine(folder, $"quality_B{band}_m{month:00}.tif");
        if (File.Exists(single)) return single;
        string prefix = $"quality_B{band}_m{month:00}_";
        if (!string.IsNullOrWhiteSpace(recipe.QualityLayer))
        {
            string p = Path.Combine(folder, prefix + recipe.QualityLayer + ".tif");
            return File.Exists(p) ? p : null;
        }

        return Directory.Exists(folder) ? Directory.EnumerateFiles(folder, prefix + "*.tif").OrderBy(f => f, StringComparer.Ordinal).FirstOrDefault() : null;
    }

    /// <summary>A category grid moved onto the plain grid by the nearest pixel (categories are not averaged).</summary>
    private static float[] ToPlainGridNearest(float[] source, double west, double north)
    {
        int sx = (int)Math.Round((west + 180) / Step), sy = (int)Math.Round((90 - north) / Step);
        if (sx == 0 && sy == 0) return source;
        var o = new float[source.Length];
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
            {
                int yy = Math.Clamp(y - sy, 0, Height - 1), xx = ((x - sx) % Width + Width) % Width;
                o[(long)y * Width + x] = source[(long)yy * Width + xx];
            }

        return o;
    }

    /// <summary>The sRGB picture: each colour through the tone curve, sea filled from the nearest land.</summary>
    private static byte[] Picture(float[][] linear, ToneCurve tone)
    {
        long n = (long)Width * Height;
        var shown = new float[3][] { new float[n], new float[n], new float[n] };
        var known = new bool[n];
        Parallel.For(0, Height, y =>
        {
            for (int x = 0; x < Width; x++)
            {
                long i = (long)y * Width + x;
                known[i] = !float.IsNaN(linear[0][i]);
                for (int c = 0; c < 3; c++) shown[c][i] = known[i] ? tone.Map(c, linear[c][i]) : 0;
            }
        });
        for (int c = 0; c < 3; c++) PushPull(shown[c], known, Width, Height);
        var rgb = new byte[n * 3];
        Parallel.For(0, Height, y =>
        {
            for (int x = 0; x < Width; x++)
            {
                long i = (long)y * Width + x;
                for (int c = 0; c < 3; c++) rgb[i * 3 + c] = LinearToSrgbByte(shown[c][i]);
            }
        });
        return rgb;
    }

    /// <summary>Fills the unknown pixels smoothly from the known ones: averages down a pyramid, then back up.</summary>
    internal static void PushPull(float[] values, bool[] known, int w, int h)
    {
        if (w <= 1 || h <= 1) return;
        int cw = (w + 1) / 2, ch = (h + 1) / 2;
        var coarse = new float[(long)cw * ch];
        var coarseKnown = new bool[coarse.Length];
        for (int y = 0; y < ch; y++)
            for (int x = 0; x < cw; x++)
            {
                double s = 0;
                int k = 0;
                for (int dy = 0; dy < 2; dy++)
                    for (int dx = 0; dx < 2; dx++)
                    {
                        int xx = 2 * x + dx, yy = 2 * y + dy;
                        if (xx >= w || yy >= h) continue;
                        long i = (long)yy * w + xx;
                        if (known[i]) { s += values[i]; k++; }
                    }

                if (k > 0) { coarse[(long)y * cw + x] = (float)(s / k); coarseKnown[(long)y * cw + x] = true; }
            }

        if (coarseKnown.Any(b => !b)) PushPull(coarse, coarseKnown, cw, ch);
        // Back up bilinearly, so the filled sea is smooth rather than a grid of squares.
        Parallel.For(0, h, y =>
        {
            double v = Math.Clamp((y + 0.5) / 2 - 0.5, 0, ch - 1);
            int y0 = (int)v, y1 = Math.Min(y0 + 1, ch - 1);
            double fy = v - y0;
            for (int x = 0; x < w; x++)
            {
                long i = (long)y * w + x;
                if (known[i]) continue;
                double u = Math.Clamp((x + 0.5) / 2 - 0.5, 0, cw - 1);
                int x0 = (int)u, x1 = Math.Min(x0 + 1, cw - 1);
                double fx = u - x0;
                values[i] = (float)((coarse[(long)y0 * cw + x0] * (1 - fx) + coarse[(long)y0 * cw + x1] * fx) * (1 - fy)
                                  + (coarse[(long)y1 * cw + x0] * (1 - fx) + coarse[(long)y1 * cw + x1] * fx) * fy);
            }
        });
    }

    private static byte LinearToSrgbByte(float v)
    {
        double l = Math.Clamp(v, 0, 1);
        double s = l <= 0.0031308 ? l * 12.92 : 1.055 * Math.Pow(l, 1 / 2.4) - 0.055;
        return (byte)Math.Round(s * 255);
    }

    /// <summary>
    /// Fits the tone curve: for each band of reflectance, the median colour of the reference picture
    /// (averaged over the same 0.05 degree pixels, linear light) where the month is cleanly seen,
    /// away from coasts and without Blue Marble's grey snow and cloud.
    /// </summary>
    private static void FitTone(float[][] month, string referencePath, string tonePath)
    {
        Console.WriteLine($"  fitting the tone curve to {Path.GetFileName(referencePath)}");
        byte[] reference = PngImage.ReadRgb(referencePath, out int rw, out int rh);
        if (rw % Width != 0 || rh % Height != 0 || rw / Width != rh / Height)
            throw new InvalidDataException($"The tone reference is {rw} x {rh}; it must be a whole multiple of {Width} x {Height}.");
        int f = rw / Width;
        const int Bins = 120;
        const double LogLow = -6.2, LogHigh = 0; // reflectance 0.002 to 1
        var samples = new List<float>[3][];
        for (int c = 0; c < 3; c++) { samples[c] = new List<float>[Bins]; for (int b = 0; b < Bins; b++) samples[c][b] = new List<float>(); }
        long used = 0;
        for (int y = 1; y < Height - 1; y++)
        {
            double latitude = 90 - (y + 0.5) * Step;
            if (Math.Abs(latitude) > 80) continue;
            for (int x = 1; x < Width - 1; x++)
            {
                long i = (long)y * Width + x;
                bool inland = true;
                for (int dy = -1; dy <= 1 && inland; dy++)
                    for (int dx = -1; dx <= 1 && inland; dx++)
                        if (float.IsNaN(month[0][(long)(y + dy) * Width + x + dx])) inland = false;
                if (!inland) continue;
                double r = 0, g = 0, b = 0;
                bool clean = true;
                for (int dy = 0; dy < f && clean; dy++)
                    for (int dx = 0; dx < f; dx++)
                    {
                        long at = ((long)(y * f + dy) * rw + x * f + dx) * 3;
                        byte sr = reference[at], sg = reference[at + 1], sb = reference[at + 2];
                        int high = Math.Max(sr, Math.Max(sg, sb)), low = Math.Min(sr, Math.Min(sg, sb));
                        if (high == 0 || (low > 150 && high - low < 32)) { clean = false; break; }
                        r += ColourTable.SrgbToLinear[sr]; g += ColourTable.SrgbToLinear[sg]; b += ColourTable.SrgbToLinear[sb];
                    }

                if (!clean) continue;
                double count = f * f;
                double[] refColour = { r / count, g / count, b / count };
                for (int c = 0; c < 3; c++)
                {
                    double l = Math.Log(Math.Max(month[c][i], 1e-4));
                    int bin = (int)((l - LogLow) / (LogHigh - LogLow) * Bins);
                    if (bin >= 0 && bin < Bins) samples[c][bin].Add((float)refColour[c]);
                }

                used++;
            }
        }

        Console.WriteLine($"  tone curve from {used:N0} pixels");
        var sb2 = new StringBuilder();
        sb2.AppendLine("# The tone curve of the timeless picture (terrain timeless): reflectance looking straight down,");
        sb2.AppendLine("# then the colour the picture shows for it in red, green and blue, as linear light from 0 to 1.");
        sb2.AppendLine("# Fitted as the median Blue Marble July colour for each reflectance; edit freely, then run");
        sb2.AppendLine("# terrain timeless again (without --retone, which would fit it anew). Between rows it is");
        sb2.AppendLine("# interpolated; below the first row it runs straight to 0, above the last straight to 1 at 1.");
        sb2.AppendLine("reflectance,r,g,b");
        var curves = new double[3][];
        for (int c = 0; c < 3; c++)
        {
            // Only the reflectances that hold all but the darkest 0.1% and the brightest 0.5% of the
            // samples. The brightest land kept (salt and pale sand) is no guide to ice, which Blue
            // Marble shows white but the fit leaves out with the clouds: held at the sand's colour,
            // Greenland came out tan. Past the last row the curve runs straight up to white.
            long total = samples[c].Sum(list => (long)list.Count), seen = 0;
            int firstBin = 0, lastBin = Bins - 1;
            for (int b = 0; b < Bins; b++)
            {
                if (seen < total * 0.001) firstBin = b;
                seen += samples[c][b].Count;
                if (seen <= total * 0.995) lastBin = b;
            }

            curves[c] = new double[Bins];
            for (int b = 0; b < Bins; b++)
            {
                var list = samples[c][b];
                if (list.Count < 200 || b < firstBin || b > lastBin) { curves[c][b] = double.NaN; continue; }
                list.Sort();
                curves[c][b] = list[list.Count / 2];
            }

            // Never darker for brighter ground.
            double best = 0;
            for (int b = 0; b < Bins; b++) if (!double.IsNaN(curves[c][b])) curves[c][b] = best = Math.Max(best, curves[c][b]);
        }

        for (int b = 0; b < Bins; b++)
        {
            if (curves.All(cv => double.IsNaN(cv[b]))) continue;
            double refl = Math.Exp(LogLow + (b + 0.5) * (LogHigh - LogLow) / Bins);
            string V(double v) => double.IsNaN(v) ? "" : v.ToString("0.000000", CultureInfo.InvariantCulture);
            sb2.AppendLine($"{refl.ToString("0.000000", CultureInfo.InvariantCulture)},{V(curves[0][b])},{V(curves[1][b])},{V(curves[2][b])}");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(tonePath)!);
        File.WriteAllText(tonePath, sb2.ToString());
        Console.WriteLine($"  tone curve written to {tonePath}");
    }
}

/// <summary>A tone curve per colour: points of (reflectance, shown linear light), from a CSV; an empty cell skips that colour's point.</summary>
public sealed class ToneCurve
{
    private readonly List<(double X, double Y)>[] _points = { new(), new(), new() };

    public int Points => _points.Max(p => p.Count);

    public static ToneCurve Load(string path)
    {
        var curve = new ToneCurve();
        foreach (string line in File.ReadLines(path))
        {
            string t = line.Trim();
            if (t.Length == 0 || t.StartsWith('#') || t.StartsWith("reflectance", StringComparison.OrdinalIgnoreCase)) continue;
            string[] cells = t.Split(',');
            double x = double.Parse(cells[0], CultureInfo.InvariantCulture);
            for (int c = 0; c < 3 && c + 1 < cells.Length; c++)
                if (cells[c + 1].Trim().Length > 0) curve._points[c].Add((x, double.Parse(cells[c + 1], CultureInfo.InvariantCulture)));
        }

        for (int c = 0; c < 3; c++)
        {
            curve._points[c].Sort((a, b) => a.X.CompareTo(b.X));
            if (curve._points[c].Count < 2) throw new InvalidDataException($"{path}: the tone curve needs at least two points for each colour.");
        }

        return curve;
    }

    /// <summary>The shown linear light for a reflectance, in colour c (0 red, 1 green, 2 blue).</summary>
    public float Map(int c, float reflectance)
    {
        var p = _points[c];
        double x = reflectance;
        if (x <= p[0].X) return (float)(p[0].Y * Math.Max(x, 0) / p[0].X);
        if (x >= p[^1].X)
        {
            var (lx, ly) = p[^1];
            return (float)(lx >= 1 ? ly : ly + (Math.Min(x, 1) - lx) / (1 - lx) * (1 - ly));
        }

        int lo = 0, hi = p.Count - 1;
        while (hi - lo > 1) { int mid = (lo + hi) / 2; if (p[mid].X <= x) lo = mid; else hi = mid; }
        double f = (Math.Log(x) - Math.Log(p[lo].X)) / (Math.Log(p[hi].X) - Math.Log(p[lo].X));
        return (float)(p[lo].Y + f * (p[hi].Y - p[lo].Y));
    }
}
