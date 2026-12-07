using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Tns.Tools.Terrain;

/// <summary>
/// The sharper timeless picture (terrain timeless &lt;recipe&gt; --pattern): the 5.6 km timeless
/// picture times the light and dark of ECMWF's 1 km white-sky albedo, as GeoTIFF parts a surface
/// recipe reads as its detailImages.
///
/// The 1 km albedo is a different measurement from the picture (light from all directions, not
/// looking straight down), so only its pattern is used: each pixel over the average of the pixels
/// round it, within about 3 km, so roughly the size of one pixel of the 5.6 km picture. For several
/// months, the geometric mean of the months' patterns, so a pattern that is there all year counts
/// most. The colour of the picture stays the 5.6 km one, so the sharper picture averages to it.
///
/// Input: the recipe's "pattern" folder of 1 km GeoTIFFs named NAME_B1_m07.tif (band 1, 4, 3 for
/// red, green, blue; month 07), with nothing (-1) over the sea: prepare_brdf_climatology.ps1
/// -Pattern makes whole-world ones named wsa_..., and windows cut from the server work the same.
/// Output: in "patternOutput", NAME[_column_row]_r.tif, _g.tif and _b.tif for each 10 degree block.
/// </summary>
public static class TimelessPattern
{
    private const double Scale = 1e-4;
    private const int BlockDeg = 10;
    private const int Margin = 12; // pixels read round each block, for the average round each pixel
    private const int Radius = 3;  // box radius, applied twice: about 3 km
    /// <summary>The weight sum of two box blurs over land only: (2 x Radius + 1) to the fourth.</summary>
    private const float FullWeight = (2 * Radius + 1) * (2 * Radius + 1) * (2 * Radius + 1) * (2 * Radius + 1);
    private static readonly (int Band, string Name)[] Bands = { (1, "r"), (4, "g"), (3, "b") };

    public static int Run(TimelessRecipe recipe)
    {
        if (string.IsNullOrWhiteSpace(recipe.Pattern) || string.IsNullOrWhiteSpace(recipe.PatternOutput))
            throw new InvalidDataException("--pattern needs \"pattern\" (the 1 km files) and \"patternOutput\" in the timeless recipe.");
        string input = recipe.Resolve(recipe.Pattern), output = recipe.Resolve(recipe.PatternOutput);
        string picturePath = Path.Combine(recipe.Resolve(recipe.Output), "timeless.png");
        if (!File.Exists(picturePath)) throw new FileNotFoundException("Make the timeless picture first (terrain timeless without --pattern).", picturePath);
        byte[] picture = PngImage.ReadRgb(picturePath, out int pw, out int ph);
        double perDegree = pw / 360.0;

        // NAME_B1_m07.tif, grouped by name, then month; only months with all three bands. The
        // quality files (quality_B1_m07.tif) share the folder: they are codes, not a picture.
        var pattern = new Regex(@"^(.+)_B(\d)_m(\d\d)\.tif$", RegexOptions.IgnoreCase);
        var sets = Directory.EnumerateFiles(input, "*.tif")
            .Select(path => (path, match: pattern.Match(Path.GetFileName(path))))
            .Where(p => p.match.Success && !p.match.Groups[1].Value.StartsWith("quality", StringComparison.OrdinalIgnoreCase))
            .GroupBy(p => p.match.Groups[1].Value)
            .ToList();
        if (sets.Count == 0) throw new InvalidDataException($"No 1 km files (NAME_B1_m07.tif) in {input}.");

        // Start from an empty folder: the bake reads every part in it, and an old part left from
        // an earlier run would cover the new one where they overlap.
        if (string.Equals(Path.GetFullPath(output).TrimEnd('\\', '/'), Path.GetFullPath(input).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("\"patternOutput\" must be its own folder, not the 1 km files' folder.");
        Directory.CreateDirectory(output);
        foreach (string old in Directory.EnumerateFiles(output, "*.tif")) File.Delete(old);
        var cache = new BlockCache(1L << 30);
        Console.WriteLine($"Timeless pattern from {input}");
        foreach (var set in sets)
        {
            var months = set.GroupBy(p => p.match.Groups[3].Value)
                .Where(m => Bands.All(b => m.Any(p => p.match.Groups[2].Value == b.Band.ToString(CultureInfo.InvariantCulture))))
                .OrderBy(m => m.Key)
                .Select(m => Bands.Select(b => TiffFile.Open(m.First(p => p.match.Groups[2].Value == b.Band.ToString(CultureInfo.InvariantCulture)).path)).ToArray())
                .ToList();
            if (months.Count == 0) { Console.WriteLine($"  {set.Key}: no month with all three bands, skipped"); continue; }
            TiffFile first = months[0][0];
            if (!first.HasGeoreference) throw new InvalidDataException($"{first.FilePath} has no position.");
            double step = first.PixelSizeX, west = first.OriginX, north = first.OriginY;
            int perBlock = (int)Math.Round(BlockDeg / step);
            bool whole = first.Width > perBlock * 2;
            int columns = whole ? (first.Width + perBlock - 1) / perBlock : 1, rows = whole ? (first.Height + perBlock - 1) / perBlock : 1;
            int made = 0;
            Parallel.For(0, columns * rows, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(8, Environment.ProcessorCount) }, k =>
            {
                int bx = k % columns, by = k / columns;
                int x0 = whole ? bx * perBlock : 0, y0 = whole ? by * perBlock : 0;
                int w = whole ? Math.Min(perBlock, first.Width - x0) : first.Width, h = whole ? Math.Min(perBlock, first.Height - y0) : first.Height;
                string name = whole ? $"{set.Key}_{bx:00}_{by:00}" : set.Key;
                if (Block(months, x0, y0, w, h, west, north, step, picture, pw, ph, perDegree, cache, Path.Combine(output, name)))
                    System.Threading.Interlocked.Increment(ref made);
            });
            foreach (var m in months) foreach (var f in m) f.Dispose();
            Console.WriteLine($"  {set.Key}: {months.Count} month(s), {made} part(s)");
        }

        Console.WriteLine($"  written to {output}");
        return 0;
    }

    /// <summary>One block: false (and nothing written) if it holds no land.</summary>
    private static bool Block(List<TiffFile[]> months, int x0, int y0, int w, int h, double west, double north, double step,
        byte[] picture, int pw, int ph, double perDegree, BlockCache cache, string stem)
    {
        TiffFile file = months[0][0];
        // A file round the whole world reads its margin across the date line from the other end.
        bool wraps = Math.Abs(file.Width * step - 360) < 1e-6;
        int rx0 = wraps ? x0 - Margin : Math.Max(0, x0 - Margin), ry0 = Math.Max(0, y0 - Margin);
        int rw = wraps ? w + 2 * Margin : Math.Min(file.Width, x0 + w + Margin) - rx0, rh = Math.Min(file.Height, y0 + h + Margin) - ry0;
        int n = rw * rh;
        var raw = new float[n];
        var logSum = new float[3][];
        var count = new int[n];
        bool anyLand = false;
        for (int c = 0; c < 3; c++) logSum[c] = new float[n];
        foreach (TiffFile[] month in months)
        {
            var valid = new bool[n];
            var ratios = new float[3][];
            for (int c = 0; c < 3; c++)
            {
                ReadColumns(month[c], rx0, ry0, rw, rh, raw, cache);
                var value = new float[n];
                var weight = new float[n];
                for (int i = 0; i < n; i++)
                {
                    bool ok = raw[i] > 0;
                    value[i] = ok ? raw[i] * (float)Scale : 0;
                    weight[i] = ok ? 1 : 0;
                }

                float[] blurValue = BoxBlur(BoxBlur(value, rw, rh), rw, rh);
                float[] blurWeight = BoxBlur(BoxBlur(weight, rw, rh), rw, rh);
                ratios[c] = new float[n];
                for (int i = 0; i < n; i++)
                {
                    // The blurs are sums, not averages: at least a fifth of the pixels round about must be land.
                    bool ok = weight[i] > 0 && blurWeight[i] > 0.2f * FullWeight && blurValue[i] > 0;
                    ratios[c][i] = ok ? value[i] / (blurValue[i] / blurWeight[i]) : float.NaN;
                }
            }

            for (int i = 0; i < n; i++)
            {
                if (float.IsNaN(ratios[0][i]) || float.IsNaN(ratios[1][i]) || float.IsNaN(ratios[2][i])) continue;
                for (int c = 0; c < 3; c++) logSum[c][i] += MathF.Log(Math.Clamp(ratios[c][i], 0.5f, 2f));
                count[i]++;
                anyLand = true;
            }
        }

        if (!anyLand) return false;
        var bytes = new byte[3][];
        for (int c = 0; c < 3; c++) bytes[c] = new byte[w * h];
        Span<float> baseColour = stackalloc float[3];
        for (int y = 0; y < h; y++)
        {
            double latitude = north - (y0 + y + 0.5) * step;
            for (int x = 0; x < w; x++)
            {
                double longitude = west + (x0 + x + 0.5) * step;
                Bilinear(picture, pw, ph, perDegree, longitude, latitude, baseColour);
                int i = (y0 + y - ry0) * rw + (x0 + x - rx0);
                for (int c = 0; c < 3; c++)
                {
                    float p = count[i] > 0 ? MathF.Exp(logSum[c][i] / count[i]) : 1f;
                    bytes[c][y * w + x] = ColourTable.LinearToSrgb(Math.Min(baseColour[c] * p, 1f));
                }
            }
        }

        double blockWest = west + x0 * step, blockNorth = north - y0 * step;
        for (int c = 0; c < 3; c++)
            TiffFile.WriteByteGeoTiff($"{stem}_{Bands[c].Name}.tif", w, h, bytes[c], blockWest, blockNorth, step);
        return true;
    }

    /// <summary>A window of a file, whose columns may run off either end and wrap round to the other.</summary>
    private static void ReadColumns(TiffFile file, int x0, int y0, int width, int height, float[] destination, BlockCache cache)
    {
        if (x0 >= 0 && x0 + width <= file.Width)
        {
            file.ReadWindow(x0, y0, width, height, destination, cache);
            return;
        }

        for (int done = 0; done < width;)
        {
            int x = ((x0 + done) % file.Width + file.Width) % file.Width;
            int run = Math.Min(width - done, file.Width - x);
            var part = new float[run * height];
            file.ReadWindow(x, y0, run, height, part, cache);
            for (int row = 0; row < height; row++) Array.Copy(part, row * run, destination, row * width + done, run);
            done += run;
        }
    }

    /// <summary>The picture's linear colour at a place, between its four nearest pixels.</summary>
    private static void Bilinear(byte[] rgb, int width, int height, double perDegree, double longitude, double latitude, Span<float> colour)
    {
        double fx = (longitude + 180) * perDegree - 0.5, fy = (90 - latitude) * perDegree - 0.5;
        int x = (int)Math.Floor(fx), y = (int)Math.Floor(fy);
        float tx = (float)(fx - x), ty = (float)(fy - y);
        int y1 = Math.Clamp(y, 0, height - 1), y2 = Math.Clamp(y + 1, 0, height - 1);
        int x1 = ((x % width) + width) % width, x2 = (x1 + 1) % width;
        for (int c = 0; c < 3; c++)
        {
            float a = ColourTable.SrgbToLinear[rgb[((long)y1 * width + x1) * 3 + c]], b = ColourTable.SrgbToLinear[rgb[((long)y1 * width + x2) * 3 + c]];
            float d = ColourTable.SrgbToLinear[rgb[((long)y2 * width + x1) * 3 + c]], e = ColourTable.SrgbToLinear[rgb[((long)y2 * width + x2) * 3 + c]];
            colour[c] = (a * (1 - tx) + b * tx) * (1 - ty) + (d * (1 - tx) + e * tx) * ty;
        }
    }

    /// <summary>A box average of radius Radius, edges counted as zero (pair it with a blurred weight).</summary>
    private static float[] BoxBlur(float[] source, int width, int height)
    {
        var across = new float[source.Length];
        for (int y = 0; y < height; y++)
        {
            float sum = 0;
            int row = y * width;
            for (int x = -Radius; x < width; x++)
            {
                if (x + Radius < width) sum += source[row + x + Radius];
                if (x - Radius - 1 >= 0) sum -= source[row + x - Radius - 1];
                if (x >= 0) across[row + x] = sum;
            }
        }

        var result = new float[source.Length];
        for (int x = 0; x < width; x++)
        {
            float sum = 0;
            for (int y = -Radius; y < height; y++)
            {
                if (y + Radius < height) sum += across[(y + Radius) * width + x];
                if (y - Radius - 1 >= 0) sum -= across[(y - Radius - 1) * width + x];
                if (y >= 0) result[y * width + x] = sum;
            }
        }

        return result;
    }
}
