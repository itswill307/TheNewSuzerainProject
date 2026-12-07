using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Tns.Tools.Terrain;

/// <summary>How much smaller towns were in another year (the era recipe's "towns").</summary>
public sealed class TownSettings
{
    /// <summary>
    /// The share of today's built-up land that was already built in the year being made, where no
    /// region below says otherwise.
    /// </summary>
    public double DefaultShare { get; set; } = 0.25;
    public double? DefaultCityShare { get; set; }
    public double? DefaultVillageShare { get; set; }

    /// <summary>Boxes with their own share, as [west, south, east, north]; the first that holds a land cover file's centre counts.</summary>
    public List<TownRegion> Regions { get; set; } = new();

    /// <summary>How far round each point the density of building is measured, in km.</summary>
    public double CoreKm { get; set; } = 1.5;

    /// <summary>How far a town's densest point is looked for, in km: each built point is ranked against it.</summary>
    public double ReachKm { get; set; } = 15;
}

public sealed class TownRegion
{
    public string Name { get; set; }
    public double[] Bounds { get; set; }
    public double Share { get; set; }

    /// <summary>The share of cities' and of villages' built land kept; Share where not given.</summary>
    public double? CityShare { get; set; }
    public double? VillageShare { get; set; }
}

/// <summary>
/// Shrinks the world's towns to an earlier year. Every built-up point is ranked by how densely
/// built the ground round it is (within CoreKm), against the densest point of its own town (the
/// most densely built place within ReachKm). An old town centre ranks near 1 and a new suburb on
/// its edge low, and a village's own centre ranks near 1 too, so villages keep their cores while
/// cities lose their outskirts. In each region, the points are kept from the top rank down until
/// the region's share of today's built-up land is reached. What is taken away becomes the
/// countryside round it: patches of land copied from nearby (FloorQuilt) for bigger pieces, and
/// for specks, the most common kind of ground next to them.
/// </summary>
public static class TownShrink
{
    private const int Bins = 400;

    /// <summary>Where a whole-world run saves each region's cut-off rank, for runs over part of the world.</summary>
    public const string CutoffsFile = "towns_cutoffs.txt";

    /// <summary>Pieces of town taken away smaller than this many pixels (about 0.9 km²) take the most common ground beside them instead of copied patches.</summary>
    private const int SmallPiece = 40;

    /// <summary>Places tried for each copied patch: fewer than for reservoirs, as there are many more pieces.</summary>
    private const int PatchTries = 60;

    /// <summary>
    /// The most town the land copied into a town's gap may hold. In the Nile delta, with a village
    /// every few km, the only land with almost none was desert, which got copied into the delta.
    /// </summary>
    private const double TownDonorBuilt = 0.25;

    public static void Run(TownSettings settings, string landCover, string coverOutput, PatchMap patches, HashSet<(int Column, int Row)> only = null)
    {
        Console.WriteLine("  towns: ranking every built-up point against its town's densest point");
        using var cover = new LandCover(landCover, 6L << 30, coverOutput);
        int perDegree = cover.PixelsPerDegree, size = perDegree * LandCover.FileSpanDeg;
        double pixelKm = 111.195 / perDegree;
        int core = Math.Max(1, (int)Math.Round(settings.CoreKm / pixelKm));
        int reach = Math.Max(core, (int)Math.Round(settings.ReachKm / pixelKm));
        // The full-resolution window reaches as far as the village peak looks (3 km) plus the blur
        // under it; the wider measures are on a coarse grid with their own margin.
        int margin = Math.Max(core, (int)Math.Round(3.0 / pixelKm)) + core + 2;

        var files = new List<(int Column, int Row)>();
        for (int row = 0; row < 180 / LandCover.FileSpanDeg; row++)
        {
            for (int column = 0; column < 360 / LandCover.FileSpanDeg; column++)
            {
                if (cover.FileNameOf(column, row) != null) files.Add((column, row));
            }
        }

        int RegionOf(int column, int row)
        {
            double lon = column * LandCover.FileSpanDeg - 180 + 1.5, lat = row * LandCover.FileSpanDeg - 90 + 1.5;
            for (int i = 0; i < settings.Regions.Count; i++)
            {
                double[] b = settings.Regions[i].Bounds;
                if (lon >= b[0] && lon < b[2] && lat >= b[1] && lat < b[3]) return i;
            }

            return settings.Regions.Count;
        }

        double CityShareOf(int region) => region < settings.Regions.Count ? settings.Regions[region].CityShare ?? settings.Regions[region].Share : settings.DefaultCityShare ?? settings.DefaultShare;
        double VillageShareOf(int region) => region < settings.Regions.Count ? settings.Regions[region].VillageShare ?? settings.Regions[region].Share : settings.DefaultVillageShare ?? settings.DefaultShare;
        int threads = Math.Max(1, Environment.ProcessorCount - 2);

        // Pass 1: how the ranks of built points spread, region by region, for villages and cities
        // apart. A run over part of the world (terrain era --region) can't see whole regions, so it
        // uses the cut-offs the last whole-world run saved.
        // Pass 1's ranks, kept for pass 2 so the costly ranking is done once: only built-up pixels
        // have one, about 42 million in the world, so this takes a few hundred MB.
        var stored = new ConcurrentDictionary<(int Column, int Row), (int[] Index, float[] Value)>();
        int regionCount = settings.Regions.Count + 1;
        var keepFrom = new float[regionCount * 2];
        string cutoffs = Path.Combine(coverOutput, CutoffsFile);
        List<(int Column, int Row)> townFiles;
        int done = 0;
        if (only != null)
        {
            if (!File.Exists(cutoffs)) throw new InvalidDataException($"--region needs {CutoffsFile}, which a whole-world run of terrain era writes: run it once without --region.");
            string[] lines = File.ReadAllLines(cutoffs).Where(l => l.Length > 0 && l[0] != '#').ToArray();
            if (lines.Length != keepFrom.Length) throw new InvalidDataException($"{CutoffsFile} was written for other town regions: run terrain era once without --region.");
            for (int i = 0; i < keepFrom.Length; i++) keepFrom[i] = float.Parse(lines[i], System.Globalization.CultureInfo.InvariantCulture);
            files = files.Where(f => only.Contains(f)).ToList();
            townFiles = files;
            Console.WriteLine($"    {files.Count} squares, with the cut-offs of the last whole-world run");
        }
        else
        {
            // [region * 2 + (village ? 0 : 1), bin]
            var histogram = new long[regionCount * 2, Bins];
            var withTowns = new ConcurrentBag<(int Column, int Row)>();
            var timer = System.Diagnostics.Stopwatch.StartNew();
            Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = threads }, file =>
            {
                float[] rank = Ranks(cover, file.Column, file.Row, size, perDegree, margin, core, reach, CityShareOf(RegionOf(file.Column, file.Row)), out _, out bool[] village);
                if (rank != null)
                {
                    withTowns.Add(file);
                    stored[file] = Pack(rank, village);
                    int region = RegionOf(file.Column, file.Row);
                    var local = new long[2, Bins];
                    for (int i = 0; i < rank.Length; i++)
                    {
                        if (rank[i] >= 0) local[village[i] ? 0 : 1, Math.Min((int)(rank[i] * Bins), Bins - 1)]++;
                    }

                    lock (histogram)
                    {
                        for (int b = 0; b < Bins; b++)
                        {
                            histogram[region * 2, b] += local[0, b];
                            histogram[region * 2 + 1, b] += local[1, b];
                        }
                    }
                }

                int n = Interlocked.Increment(ref done);
                if (n % 100 == 0) Console.Write($"\r    {n}/{files.Count} files ranked   ");
            });
            Console.WriteLine($"    ranked in {timer.Elapsed.TotalMinutes:0.0} min");

            // The rank to keep from, in each region, so that its shares of village and city land stay.
            for (int slot = 0; slot < regionCount * 2; slot++)
            {
                int region = slot / 2;
                bool isVillage = slot % 2 == 0;
                long total = 0;
                for (int b = 0; b < Bins; b++) total += histogram[slot, b];
                if (total == 0) continue;
                double share = isVillage ? VillageShareOf(region) : CityShareOf(region);
                if (!isVillage)
                {
                    // Each city has already been cut to its share (Ranks): its kept points rank 1.
                    keepFrom[slot] = 0.5f;
                    long keptCity = 0;
                    for (int b = Bins / 2; b < Bins; b++) keptCity += histogram[slot, b];
                    Console.WriteLine($"    {(region < settings.Regions.Count ? settings.Regions[region].Name : "everywhere else")}, cities: {total * pixelKm * pixelKm:#,0} square km built today, {keptCity * pixelKm * pixelKm:#,0} kept (each city keeps {share:0.00} of its own)");
                    continue;
                }

                long keep = (long)Math.Round(total * Math.Clamp(share, 0, 1)), kept = 0;
                int from = Bins;
                while (from > 0 && kept + histogram[slot, from - 1] <= keep)
                {
                    from--;
                    kept += histogram[slot, from];
                }

                keepFrom[slot] = from / (float)Bins;
                string name = region < settings.Regions.Count ? settings.Regions[region].Name : "everywhere else";
                Console.WriteLine($"    {name}, {(isVillage ? "villages" : "cities")}: {total * pixelKm * pixelKm:#,0} square km built today, {kept * pixelKm * pixelKm:#,0} kept (share {share:0.00})");
            }

            File.WriteAllLines(cutoffs, new[] { "# The rank each town region keeps from (TownShrink), villages then cities, for terrain era --region." }
                .Concat(keepFrom.Select(k => k.ToString("R", System.Globalization.CultureInfo.InvariantCulture))));
            townFiles = withTowns.ToList();
        }
        var fillTimer = System.Diagnostics.Stopwatch.StartNew();
        // Pass 2: take the rest away and fill it, file by file, into a folder of its own so no
        // file is rewritten while another thread reads round it.
        string staging = coverOutput.TrimEnd('/', '\\') + "_towns";
        if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        Directory.CreateDirectory(staging);
        long removedPixels = 0;
        int written = 0;
        done = 0;
        Parallel.ForEach(townFiles, new ParallelOptions { MaxDegreeOfParallelism = threads }, file =>
        {
            float[] rank;
            byte[] kinds;
            bool[] village;
            if (stored.TryRemove(file, out var packed))
            {
                kinds = new byte[size * size];
                cover.Read((long)file.Column * size, 180L * perDegree - (file.Row + 1L) * size, size, size, kinds);
                (rank, village) = Unpack(packed, size * size);
            }
            else
            {
                rank = Ranks(cover, file.Column, file.Row, size, perDegree, margin, core, reach, CityShareOf(RegionOf(file.Column, file.Row)), out kinds, out village);
                if (rank == null) return;
            }

            int regionSlot = RegionOf(file.Column, file.Row) * 2;
            var removed = new bool[size * size];
            int count = 0;
            for (int i = 0; i < rank.Length; i++)
            {
                if (rank[i] >= 0 && rank[i] < keepFrom[regionSlot + (village[i] ? 0 : 1)])
                {
                    removed[i] = true;
                    count++;
                }
            }

            if (count > 0)
            {
                Interlocked.Add(ref removedPixels, count);
                long x0 = (long)file.Column * size, y0 = 180L * perDegree - (file.Row + 1L) * size;
                bool[] big = SplitSmall(removed, size, kinds);
                if (big.Any(b => b))
                {
                    byte[] land = FloorQuilt.Fill(cover, x0, y0, size, size, big, new bool[size * size], patches, PatchTries, maxDonorBuilt: TownDonorBuilt, matchMix: true, ownBlocksOnly: true);
                    if (land != null)
                    {
                        for (int i = 0; i < land.Length; i++)
                        {
                            if (big[i]) kinds[i] = land[i] < Cover.Count ? land[i] : (byte)Cover.Grass;
                        }
                    }
                    else
                    {
                        for (int i = 0; i < big.Length; i++)
                        {
                            if (big[i]) kinds[i] = Cover.Grass;
                        }
                    }
                }

                var codes = new byte[kinds.Length];
                for (int i = 0; i < kinds.Length; i++) codes[i] = kinds[i] < Cover.Count ? LandCover.CodeOf[kinds[i]] : (byte)0;
                int west = file.Column * LandCover.FileSpanDeg - 180, south = file.Row * LandCover.FileSpanDeg - 90;
                TiffFile.WriteByteGeoTiff(Path.Combine(staging, cover.FileNameOf(file.Column, file.Row)), size, size, codes,
                    west, south + LandCover.FileSpanDeg, 1.0 / perDegree);
                Interlocked.Increment(ref written);
            }

            int n = Interlocked.Increment(ref done);
            if (n % 20 == 0) Console.Write($"\r    {n}/{townFiles.Count} files with towns done   ");
        });
        Console.WriteLine();
        cover.Dispose();

        foreach (string file in Directory.EnumerateFiles(staging, "*.tif"))
        {
            File.Move(file, Path.Combine(coverOutput, Path.GetFileName(file)), overwrite: true);
        }

        Directory.Delete(staging, recursive: true);
        Console.WriteLine($"    filled in {fillTimer.Elapsed.TotalMinutes:0.0} min");
        Console.WriteLine($"  towns: {removedPixels * pixelKm * pixelKm:#,0} square km of built-up land turned back to country, in {written} files");
    }

    /// <summary>
    /// For each built pixel of a land cover file, how near the middle of its town it is, from 0
    /// to 1; -1 for the rest. Null if the file has no built land. <paramref name="kinds"/> is the
    /// file's own land cover.
    ///
    /// The rank multiplies three ratios, each how densely built the ground round the point is
    /// against the densest place nearby, at three sizes: within 1.5 km against 15 km round, 5 km
    /// against 30 km, and 12 km against 60 km. With only the first, the whole of a big city's
    /// dense core tied with its centre (all of it built solid, so all at the most), and modern
    /// Shanghai kept its whole core; the larger sizes rank the middle of a big city above its
    /// outer districts. The product is then scaled by how big a town it is (the most densely built
    /// 12 km nearby), from a half for a lone village to all of it for a big city, so that where few
    /// points are kept, a city's old centre comes before a village.
    /// </summary>
    private static float[] Ranks(LandCover cover, int column, int row, int size, int perDegree, int margin, int core, int reach, double cityShare, out byte[] kinds, out bool[] village)
    {
        using var _profile = Profile.Time("towns: rank");
        kinds = new byte[size * size];
        long x0 = (long)column * size, y0 = 180L * perDegree - (row + 1L) * size;
        cover.Read(x0, y0, size, size, kinds);
        village = null;
        if (Array.IndexOf(kinds, (byte)Cover.Built) < 0) return null;

        // The small size, at full resolution.
        int w = size + 2 * margin;
        var window = new byte[w * w];
        cover.Read(x0 - margin, y0 - margin, w, w, window);
        var density = new float[w * w];
        for (int i = 0; i < density.Length; i++) density[i] = window[i] == Cover.Built ? 1f : 0f;
        BoxBlur(density, w, w, core);

        // The two larger sizes, on a grid of Cell pixels a side.
        double cellKm = Cell * 111.195 / perDegree;
        int bigMargin = (int)Math.Ceiling(72.0 / cellKm) * Cell + Cell;
        int bw = (size + 2 * bigMargin) / Cell;
        var big = new byte[bw * Cell * bw * Cell];
        cover.Read(x0 - bigMargin, y0 - bigMargin, bw * Cell, bw * Cell, big);
        var built = new float[bw * bw];
        for (int y = 0; y < bw * Cell; y++)
        {
            for (int x = 0; x < bw * Cell; x++)
            {
                if (big[y * bw * Cell + x] == Cover.Built) built[y / Cell * bw + x / Cell] += 1f / (Cell * Cell);
            }
        }

        float[] Ratio(double blurKm, double reachKm, out float[] top)
        {
            var d = (float[])built.Clone();
            BoxBlur(d, bw, bw, Math.Max(1, (int)Math.Round(blurKm / cellKm)));
            top = MaxFilter(d, bw, bw, Math.Max(1, (int)Math.Round(reachKm / cellKm)));
            var r = new float[d.Length];
            for (int i = 0; i < d.Length; i++) r[i] = d[i] / Math.Max(top[i], 1e-6f);
            return r;
        }

        float[] middle = Ratio(5, 30, out _);
        float[] wide = Ratio(12, 60, out _);

        // How much is built within 5 km (a box 10 km across): a village or small town has a few
        // km² at most, a city far more.
        var settlement = (float[])built.Clone();
        BoxBlur(settlement, bw, bw, Math.Max(1, (int)Math.Round(5.0 / cellKm)));
        float boxKm2 = (float)Math.Pow(2 * Math.Round(5.0 / cellKm) * cellKm + cellKm, 2);

        // How solid the built land is right round a cell (a box of 3 cells, about 3 km across). A
        // crowd of villages, as in the Nile delta, the North China Plain or Java, has more than
        // VillageKm2 within 5 km but is mostly fields close up, so it stays villages; a city is
        // built solid.
        var solid = (float[])built.Clone();
        BoxBlur(solid, bw, bw, 1);

        // Each city shrinks to its own share of its area: one cut-off for the whole region let the
        // biggest cities, built solid over a wide core, keep far too much (Beijing about 30 km
        // across) while smaller cities lost everything. Cities are the groups of joined cells (each
        // about 0.9 km) with more than VillageKm2 built within 5 km and SolidShare built close round; in each, the cells are ranked
        // by how near the middle they are, swayed by smooth noise for a ragged edge, and kept from
        // the top until the share of the city's built land is reached.
        int cells = bw * bw;
        var cellScore = new float[cells];
        var isCity = new bool[cells];
        for (int c = 0; c < cells; c++)
        {
            isCity[c] = settlement[c] * boxKm2 >= VillageKm2 && solid[c] >= SolidShare;
            long cxw = x0 - bigMargin + (c % bw) * Cell + Cell / 2, cyw = y0 - bigMargin + (c / bw) * Cell + Cell / 2;
            cellScore[c] = middle[c] * wide[c] * (1f + EdgeNoise * Noise(cxw / (double)NoisePixels, cyw / (double)NoisePixels));
        }

        var cutoff = new float[cells];
        var label = new int[cells];
        var queue = new Queue<int>();
        var members = new List<int>();
        int labels = 0;
        for (int start = 0; start < cells; start++)
        {
            if (!isCity[start] || label[start] != 0) continue;
            labels++;
            members.Clear();
            label[start] = labels;
            queue.Enqueue(start);
            while (queue.Count > 0)
            {
                int at = queue.Dequeue();
                members.Add(at);
                int cx = at % bw, cy = at / bw;
                foreach (int nb in new[] { cx > 0 ? at - 1 : -1, cx < bw - 1 ? at + 1 : -1, cy > 0 ? at - bw : -1, cy < bw - 1 ? at + bw : -1 })
                {
                    if (nb < 0 || !isCity[nb] || label[nb] != 0) continue;
                    label[nb] = labels;
                    queue.Enqueue(nb);
                }
            }

            double total = members.Sum(m => (double)built[m]), target = total * Math.Clamp(cityShare, 0, 1), kept = 0;
            // The cut-off falls halfway between the last cell kept and the first one not: scores are
            // blended between cell centres, so a cut-off right at the last kept score would keep
            // only the middle of that cell, and a small town that peaks in one cell nothing at all.
            float cut = float.MaxValue, last = float.MaxValue;
            bool full = true;
            foreach (int m in members.OrderByDescending(m => cellScore[m]))
            {
                if (kept >= target && target > 0)
                {
                    cut = (last + cellScore[m]) / 2f;
                    full = false;
                    break;
                }

                if (target <= 0) break;
                kept += built[m];
                last = cellScore[m];
            }

            if (full && target > 0) cut = float.MinValue;

            foreach (int m in members) cutoff[m] = cut;
        }

        // A city point's score, between the cell centres round it, against its city's cut-off.
        float CityKept(int x, int y)
        {
            double fx = (x + bigMargin) / (double)Cell - 0.5, fy = (y + bigMargin) / (double)Cell - 0.5;
            int ix = (int)Math.Floor(fx), iy = (int)Math.Floor(fy);
            float tx = (float)(fx - ix), ty = (float)(fy - iy);
            float S(int gx, int gy) => cellScore[Math.Clamp(gy, 0, bw - 1) * bw + Math.Clamp(gx, 0, bw - 1)];
            float score = (S(ix, iy) * (1 - tx) + S(ix + 1, iy) * tx) * (1 - ty) + (S(ix, iy + 1) * (1 - tx) + S(ix + 1, iy + 1) * tx) * ty;
            // Finer noise (bumps about 1.3 km across) on top, so the kept core's edge is ragged:
            // blended from 1 km cells alone, it came out as a rounded rectangle.
            score *= 1f + CoreNoise * Noise((x0 + x) / 8.0 + 51.3, (y0 + y) / 8.0 + 12.9);
            int own = (y + bigMargin) / Cell * bw + (x + bigMargin) / Cell;
            return score >= cutoff[own] ? 1f : 0f;
        }

        // A village's centre against the densest place within 3 km: its own centre, not a city
        // nearby.
        float[] villagePeak = MaxFilter(density, w, w, Math.Max(core, (int)Math.Round(3.0 / (111.195 / perDegree))));

        var rank = new float[size * size];
        village = new bool[size * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                int i = y * size + x;
                if (kinds[i] != Cover.Built)
                {
                    rank[i] = -1f;
                    continue;
                }

                int at = (y + margin) * w + x + margin;
                int cell = (y + bigMargin) / Cell * bw + (x + bigMargin) / Cell;
                if (!isCity[cell])
                {
                    village[i] = true;
                    // Smooth noise about 1 km across breaks the ties (a village built solid ranks 1
                    // all over, and with every village tied at the top no share could be kept), and
                    // gives the kept core an irregular outline.
                    float jitter = 1f + VillageNoise * Noise((x0 + x) / (double)(NoisePixels / 3), (y0 + y) / (double)(NoisePixels / 3));
                    rank[i] = Math.Clamp(density[at] / Math.Max(villagePeak[at], 1e-6f) * jitter, 0f, 1f) * 0.999f;
                    continue;
                }

                rank[i] = CityKept(x, y);
            }
        }

        return rank;
    }

    /// <summary>The most built-up land within 5 km of a point (km²) for it to count as a village or small town, not a city.</summary>
    private const float VillageKm2 = 4f;

    /// <summary>The least share of built land in the 3 km round a cell for it to be part of a city, not a crowd of villages.</summary>
    private const float SolidShare = 0.25f;

    /// <summary>How much smooth noise sways a city point's rank, and how many pixels across its bumps are (about 3 km).</summary>
    private const float EdgeNoise = 0.35f, VillageNoise = 0.3f;

    /// <summary>How much fine noise sways a city pixel's score against its city's cut-off.</summary>
    private const float CoreNoise = 0.12f;
    private const int NoisePixels = 20;

    /// <summary>Smooth value noise from -1 to 1, the same every time for a place.</summary>
    internal static float Noise(double x, double y)
    {
        long x0 = (long)Math.Floor(x), y0 = (long)Math.Floor(y);
        float tx = (float)(x - x0), ty = (float)(y - y0);
        tx = tx * tx * (3 - 2 * tx);
        ty = ty * ty * (3 - 2 * ty);
        float L(long a, long b)
        {
            ulong h = (ulong)(a * 374761393L + b * 668265263L) * 0x9E3779B97F4A7C15UL;
            h ^= h >> 31;
            h *= 0xBF58476D1CE4E5B9UL;
            h ^= h >> 29;
            return (h >> 40) / (float)(1UL << 24) * 2f - 1f;
        }

        return (L(x0, y0) * (1 - tx) + L(x0 + 1, y0) * tx) * (1 - ty) + (L(x0, y0 + 1) * (1 - tx) + L(x0 + 1, y0 + 1) * tx) * ty;
    }

    /// <summary>Pixels to a side of the grid the larger sizes are measured on (about 0.9 km).</summary>
    private const int Cell = 6;

    /// <summary>
    /// Gives the small pieces of the removed land the most common kind of ground beside them
    /// (writing it into <paramref name="kinds"/>), and returns the big pieces, left for copying.
    /// </summary>
    private static bool[] SplitSmall(bool[] removed, int size, byte[] kinds)
    {
        var big = new bool[removed.Length];
        var seen = new bool[removed.Length];
        var piece = new List<int>();
        var queue = new Queue<int>();
        Span<int> counts = stackalloc int[Cover.Count];
        for (int start = 0; start < removed.Length; start++)
        {
            if (!removed[start] || seen[start]) continue;
            piece.Clear();
            seen[start] = true;
            queue.Enqueue(start);
            while (queue.Count > 0)
            {
                int at = queue.Dequeue();
                piece.Add(at);
                int x = at % size, y = at / size;
                if (x > 0) Visit(at - 1);
                if (x < size - 1) Visit(at + 1);
                if (y > 0) Visit(at - size);
                if (y < size - 1) Visit(at + size);
            }

            if (piece.Count >= SmallPiece)
            {
                foreach (int at in piece) big[at] = true;
                continue;
            }

            foreach (int at in piece)
            {
                int x = at % size, y = at / size;
                counts.Clear();
                for (int ny = Math.Max(y - 3, 0); ny <= Math.Min(y + 3, size - 1); ny++)
                {
                    for (int nx = Math.Max(x - 3, 0); nx <= Math.Min(x + 3, size - 1); nx++)
                    {
                        byte k = kinds[ny * size + nx];
                        if (removed[ny * size + nx] || k >= Cover.Count || k is Cover.Built or Cover.Water) continue;
                        counts[k]++;
                    }
                }

                int top = Cover.Grass;
                for (int k = 0; k < Cover.Count; k++)
                {
                    if (counts[k] > counts[top]) top = k;
                }

                kinds[at] = (byte)top;
            }
        }

        return big;

        void Visit(int at)
        {
            if (!removed[at] || seen[at]) return;
            seen[at] = true;
            queue.Enqueue(at);
        }
    }

    /// <summary>Replaces each value with the mean of the (2r+1) square round it, clipped to the grid.</summary>
    private static void BoxBlur(float[] values, int w, int h, int r) => Filters.BoxBlur(values, w, h, r);

    /// <summary>A square's ranks, kept only where there is one (built-up pixels), with villages marked by the top bit of the index, so the rank itself stays exact.</summary>
    private static (int[] Index, float[] Value) Pack(float[] rank, bool[] village)
    {
        int count = 0;
        for (int i = 0; i < rank.Length; i++) if (rank[i] >= 0) count++;
        var index = new int[count];
        var value = new float[count];
        for (int i = 0, n = 0; i < rank.Length; i++)
        {
            if (rank[i] < 0) continue;
            index[n] = village[i] ? i | int.MinValue : i;
            value[n++] = rank[i];
        }

        return (index, value);
    }

    private static (float[] Rank, bool[] Village) Unpack((int[] Index, float[] Value) packed, int length)
    {
        var rank = new float[length];
        var village = new bool[length];
        Array.Fill(rank, -1f);
        for (int n = 0; n < packed.Index.Length; n++)
        {
            int at = packed.Index[n] & int.MaxValue;
            rank[at] = packed.Value[n];
            village[at] = packed.Index[n] < 0;
        }

        return (rank, village);
    }
    /// <summary>The largest value within the (2r+1) square round each point (Filters.MaxFilter).</summary>
    private static float[] MaxFilter(float[] values, int w, int h, int r) => Filters.MaxFilter(values, w, h, r);
}
