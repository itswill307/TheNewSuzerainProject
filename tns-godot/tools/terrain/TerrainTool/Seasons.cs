using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;

namespace Tns.Tools.Terrain;

/// <summary>
/// The colour of each month (seasons on top of the timeless map):
///
///   terrain seasons &lt;surface recipe&gt; &lt;output folder&gt; [--months 1,7] [--region w,s,e,n[;...]]
///       [--far-cells N] [--place]
///
/// Without --months all twelve, without --region the whole world: the map needs both. For each
/// month it measures every kind of ground's colour from that month's picture (month_MM.png beside
/// the recipe's colourImage, made by terrain timeless --months), the same way the timeless colours
/// were measured, and writes:
///
/// - kind_MM.png: one world map per kind, as cover_colours.png, of the month's colour over the
///   timeless colour. The game multiplies each kind's colour by it up close.
/// - adjust_MM.png (2 cells a degree): what the kinds miss in each place. The kinds' colours are
///   measured over a wide neighbourhood, so a place whose seasons are stronger or weaker than its
///   neighbourhood's (the Sahel's wet and dry seasons) would come out softened. This is the month's
///   picture over the timeless picture in the cell, divided by what the kinds there predict,
///   kept between a half and twice. The game multiplies the kinds' colours by it up close too.
/// - far_MM.png: the change of the distant colour: the kinds of the cell mixed by their share of the
///   land as it is after any edits (landCoverEdits, landCoverFill), in the colours the game shows
///   them in (classColours, coverColourEdits), times adjust. So a repainted place takes the seasons
///   of its new kind, and far and near agree.
/// - with --place, for comparison: place_MM.png, the month's picture over the timeless picture pixel
///   by pixel (5.6 km), and kind_neutral.png (no change), for -- --season-place in the game.
///
/// Each value is a change per channel in linear light, stored as 128 + log2(change) / 3 x 127,
/// so 128 is no change and the range is an eighth to eight times.
/// </summary>
public static class Seasons
{
    public const double LogRange = 3.0;

    /// <summary>How far adjust may move a kind's seasonal colour: between a half and twice.</summary>
    private const double AdjustLimit = 2.0;

    /// <summary>Kinds whose colour changes with the seasons; bare ground, towns, ice and water keep theirs.</summary>
    private static readonly bool[] Seasonal =
    {
        true, true, true, true, false, false, false, false, true, true, true,
    };

    public static readonly List<(double W, double S, double E, double N)> World = new() { (-180, -90, 180, 90) };

    public static int Run(SurfaceRecipe recipe, string output, int[] months, List<(double W, double S, double E, double N)> regions, int farCellsPerDegree, bool place, int threads)
    {
        Directory.CreateDirectory(output);
        string cachePath = recipe.Resolve(recipe.ColourCache);
        ColourTable timeless = ColourTable.Load(cachePath);
        ColourTable shown = CoverReading.Shown(recipe, ColourTable.Load(cachePath));
        Console.WriteLine($"  timeless colours from {cachePath}");
        using var original = new LandCover(recipe.Resolve(recipe.LandCover), 1L << 30);
        using LandCover fill = CoverReading.OpenFill(recipe, original);
        string editsFolder = string.IsNullOrWhiteSpace(recipe.LandCoverEdits) ? null : recipe.Resolve(recipe.LandCoverEdits);
        using LandCover edited = editsFolder != null ? new LandCover(recipe.Resolve(recipe.LandCover), 1L << 30, editsFolder) : null;
        if (edited != null) Console.WriteLine($"  far colour from the edited land cover in {editsFolder}");

        string timelessPath = recipe.Resolve(recipe.ColourImage);
        byte[] timelessPicture = PngImage.ReadRgb(timelessPath, out int width, out int height);
        if (place) SaveKinds(Path.Combine(output, "kind_neutral.png"), (c, x, y) => (128, 128, 128));
        // Each far cell's kinds, counted once for all the months: as the ground was measured, and as
        // the map shows it.
        int[][] before = CountKinds(original, fill, regions, farCellsPerDegree, threads);
        int[][] after = edited != null ? CountKinds(edited, fill, regions, farCellsPerDegree, threads) : before;

        foreach (int month in months)
        {
            string picturePath = Path.Combine(Path.GetDirectoryName(timelessPath)!, $"month_{month:00}.png");
            byte[] picture = PngImage.ReadRgb(picturePath, out int pw, out int ph);
            if (pw != width || ph != height) throw new InvalidDataException($"{picturePath} is not the size of {timelessPath}.");
            Console.WriteLine($"  month {month}: measuring each kind's colour from {Path.GetFileName(picturePath)}");
            ColourTable monthly = ColourTable.Measure(original, picture, pw, ph, recipe.ColourRadiusKm, threads, recipe.ColourForestCap);

            SaveKindGains(Path.Combine(output, $"kind_{month:00}.png"), timeless, monthly);
            SaveFarAndAdjust(output, month, timeless, shown, monthly, before, after, timelessPicture, picture, width, height, farCellsPerDegree, threads);
            if (place) SavePlaceGains(Path.Combine(output, $"place_{month:00}.png"), timelessPicture, picture, width, height, regions);
        }

        Console.WriteLine($"Seasons written to {output}");
        return 0;
    }

    public static byte Encode(double gain) =>
        (byte)Math.Clamp(Math.Round(128 + Math.Log2(Math.Max(gain, 1e-6)) / LogRange * 127), 1, 255);

    private static void SaveKinds(string path, Func<int, int, int, (byte, byte, byte)> value)
    {
        int w = ColourTable.AtlasWidth, h = ColourTable.AtlasHeight;
        var canvas = new Canvas(w, h * Cover.Count, (128, 128, 128));
        for (int c = 0; c < Cover.Count; c++)
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    canvas.Set(x, c * h + y, value(c, x, y));
        canvas.SavePng(path);
    }

    /// <summary>Each kind's month colour over its timeless colour, averaged over the atlas's half-degree pixels (2 x 2 cells).</summary>
    private static void SaveKindGains(string path, ColourTable timeless, ColourTable monthly)
    {
        const int scale = ColourTable.Width / ColourTable.AtlasWidth;
        double clipped = 0, counted = 0;
        SaveKinds(path, (c, x, y) =>
        {
            if (!Seasonal[c]) return (128, 128, 128);
            float[] t = timeless.Grid(c), m = monthly.Grid(c);
            var gain = new byte[3];
            for (int k = 0; k < 3; k++)
            {
                double ts = 0, ms = 0;
                for (int dy = 0; dy < scale; dy++)
                    for (int dx = 0; dx < scale; dx++)
                    {
                        int i = ((y * scale + dy) * ColourTable.Width + x * scale + dx) * 3 + k;
                        ts += t[i];
                        ms += m[i];
                    }

                double g = ms / Math.Max(ts, 1e-5);
                counted++;
                if (Math.Abs(Math.Log2(Math.Max(g, 1e-6))) > LogRange) clipped++;
                gain[k] = Encode(g);
            }

            return (gain[0], gain[1], gain[2]);
        });
        Console.WriteLine($"    {Path.GetFileName(path)}: {clipped / counted:P2} of kind values past the range");
    }

    /// <summary>
    /// How many land cover pixels of each kind lie in each far cell inside the regions (water
    /// included; the predictions leave it out); null for cells outside them.
    /// </summary>
    private static int[][] CountKinds(LandCover cover, LandCover fill, List<(double W, double S, double E, double N)> regions, int cellsPerDegree, int threads)
    {
        int w = 360 * cellsPerDegree, h = 180 * cellsPerDegree;
        var result = new int[w * h][];
        double pixelsPerCell = cover.PixelsPerDegree / (double)cellsPerDegree;
        long Edge(int cell) => (long)Math.Round(cell * pixelsPerCell);
        foreach (var region in regions)
        {
            int x0 = Math.Max(0, (int)Math.Floor((region.W + 180) * cellsPerDegree)), x1 = Math.Min(w, (int)Math.Ceiling((region.E + 180) * cellsPerDegree));
            int y0 = Math.Max(0, (int)Math.Floor((90 - region.N) * cellsPerDegree)), y1 = Math.Min(h, (int)Math.Ceiling((90 - region.S) * cellsPerDegree));
            Parallel.For(y0, y1, new ParallelOptions { MaxDegreeOfParallelism = threads }, y =>
            {
                long top = Edge(y), bottom = Edge(y + 1);
                long left = Edge(x0), right = Edge(x1);
                int rows = (int)(bottom - top), columns = (int)(right - left);
                var classes = new byte[rows * columns];
                CoverReading.ReadFilled(cover, fill, left, top, columns, rows, classes);
                for (int x = x0; x < x1; x++)
                {
                    var counts = new int[Cover.Count];
                    int a = (int)(Edge(x) - left), b = (int)(Edge(x + 1) - left);
                    for (int r = 0; r < rows; r++)
                        for (int col = a; col < b; col++)
                        {
                            byte k = classes[r * columns + col];
                            if (k < Cover.Count) counts[k]++;
                        }

                    result[y * w + x] = counts;
                }
            });
            Console.WriteLine($"  kinds counted in {region.W},{region.S},{region.E},{region.N} ({cellsPerDegree} cells a degree)");
        }

        return result;
    }

    /// <summary>
    /// The change the kinds of a cell predict for the month: each kind's colour (from
    /// <paramref name="colours"/>) times its change (monthly over timeless), mixed by the kinds'
    /// counts, over the same mix without the change. Linear light. Null where the cell has no land.
    /// </summary>
    private static double[] KindsPredict(int[] counts, ColourTable colours, ColourTable timeless, ColourTable monthly, double latitude, double longitude)
    {
        if (counts == null) return null;
        double[] baseSum = new double[3], monthSum = new double[3];
        for (int c = 0; c < Cover.Count; c++)
        {
            if (counts[c] == 0 || c == Cover.Water) continue;
            var s = colours.Sample(c, latitude, longitude);
            double gr = 1, gg = 1, gb = 1;
            if (Seasonal[c])
            {
                var t = timeless.Sample(c, latitude, longitude);
                var m = monthly.Sample(c, latitude, longitude);
                gr = m.R / Math.Max(t.R, 1e-5); gg = m.G / Math.Max(t.G, 1e-5); gb = m.B / Math.Max(t.B, 1e-5);
            }

            baseSum[0] += counts[c] * s.R; baseSum[1] += counts[c] * s.G; baseSum[2] += counts[c] * s.B;
            monthSum[0] += counts[c] * s.R * gr; monthSum[1] += counts[c] * s.G * gg; monthSum[2] += counts[c] * s.B * gb;
        }

        if (baseSum[0] + baseSum[1] + baseSum[2] <= 0) return null;
        return new[] { monthSum[0] / Math.Max(baseSum[0], 1e-6), monthSum[1] / Math.Max(baseSum[1], 1e-6), monthSum[2] / Math.Max(baseSum[2], 1e-6) };
    }

    private static void SaveFarAndAdjust(string output, int month, ColourTable timeless, ColourTable shown, ColourTable monthly,
        int[][] before, int[][] after, byte[] timelessPicture, byte[] picture, int width, int height, int cellsPerDegree, int threads)
    {
        int w = 360 * cellsPerDegree, h = 180 * cellsPerDegree;
        if (width % w != 0 || height % h != 0) throw new InvalidDataException($"The {width} x {height} picture does not divide into {w} x {h} cells.");
        int step = width / w;
        var far = new Canvas(w, h, (128, 128, 128));
        var adjust = new Canvas(w, h, (128, 128, 128));
        double limit = Math.Log2(AdjustLimit);
        int limited = 0, adjusted = 0;
        Parallel.For(0, h, new ParallelOptions { MaxDegreeOfParallelism = threads }, y =>
        {
            double latitude = 90 - (y + 0.5) / cellsPerDegree;
            for (int x = 0; x < w; x++)
            {
                double longitude = (x + 0.5) / cellsPerDegree - 180;
                double[] measured = KindsPredict(before[y * w + x], timeless, timeless, monthly, latitude, longitude);
                double[] shownNow = KindsPredict(after[y * w + x], shown, timeless, monthly, latitude, longitude);
                if (shownNow == null) continue;
                // The cell's own change, from the pictures, over what its kinds predict.
                var r = new double[] { 1, 1, 1 };
                if (measured != null)
                {
                    double[] t = new double[3], m = new double[3];
                    for (int dy = 0; dy < step; dy++)
                        for (int dx = 0; dx < step; dx++)
                        {
                            long i = ((long)(y * step + dy) * width + x * step + dx) * 3;
                            for (int k = 0; k < 3; k++)
                            {
                                t[k] += ColourTable.SrgbToLinear[timelessPicture[i + k]];
                                m[k] += ColourTable.SrgbToLinear[picture[i + k]];
                            }
                        }

                    // Only the cell's seasonal land counts in full: the monthly pictures are unreliable over
                    // ice (Greenland's came out half as bright in April), and at a coast the sea dilutes them.
                    int[] counts = before[y * w + x];
                    double all = 0, seasonal = 0;
                    for (int c = 0; c < Cover.Count; c++)
                    {
                        all += counts[c];
                        if (Seasonal[c]) seasonal += counts[c];
                    }

                    double weight = all > 0 ? seasonal / all : 0;
                    bool hit = false;
                    for (int k = 0; k < 3; k++)
                    {
                        double own = m[k] / Math.Max(t[k], 1e-5);
                        double log = Math.Log2(Math.Max(own / Math.Max(measured[k], 1e-6), 1e-6));
                        if (Math.Abs(log) > limit) hit = true;
                        r[k] = Math.Pow(2, weight * Math.Clamp(log, -limit, limit));
                    }

                    System.Threading.Interlocked.Increment(ref adjusted);
                    if (hit) System.Threading.Interlocked.Increment(ref limited);
                }

                lock (far)
                {
                    far.Set(x, y, (Encode(shownNow[0] * r[0]), Encode(shownNow[1] * r[1]), Encode(shownNow[2] * r[2])));
                    adjust.Set(x, y, (Encode(r[0]), Encode(r[1]), Encode(r[2])));
                }
            }
        });
        far.SavePng(Path.Combine(output, $"far_{month:00}.png"));
        adjust.SavePng(Path.Combine(output, $"adjust_{month:00}.png"));
        Console.WriteLine($"    far_{month:00}.png, adjust_{month:00}.png: {w} x {h}; {adjusted:N0} land cells, {limited:N0} held to between a half and twice");
    }

    /// <summary>The month's picture over the timeless one, pixel by pixel, inside the regions.</summary>
    private static void SavePlaceGains(string path, byte[] timeless, byte[] month, int width, int height, List<(double W, double S, double E, double N)> regions)
    {
        var canvas = new Canvas(width, height, (128, 128, 128));
        double perDegree = width / 360.0;
        foreach (var region in regions)
        {
            int x0 = Math.Max(0, (int)Math.Floor((region.W + 180) * perDegree)), x1 = Math.Min(width, (int)Math.Ceiling((region.E + 180) * perDegree));
            int y0 = Math.Max(0, (int)Math.Floor((90 - region.N) * perDegree)), y1 = Math.Min(height, (int)Math.Ceiling((90 - region.S) * perDegree));
            for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                {
                    long i = ((long)y * width + x) * 3;
                    byte Gain(int k) => Encode(ColourTable.SrgbToLinear[month[i + k]] / Math.Max(ColourTable.SrgbToLinear[timeless[i + k]], 1e-5));
                    canvas.Set(x, y, (Gain(0), Gain(1), Gain(2)));
                }
        }

        canvas.SavePng(path);
        Console.WriteLine($"    {Path.GetFileName(path)}: {width} x {height}");
    }

    public static (double, double, double, double) ParseBox(string text)
    {
        string[] parts = text.Split(',');
        if (parts.Length != 4) throw new ArgumentException("A box is w,s,e,n.");
        double P(int i) => double.Parse(parts[i], CultureInfo.InvariantCulture);
        return (P(0), P(1), P(2), P(3));
    }
}
