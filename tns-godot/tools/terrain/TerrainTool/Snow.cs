using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Tns.Tools.Terrain;

/// <summary>
/// Seasonal snow:
///
///   terrain snow &lt;snow folder&gt; &lt;surface recipe&gt; &lt;output folder&gt; [--months 1,7] [--region w,s,e,n;...]
///       [--forest forest_visibility.png]
///
/// Reads NASA's monthly snow cover (MOD10CM, download_snow_cover.ps1, extracted to
/// snow_YYYY_MM.tif: the share of each 0.05 degree cell under snow, 0-100, or 211 polar night,
/// 250 cloud all month, 253 not mapped, 254 water) and writes, 7200 x 3600:
///
/// - snow_MM.png (grey): the share of the ground under snow, the average of the years that saw
///   it. MOD10CM counts the snow under trees too: the taiga is 98-100% snow every January. A month
///   nobody saw (polar night, cloud) borrows from the nearest months that did; cells of water take
///   the nearest land's value, so coasts don't get a dark rim.
/// - once for all months, how much of the snow on the ground shows from above, since trees hide
///   most of the snow under them:
///   - snow_visibility.png (grey): the cell's average over its kinds of ground, from the final
///     land cover (edits and landCoverFill included). Far away the game draws snow x this.
///   - tree_visibility.png (grey, 720 x 360): the trees' own. It varies a lot: dense spruce and fir
///     hide most of the snow, Siberia's leafless larch and the thin woods at the forest's northern
///     edge little. With --forest it is measured from Blue Marble's winter pictures (terrain
///     forestsnow, then terrain forestmap); without, Visibility's one value for trees.
///   Up close the game draws each kind from snow x its visibility, so near and far agree on
///   average.
/// - visibility.txt: each kind's visibility (Visibility), which the game reads for the kinds
///   other than trees.
/// </summary>
public static class Snow
{
    public const int Width = 7200, Height = 3600;

    /// <summary>
    /// How much of the snow on the ground shows from above on each kind: the trees hide most of it.
    /// Written to visibility.txt for the game. Tree (used only without --forest), shrub, grass,
    /// crop, built, bare, snow, water, wetland, mangrove, moss.
    /// </summary>
    public static readonly float[] Visibility = { 0.35f, 0.8f, 1f, 1f, 0.7f, 1f, 1f, 0f, 0.9f, 0.3f, 1f };

    public static int Run(string snowFolder, SurfaceRecipe recipe, string output, int[] months, List<(double W, double S, double E, double N)> regions, int threads, string forestMap = null)
    {
        Directory.CreateDirectory(output);
        // All the years of each month: [month 1-12] -> list of grids.
        var years = new Dictionary<int, List<byte[]>>();
        var cache = new BlockCache(256L << 20);
        foreach (string path in Directory.EnumerateFiles(snowFolder, "snow_*.tif").OrderBy(p => p))
        {
            string[] parts = Path.GetFileNameWithoutExtension(path).Split('_');
            int month = int.Parse(parts[2], CultureInfo.InvariantCulture);
            using TiffFile file = TiffFile.Open(path);
            if (file.Width != Width || file.Height != Height) throw new InvalidDataException($"{path} is not {Width} x {Height}.");
            var values = new float[(long)Width * Height];
            file.ReadWindow(0, 0, Width, Height, values, cache);
            var grid = new byte[values.Length];
            for (long i = 0; i < values.Length; i++) grid[i] = (byte)values[i];
            if (!years.TryGetValue(month, out var list)) years[month] = list = new List<byte[]>();
            list.Add(grid);
        }

        if (years.Count != 12) throw new InvalidDataException($"Found {years.Count} months of snow_YYYY_MM.tif in {snowFolder}; all 12 are needed to fill the gaps.");
        Console.WriteLine($"  snow cover: {years.Values.Sum(l => l.Count)} months from {snowFolder}");

        // Each month's average over the years that saw it, or NaN.
        long n = (long)Width * Height;
        var seen = new float[13][];
        var water = new bool[n];
        for (int m = 1; m <= 12; m++) seen[m] = InitNaN(n);
        Parallel.For(0, Height, new ParallelOptions { MaxDegreeOfParallelism = threads }, y =>
        {
            for (int x = 0; x < Width; x++)
            {
                long i = (long)y * Width + x;
                bool anyLand = false;
                for (int m = 1; m <= 12; m++)
                {
                    int count = 0, sum = 0;
                    foreach (byte[] grid in years[m])
                    {
                        byte v = grid[i];
                        if (v <= 100) { sum += v; count++; }
                        if (v != 254) anyLand = true;
                    }

                    if (count > 0) seen[m][i] = sum / (100f * count);
                }

                water[i] = !anyLand;
            }
        });

        // The trees' visibility of snow in each cell: measured (terrain forestmap), or the one value.
        byte[] forest = null;
        if (forestMap != null)
        {
            byte[] rgb = PngImage.ReadRgb(forestMap, out int fw, out int fh);
            if (fw != Width || fh != Height) throw new InvalidDataException($"{forestMap} is {fw} x {fh}, not {Width} x {Height}.");
            forest = new byte[n];
            for (long i = 0; i < n; i++) forest[i] = rgb[i * 3];
            Console.WriteLine($"  trees' visibility of snow from {forestMap}");
        }
        else
        {
            Console.WriteLine($"  warning: no --forest map; trees use the one value {Visibility[Cover.Tree]}, which is too dark in Siberia and too light in dense spruce.");
        }

        // How much of the snow shows from above: each cell's average, and the trees' own.
        byte treeDefault = (byte)Math.Round(Visibility[Cover.Tree] * 255);
        var visibility = CellVisibility(recipe, regions, threads, forest);
        var cells = new byte[n];
        // Cells without land (sea, or outside the regions) keep 1: their snow is the nearest land's.
        Parallel.For(0, n, new ParallelOptions { MaxDegreeOfParallelism = threads }, i =>
            cells[i] = visibility[i] >= 0 ? (byte)Math.Round(visibility[i] * 255) : (byte)255);
        Canvas.SaveGreyPng(Path.Combine(output, "snow_visibility.png"), cells, Width, Height);
        // The trees' map is smooth (over 100 km), so a tenth of the size holds it.
        const int treeStep = 10, treeWidth = Width / treeStep, treeHeight = Height / treeStep;
        var trees = new byte[treeWidth * treeHeight];
        Parallel.For(0, treeHeight, new ParallelOptions { MaxDegreeOfParallelism = threads }, y =>
        {
            for (int x = 0; x < treeWidth; x++)
            {
                int sum = 0;
                for (int dy = 0; dy < treeStep; dy++)
                    for (int dx = 0; dx < treeStep; dx++)
                        sum += forest != null ? forest[(long)(y * treeStep + dy) * Width + x * treeStep + dx] : treeDefault;
                trees[y * treeWidth + x] = (byte)Math.Round(sum / (double)(treeStep * treeStep));
            }
        });
        Canvas.SaveGreyPng(Path.Combine(output, "tree_visibility.png"), trees, treeWidth, treeHeight);
        File.WriteAllText(Path.Combine(output, "visibility.txt"),
            "# How much of the snow on the ground shows from above, per kind (terrain snow).\n" +
            "# Trees take tree_visibility.png instead of their value here.\n" +
            string.Join("\n", Cover.Names.Take(Visibility.Length).Select((name, k) => $"{name} {Visibility[k].ToString("0.###", CultureInfo.InvariantCulture)}")) + "\n");
        Console.WriteLine("    snow_visibility.png, tree_visibility.png, visibility.txt");

        foreach (int month in months)
        {
            // Unseen months borrow from the nearest months that were seen, before and after.
            var share = new float[n];
            var known = new bool[n];
            int borrowed = 0;
            Parallel.For(0, Height, new ParallelOptions { MaxDegreeOfParallelism = threads }, () => 0, (y, _, local) =>
            {
                for (int x = 0; x < Width; x++)
                {
                    long i = (long)y * Width + x;
                    if (water[i]) continue;
                    float v = seen[month][i];
                    if (float.IsNaN(v))
                    {
                        for (int d = 1; d <= 6 && float.IsNaN(v); d++)
                        {
                            float before = seen[(month - d + 11) % 12 + 1][i], after = seen[(month + d - 1) % 12 + 1][i];
                            v = float.IsNaN(before) ? after : float.IsNaN(after) ? before : (before + after) / 2;
                        }

                        local++;
                    }

                    if (float.IsNaN(v)) continue;
                    share[i] = v;
                    known[i] = true;
                }

                return local;
            }, local => System.Threading.Interlocked.Add(ref borrowed, local));

            // Water, and land never seen, from the nearest land.
            Timeless.PushPull(share, known, Width, Height);

            var grey = new byte[n];
            Parallel.For(0, n, new ParallelOptions { MaxDegreeOfParallelism = threads }, i =>
                grey[i] = (byte)Math.Round(Math.Clamp(share[i], 0f, 1f) * 255));
            string path = Path.Combine(output, $"snow_{month:00}.png");
            Canvas.SaveGreyPng(path, grey, Width, Height);
            Console.WriteLine($"    {Path.GetFileName(path)}: {borrowed:N0} land cells borrowed from nearby months");
        }

        Console.WriteLine($"Snow written to {output}");
        return 0;
    }

    private static float[] InitNaN(long n)
    {
        var a = new float[n];
        Array.Fill(a, float.NaN);
        return a;
    }

    /// <summary>
    /// Each cell's average visibility of snow over its land, from the final land cover (edits and
    /// landCoverFill included), inside the regions; -1 elsewhere and where a cell has no land.
    /// </summary>
    private static float[] CellVisibility(SurfaceRecipe recipe, List<(double W, double S, double E, double N)> regions, int threads, byte[] forest)
    {
        var result = new float[(long)Width * Height];
        Array.Fill(result, -1f);
        if (regions.Count == 0) return result;
        string edits = string.IsNullOrWhiteSpace(recipe.LandCoverEdits) ? null : recipe.Resolve(recipe.LandCoverEdits);
        using var cover = new LandCover(recipe.Resolve(recipe.LandCover), 1L << 30, edits);
        using var fill = CoverReading.OpenFill(recipe, cover);
        const int perDegree = Width / 360;
        double pixelsPerCell = cover.PixelsPerDegree / (double)perDegree;
        long Edge(int cell) => (long)Math.Round(cell * pixelsPerCell);
        foreach (var region in regions)
        {
            int x0 = (int)Math.Floor((region.W + 180) * perDegree), x1 = (int)Math.Ceiling((region.E + 180) * perDegree);
            int y0 = (int)Math.Floor((90 - region.N) * perDegree), y1 = (int)Math.Ceiling((90 - region.S) * perDegree);
            Parallel.For(y0, y1, new ParallelOptions { MaxDegreeOfParallelism = threads }, y =>
            {
                long top = Edge(y), left = Edge(x0);
                int rows = (int)(Edge(y + 1) - top), columns = (int)(Edge(x1) - left);
                var classes = new byte[rows * columns];
                CoverReading.ReadFilled(cover, fill, left, top, columns, rows, classes);
                for (int x = x0; x < x1; x++)
                {
                    int a = (int)(Edge(x) - left), b = (int)(Edge(x + 1) - left);
                    double sum = 0;
                    int land = 0;
                    for (int r = 0; r < rows; r++)
                        for (int c = a; c < b; c++)
                        {
                            byte k = classes[r * columns + c];
                            if (k >= Cover.Count || k == Cover.Water) continue;
                            sum += k == Cover.Tree && forest != null ? forest[(long)y * Width + x] / 255.0 : Visibility[k];
                            land++;
                        }

                    if (land > 0) result[(long)y * Width + x] = (float)(sum / land);
                }
            });
            Console.WriteLine($"  snow visibility from the land cover in {region.W},{region.S},{region.E},{region.N}");
        }

        return result;
    }
}
