using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Tns.Tools.Terrain;

/// <summary>Farmland of another year, from HYDE (the era recipe's "farmland").</summary>
public sealed class FarmlandSettings
{
    /// <summary>The folder holding HYDE's years, each unzipped into a folder named after it (1940, 1950, 2020).</summary>
    public string Hyde { get; set; }

    /// <summary>Optional folder for binary copies of the HYDE grids, organized by year.</summary>
    public string HydeCache { get; set; }

    /// <summary>The HYDE years either side of the year being made, and the one standing for WorldCover's 2021.</summary>
    public int Before { get; set; } = 1940;
    public int After { get; set; } = 1950;
    public int Now { get; set; } = 2020;

    /// <summary>How far round each field the share of wild land is measured, in km.</summary>
    public double FrontierKm { get; set; } = 3;

    /// <summary>How far from a town of the year a field counts as far out, in km.</summary>
    public double TownKm { get; set; } = 30;

    /// <summary>Boxes where HYDE is overruled: the share of today's fields (and pasture) that were farmed in the year.</summary>
    public List<FarmlandCorrection> Corrections { get; set; } = new();
}

/// <summary>A box where the share of today's farmland that already existed is set by hand (FarmlandSettings.Corrections).</summary>
public sealed class FarmlandCorrection
{
    public string Name { get; set; }

    /// <summary>[west, south, east, north].</summary>
    public double[] Bounds { get; set; }

    /// <summary>The share of today's fields, and of today's grazing land, that were already there; null leaves HYDE's.</summary>
    public double? KeepFields { get; set; }
    public double? KeepPasture { get; set; }

    /// <summary>Everything farmed or planted in the box (fields, orchards, gardens, pivots) goes back to bare desert.</summary>
    public bool ToDesert { get; set; }

    /// <summary>
    /// The outline of the land the correction covers, as [longitude, latitude] points, inside
    /// Bounds; null for the whole box. Lets a correction follow an old edge of farmland, such as the
    /// edge of the old Nile delta, rather than a straight line. The shares above fade in from its
    /// edge (Weight), and ToDesert takes it pixel by pixel.
    /// </summary>
    public double[][] Outline { get; set; }

    /// <summary>
    /// "wetland": inside the outline, the fields taken away become marsh, with patches of bare
    /// salt flat (where smooth noise is high), instead of copies of the land nearby. For land
    /// reclaimed from marsh since the year: in the northern Nile delta the nearest land without
    /// fields was desert and beach sand, and the reclaimed marsh came back as bare ground.
    /// </summary>
    public string FillKind { get; set; }

    /// <summary>The kind for a pixel (world x and y in land cover pixels) under FillKind.</summary>
    public byte FillAt(long x, long y)
    {
        // Smooth noise at about 2 km and 0.7 km: patches of salt flat and a few open pools.
        float n = 0.65f * TownShrink.Noise(x / 14.0, y / 14.0) + 0.35f * TownShrink.Noise(x / 5.0 + 7.1, y / 5.0 + 3.3);
        return (byte)(n > 0.3f ? Cover.Bare : n < -0.45f ? Cover.Water : Cover.Wetland);
    }

    /// <summary>
    /// How fully the correction applies at a place, from 0 outside its outline (or box) to 1 more
    /// than FadeKm inside it, rising smoothly in between, with the width swayed by smooth noise.
    /// A correction that switched on all at once at its edge left a ruler-straight line where it
    /// met HYDE's shares: the Virgin Lands showed as a band across Kazakhstan with straight edges
    /// at 49.5° N and 54.5° N, and the Columbia Basin as a rectangle.
    /// </summary>
    public double Weight(double lon, double lat)
    {
        if (!Inside(lon, lat, out double nearestKm)) return 0.0;
        double fade = FadeKm ?? DefaultFadeKm;

        // A correction with its own fade also wanders on a scale of a few hundred km, so a long
        // edge through land that was all cleared later doesn't show as a line: its edge drifts
        // between the outline and a whole fade inside it.
        double sway = FadeKm is null ? 0.3 * fade * Noise(lon, lat) : fade * (0.25 * Noise(lon, lat) + 0.5 * BroadNoise(lon, lat) - 0.25);
        double t = Math.Clamp((nearestKm + sway) / fade, 0.0, 1.0);
        return t * t * (3 - 2 * t);
    }

    /// <summary>How far in from its edge a correction reaches its full share, in km, unless it sets its own (FadeKm).</summary>
    public const double DefaultFadeKm = 25.0;

    /// <summary>
    /// How far in from its edge this correction reaches its full share, in km; null for
    /// DefaultFadeKm. Set for an outline whose edge runs through land that was all cleared since,
    /// such as the southern Amazon, where the edge of the restored forest has to fade over tens of
    /// kilometres and wander, rather than follow the outline.
    /// </summary>
    public double? FadeKm { get; set; }

    /// <summary>
    /// Whether a place in the box goes to desert: inside the outline (or the box), by more than a
    /// border that wanders between 0 and about 4 km with smooth noise, so the new desert's edge
    /// isn't a ruler-straight line.
    /// </summary>
    public bool TakesDesert(double lon, double lat) => Inside(lon, lat, out double nearestKm) && nearestKm > 2.0 + 2.0 * Noise(lon, lat);

    /// <summary>Whether a place is inside the outline (or the box), and how far it is from its nearest edge in km.</summary>
    private bool Inside(double lon, double lat, out double nearestKm)
    {
        double[][] ring = Outline ?? new[]
        {
            new[] { Bounds[0], Bounds[1] }, new[] { Bounds[2], Bounds[1] },
            new[] { Bounds[2], Bounds[3] }, new[] { Bounds[0], Bounds[3] },
        };

        bool inside = false;
        nearestKm = double.MaxValue;
        double cos = Math.Cos(lat * Math.PI / 180);
        for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
        {
            double xi = ring[i][0], yi = ring[i][1], xj = ring[j][0], yj = ring[j][1];
            if ((yi > lat) != (yj > lat) && lon < (xj - xi) * (lat - yi) / (yj - yi) + xi) inside = !inside;

            // Distance to this edge, in km.
            double ax = (xi - lon) * cos * 111.195, ay = (yi - lat) * 111.195, bx = (xj - lon) * cos * 111.195, by = (yj - lat) * 111.195;
            double dx = bx - ax, dy = by - ay, len = dx * dx + dy * dy;
            double t = len > 0 ? Math.Clamp(-(ax * dx + ay * dy) / len, 0, 1) : 0;
            double px = ax + t * dx, py = ay + t * dy;
            nearestKm = Math.Min(nearestKm, Math.Sqrt(px * px + py * py));
        }

        return inside;
    }

    /// <summary>Smooth noise from -1 to 1, the same every time for a place.</summary>
    private static double Noise(double lon, double lat) =>
        Math.Sin(lon * 41.3 + Math.Cos(lat * 27.1)) * 0.5 + Math.Sin(lat * 53.7 + lon * 19.9) * 0.5;

    /// <summary>Smooth noise from -1 to 1 that changes over about 200 km, the same every time for a place.</summary>
    private static double BroadNoise(double lon, double lat) =>
        Math.Sin(lon * 3.7 + 1.3 * Math.Cos(lat * 2.9)) * 0.5 + Math.Sin(lat * 4.3 - lon * 2.1 + 0.7) * 0.5;
}

/// <summary>
/// Turns farmland made after an earlier year back into the wild land round it, guided by HYDE
/// (History Database of the Global Environment, Klein Goldewijk and others, Utrecht University),
/// which maps cropland and grazing land on a 5 arc-minute grid (about 9 km) year by year.
///
/// For each HYDE cell, the share of today's fields that were already fields then is HYDE's
/// cropland then over its cropland now, and that share of WorldCover's cropland is kept. Pasture
/// is HYDE's pasture and converted rangeland (grazing land made from forest or scrub): what HYDE
/// has more of now than then comes off WorldCover's grassland, which is where cleared forest
/// grazed by cattle (most of the cleared Amazon) shows. Which fields and pastures go is guessed:
/// the newest are taken to be those most surrounded by wild land (the edge of a clearing) and
/// farthest from a town of the year. The cut-off rank is set in each cell and blended between cell
/// centres, so no 9 km squares show. What is taken away is filled with patches copied from nearby
/// land that has little farmland on it (FloorQuilt), and for pasture little grassland either.
/// </summary>
public static class FarmlandShrink
{
    private const int CellsPerDegree = 12;
    private const int SmallPiece = 40;
    private const int PatchTries = 60;

    /// <summary>The least share of wild land (fields) or woods (pasture) within FrontierKm for a field or pasture to count as new.</summary>
    private const float MinWildAround = 0.3f, MinWoodsAround = 0.3f;

    /// <summary>How far from water (km) a field counts as fully dry land, more likely cleared late.</summary>
    private const double WaterKm = 3.0;

    /// <summary>The share of a HYDE cell farmed in 1946 from which its fields start to count as old, and at which all of them do.</summary>
    private const double FullFrom = 0.4, FullAt = 0.6;

    /// <summary>The share of the farmland round a settlement that must be turned back for the settlement to go too.</summary>
    private const float SettlementWild = 0.6f;

    /// <summary>A HYDE grid: 4320 by 2160 values, row 0 at the north, NaN where there is no data.</summary>
    /// <summary>
    /// A HYDE grid, from an up-to-date binary copy when available (about 37
    /// MB of floats, read in a moment), or else from the text, writing the copy for next time.
    /// Parsing the text takes several seconds a grid, and a run reads nine.
    /// </summary>
    private static float[] ReadGridCached(string path, string binary)
    {
        var source = new FileInfo(path);
        long stamp = source.LastWriteTimeUtc.Ticks;
        if (File.Exists(binary))
        {
            byte[] bytes = File.ReadAllBytes(binary);
            int count = 360 * CellsPerDegree * 180 * CellsPerDegree;
            if (bytes.Length == 16 + count * 4 && BitConverter.ToInt64(bytes, 0) == source.Length && BitConverter.ToInt64(bytes, 8) == stamp)
            {
                var cached = new float[count];
                Buffer.BlockCopy(bytes, 16, cached, 0, count * 4);
                return cached;
            }
        }

        float[] values = ReadGrid(path);
        var output = new byte[16 + values.Length * 4];
        BitConverter.GetBytes(source.Length).CopyTo(output, 0);
        BitConverter.GetBytes(stamp).CopyTo(output, 8);
        Buffer.BlockCopy(values, 0, output, 16, values.Length * 4);
        Directory.CreateDirectory(Path.GetDirectoryName(binary)!);
        File.WriteAllBytes(binary, output);
        return values;
    }

    private static float[] ReadGrid(string path)
    {
        var values = new float[360 * CellsPerDegree * 180 * CellsPerDegree];
        using var reader = new StreamReader(path);
        int cols = 0, rows = 0;
        float noData = -9999;
        for (int i = 0; i < 6; i++)
        {
            string[] header = reader.ReadLine()!.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            switch (header[0].ToLowerInvariant())
            {
                case "ncols": cols = int.Parse(header[1]); break;
                case "nrows": rows = int.Parse(header[1]); break;
                case "nodata_value": noData = float.Parse(header[1], CultureInfo.InvariantCulture); break;
            }
        }

        if (cols != 360 * CellsPerDegree || rows != 180 * CellsPerDegree) throw new InvalidDataException($"{path} is {cols} x {rows}; HYDE's 5 arc-minute grids are 4320 x 2160.");
        int at = 0;
        var token = new System.Text.StringBuilder();
        int c;
        while ((c = reader.Read()) >= 0 && at < values.Length)
        {
            if (c is ' ' or '\n' or '\r' or '\t')
            {
                if (token.Length == 0) continue;
                float v = float.Parse(token.ToString(), CultureInfo.InvariantCulture);
                values[at++] = v == noData ? float.NaN : v;
                token.Clear();
            }
            else
            {
                token.Append((char)c);
            }
        }

        if (token.Length > 0 && at < values.Length) values[at++] = float.Parse(token.ToString(), CultureInfo.InvariantCulture);
        return values;
    }

    private static float[] Year(string hyde, string cache, string name, int year) =>
        ReadGridCached(Path.Combine(hyde, year.ToString(), $"{name}{year}AD.asc"),
            Path.Combine(cache, year.ToString(), $"{name}{year}AD.f32"));

    public static void Run(FarmlandSettings settings, int year, string landCover, string coverOutput, PatchMap patches, Func<string, string> resolve,
        HashSet<(int Column, int Row)> only = null)
    {
        string hyde = resolve(settings.Hyde);
        string cache = string.IsNullOrWhiteSpace(settings.HydeCache) ? hyde : resolve(settings.HydeCache);
        Console.WriteLine($"  farmland: reading HYDE {settings.Before}, {settings.After} and {settings.Now}");
        var timer = System.Diagnostics.Stopwatch.StartNew();
        float t = (float)Math.Clamp((year - settings.Before) / (double)(settings.After - settings.Before), 0, 1);
        // The nine grids are read at once.
        string[] names = { "cropland", "pasture", "conv_rangeland" };
        int[] years = { settings.Before, settings.After, settings.Now };
        var grids = new float[names.Length * years.Length][];
        Parallel.For(0, grids.Length, g => grids[g] = Year(hyde, cache, names[g / years.Length], years[g % years.Length]));
        float[] Grid(string name, int which) => grids[Array.IndexOf(names, name) * years.Length + which];
        float[] Blend(string name)
        {
            float[] a = Grid(name, 0), b = Grid(name, 1);
            for (int i = 0; i < a.Length; i++) a[i] = a[i] + (b[i] - a[i]) * t;
            return a;
        }

        float[] cropThen = Blend("cropland"), cropNow = Grid("cropland", 2);
        float[] pastureThen = Blend("pasture"), pastureNow = Grid("pasture", 2);
        float[] convertedThen = Blend("conv_rangeland"), convertedNow = Grid("conv_rangeland", 2);
        Console.WriteLine($"    read in {timer.Elapsed.TotalMinutes:0.0} min");

        // Per cell: the share of today's cropland kept, and the km² of grazing land made since.
        int cells = cropNow.Length;
        var keepCrop = new float[cells];
        var newGrazingKm2 = new float[cells];
        var keepGrazing = new float[cells];
        for (int i = 0; i < cells; i++)
        {
            float now = cropNow[i], then = cropThen[i];
            keepCrop[i] = float.IsNaN(now) || now <= 0.01f || float.IsNaN(then) ? 1f : Math.Clamp(then / now, 0f, 1f);
            if (!float.IsNaN(then))
            {
                // Land already mostly farmed in 1946 was full: what HYDE adds there since is mostly
                // its national growth spread over every cell, not new fields. North Bihar was 72%
                // farmed and Shandong 64%, and their village groves counted as wild land round the
                // fields, so old fields turned into forest.
                double lat = 90 - (i / (360 * CellsPerDegree) + 0.5) / CellsPerDegree;
                double cellKm2 = Math.Pow(111.195 / CellsPerDegree, 2) * Math.Cos(lat * Math.PI / 180);
                float full = (float)Math.Clamp((then / cellKm2 - FullFrom) / (FullAt - FullFrom), 0, 1);
                keepCrop[i] += (1f - keepCrop[i]) * full;
            }

            float grazeNow = Nz(pastureNow[i]) + Nz(convertedNow[i]), grazeThen = Nz(pastureThen[i]) + Nz(convertedThen[i]);
            newGrazingKm2[i] = Math.Max(grazeNow - grazeThen, 0f);
            keepGrazing[i] = grazeNow <= 0.01f ? 1f : Math.Clamp(grazeThen / grazeNow, 0f, 1f);
        }

        static float Nz(float v) => float.IsNaN(v) ? 0f : v;

        // Hand corrections where HYDE is known to be wrong: its maps spread national totals over
        // a coarse grid, so a country's old farmland can be smeared over land that was only
        // farmed later (and the other way round).
        foreach (FarmlandCorrection fix in settings.Corrections)
        {
            int cx0 = (int)Math.Floor((fix.Bounds[0] + 180) * CellsPerDegree), cx1 = (int)Math.Ceiling((fix.Bounds[2] + 180) * CellsPerDegree);
            int cy0 = (int)Math.Floor((90 - fix.Bounds[3]) * CellsPerDegree), cy1 = (int)Math.Ceiling((90 - fix.Bounds[1]) * CellsPerDegree);
            for (int cy = Math.Max(cy0, 0); cy < Math.Min(cy1, 180 * CellsPerDegree); cy++)
            {
                for (int cx = cx0; cx < cx1; cx++)
                {
                    // Measured at the cell's middle, and blended with HYDE's own share near the edge.
                    float w = (float)fix.Weight((cx + 0.5) / CellsPerDegree - 180, 90 - (cy + 0.5) / CellsPerDegree);
                    if (w <= 0f) continue;
                    int ci = cy * 360 * CellsPerDegree + ((cx % (360 * CellsPerDegree)) + 360 * CellsPerDegree) % (360 * CellsPerDegree);
                    if (fix.KeepFields is { } fields) keepCrop[ci] += ((float)fields - keepCrop[ci]) * w;
                    if (fix.KeepPasture is { } grazing)
                    {
                        // A share of the grassland actually there, not of HYDE's count of pasture: in the
                        // Amazon WorldCover sees more cleared grass (abandoned clearings, regrowth) than
                        // HYDE counts as pasture, and the rest of the clearings stayed. The cell's whole
                        // area times the share taken is at least all its grass when nothing is kept, so with
                        // keepPasture 0 all grassland in the outline goes, natural grassland too: the
                        // outline has to keep clear of it.
                        double cellLat = 90 - (cy + 0.5) / CellsPerDegree;
                        float cellKm2 = (float)(Math.Pow(111.195 / CellsPerDegree, 2) * Math.Cos(cellLat * Math.PI / 180));
                        keepGrazing[ci] += ((float)grazing - keepGrazing[ci]) * w;
                        newGrazingKm2[ci] += (cellKm2 * (1f - (float)grazing) - newGrazingKm2[ci]) * w;
                    }
                }
            }

            Console.WriteLine($"    correction: {fix.Name}" + (fix.KeepFields is { } f ? $", {f:0%} of today's fields kept" : "") + (fix.KeepPasture is { } p ? $", {p:0%} of today's pasture kept" : ""));
        }

        using var cover = new LandCover(landCover, 6L << 30, coverOutput);
        int perDegree = cover.PixelsPerDegree, size = perDegree * LandCover.FileSpanDeg;
        double pixelKm = 111.195 / perDegree;
        int frontier = Math.Max(1, (int)Math.Round(settings.FrontierKm / pixelKm));
        int townReach = (int)Math.Round(settings.TownKm / pixelKm);
        double cellPixels = perDegree / (double)CellsPerDegree;
        int margin = Math.Max(townReach, (int)Math.Ceiling(cellPixels * 2)) + frontier + 2;

        var files = new List<(int Column, int Row)>();
        for (int row = 0; row < 180 / LandCover.FileSpanDeg; row++)
        {
            for (int column = 0; column < 360 / LandCover.FileSpanDeg; column++)
            {
                if (cover.FileNameOf(column, row) != null && (only == null || only.Contains((column, row)))) files.Add((column, row));
            }
        }

        string staging = coverOutput.TrimEnd('/', '\\') + "_farmland";
        if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        Directory.CreateDirectory(staging);
        long cropRemoved = 0, grassRemoved = 0;
        int written = 0, done = 0;
        int threads = Math.Max(1, Environment.ProcessorCount - 2);
        Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = threads }, file =>
        {
            long x0 = (long)file.Column * size, y0 = 180L * perDegree - (file.Row + 1L) * size;
            var kinds = new byte[size * size];
            cover.Read(x0, y0, size, size, kinds);
            bool anyCrop = false, anyGrass = false;
            foreach (byte k in kinds)
            {
                anyCrop |= k == Cover.Crop;
                anyGrass |= k == Cover.Grass;
            }

            // Only squares where HYDE has fields to take back or grazing land to undo.
            double west = file.Column * LandCover.FileSpanDeg - 180.0, north = (file.Row + 1) * LandCover.FileSpanDeg - 90.0;
            int cx0 = (int)Math.Round((west + 180.0) * CellsPerDegree), cy0 = (int)Math.Round((90.0 - north) * CellsPerDegree);
            int cellsAcross = LandCover.FileSpanDeg * CellsPerDegree;
            bool cropChanges = false, grazingChanges = false;
            for (int cy = cy0; cy < cy0 + cellsAcross; cy++)
            {
                for (int cx = cx0; cx < cx0 + cellsAcross; cx++)
                {
                    int ci = cy * 360 * CellsPerDegree + cx;
                    cropChanges |= keepCrop[ci] < 0.999f;
                    grazingChanges |= newGrazingKm2[ci] > 0.5f;
                }
            }

            int n2 = Interlocked.Increment(ref done);
            if (n2 % 100 == 0) Console.Write($"\r    {n2}/{files.Count} squares looked at   ");
            bool anyDesert = settings.Corrections.Any(f => f.ToDesert && f.Bounds[0] < west + 3 && f.Bounds[2] > west && f.Bounds[1] < north && f.Bounds[3] > north - 3);
            if (!(anyCrop && cropChanges) && !(anyGrass && grazingChanges) && !anyDesert) return;

            bool[] removed = Removals(cover, kinds, x0, y0, size, perDegree, margin, frontier, townReach, cellPixels,
                cropChanges ? keepCrop : null, grazingChanges ? newGrazingKm2 : null, keepGrazing, pixelKm, out int crops, out int grasses);
            // Desert corrections: every irrigated field, orchard and garden in the box goes back to
            // bare desert, not just the cropland: the western Nile delta's new lands are mostly
            // orchards, and fallow centre pivots count as grassland.
            int desert = 0;
            foreach (FarmlandCorrection fix in settings.Corrections)
            {
                if (!fix.ToDesert) continue;
                for (int y = 0; y < size; y++)
                {
                    double lat = north - (y + 0.5) / perDegree;
                    if (lat < fix.Bounds[1] || lat > fix.Bounds[3]) continue;
                    for (int x = 0; x < size; x++)
                    {
                        double lon = west + (x + 0.5) / perDegree;
                        if (lon < fix.Bounds[0] || lon > fix.Bounds[2]) continue;
                        if (!fix.TakesDesert(lon, lat)) continue;
                        int i = y * size + x;
                        if (kinds[i] is Cover.Crop or Cover.Tree or Cover.Grass or Cover.Shrub or Cover.Wetland or Cover.Moss)
                        {
                            kinds[i] = Cover.Bare;
                            removed[i] = false;
                            desert++;
                        }
                    }
                }
            }

            crops += desert;
            if (crops + grasses == 0) return;
            Interlocked.Add(ref cropRemoved, crops);
            Interlocked.Add(ref grassRemoved, grasses);

            if (Environment.GetEnvironmentVariable("TNS_SHOW_REMOVED") == "1")
            {
                for (int i = 0; i < removed.Length; i++) if (removed[i]) kinds[i] = Cover.Snow;
                Array.Clear(removed);
            }

            var removedAll = (bool[])removed.Clone();
            bool[] big = SplitSmall(removed, size, kinds);
            if (big.Any(b => b))
            {
                // Pasture turned back takes land with little grassland too, or it would copy
                // other pasture.
                double maxGrass = grasses > crops ? 0.25 : 1.0;
                byte[] land = FloorQuilt.Fill(cover, x0, y0, size, size, big, new bool[size * size], patches, PatchTries, maxDonorCrop: 0.05, maxDonorGrass: maxGrass, ownBlocksOnly: true);
                for (int i = 0; i < big.Length; i++)
                {
                    if (big[i]) kinds[i] = land != null && land[i] < Cover.Count ? land[i] : (byte)Cover.Shrub;
                }
            }

            // Corrections with a fillKind: what was taken away inside them becomes that kind of
            // ground, not copies of the land nearby (FarmlandCorrection.FillKind).
            foreach (FarmlandCorrection fix in settings.Corrections)
            {
                if (fix.FillKind == null) continue;
                if (fix.Bounds[0] >= west + 3 || fix.Bounds[2] <= west || fix.Bounds[1] >= north || fix.Bounds[3] <= north - 3) continue;
                for (int y = 0; y < size; y++)
                {
                    double lat = north - (y + 0.5) / perDegree;
                    for (int x = 0; x < size; x++)
                    {
                        int i = y * size + x;
                        if (!removedAll[i] || kinds[i] == Cover.Water) continue;
                        double lon = west + (x + 0.5) / perDegree;
                        if (!fix.TakesDesert(lon, lat)) continue;
                        kinds[i] = fix.FillAt(x0 + x, y0 + y);
                    }
                }
            }

            var codes = new byte[kinds.Length];
            for (int i = 0; i < kinds.Length; i++) codes[i] = kinds[i] < Cover.Count ? LandCover.CodeOf[kinds[i]] : (byte)0;
            TiffFile.WriteByteGeoTiff(Path.Combine(staging, cover.FileNameOf(file.Column, file.Row)), size, size, codes,
                west, north, 1.0 / perDegree);
            Interlocked.Increment(ref written);
        });
        Console.WriteLine();
        cover.Dispose();

        foreach (string path in Directory.EnumerateFiles(staging, "*.tif"))
        {
            File.Move(path, Path.Combine(coverOutput, Path.GetFileName(path)), overwrite: true);
        }

        Directory.Delete(staging, recursive: true);
        double km2 = pixelKm * pixelKm;
        Console.WriteLine($"  farmland: {cropRemoved * km2:#,0} square km of fields and {grassRemoved * km2:#,0} of pasture turned back to wild land, in {written} squares, in {timer.Elapsed.TotalMinutes:0.0} min");
    }

    /// <summary>
    /// The fields and pastures of one land cover square to take away. Each is ranked by how much
    /// wild land is round it (within FrontierKm) and how far it is from a town of the year (up to
    /// TownKm); in each HYDE cell, the cut-off rank leaves the cell's share of fields (and takes
    /// off its new grazing land), and the cut-offs are blended between cell centres.
    /// </summary>
    private static bool[] Removals(LandCover cover, byte[] kinds, long x0, long y0, int size, int perDegree, int margin, int frontier, int townReach,
        double cellPixels, float[] keepCrop, float[] newGrazingKm2, float[] keepGrazing, double pixelKm, out int crops, out int grasses)
    {
        using var _profile = Profile.Time("farmland: choose fields");
        int w = size + 2 * margin;
        var window = new byte[w * w];
        cover.Read(x0 - margin, y0 - margin, w, w, window);

        // Wild land round each point: for fields, anything but farmland, town, water and bare
        // ground; for pasture, woods, scrub, wetland and mangrove only.
        var wild = new float[w * w];
        var woods = new float[w * w];
        for (int i = 0; i < w * w; i++)
        {
            byte k = window[i];
            // Desert counts as wild land round fields: fields in the desert are irrigated, and new.
            wild[i] = k is Cover.Tree or Cover.Shrub or Cover.Grass or Cover.Wetland or Cover.Mangrove or Cover.Moss or Cover.Bare ? 1f : 0f;
            woods[i] = k is Cover.Tree or Cover.Shrub or Cover.Wetland or Cover.Mangrove ? 1f : 0f;
        }

        BoxBlur(wild, w, w, frontier);
        BoxBlur(woods, w, w, frontier);

        // Distance to a town of the year, and to water (rivers, lakes, the sea), on a coarse grid
        // of cells about 1 km across, measured with diagonal steps (a chamfer distance) and blended
        // between cell centres: counted in square steps, the kept fields round each village came
        // out as blocky plus signs. The oldest fields lie round villages and along rivers (the
        // paddies of the Chao Phraya and the Mekong); the uplands between were cleared last.
        // Without water, the trees along rivers counted as wild land round the fields beside them,
        // and the forest came back along every river first, the wrong way round.
        const int cell = 6;
        int cw = w / cell;
        float[] Distances(byte kind)
        {
            var d = new float[cw * cw];
            for (int cy = 0; cy < cw; cy++)
            {
                for (int cx = 0; cx < cw; cx++)
                {
                    bool has = false;
                    for (int y = cy * cell; y < cy * cell + cell && !has; y++)
                    {
                        for (int x = cx * cell; x < cx * cell + cell; x++)
                        {
                            if (window[y * w + x] == kind) { has = true; break; }
                        }
                    }

                    d[cy * cw + cx] = has ? 0f : 1e6f;
                }
            }

            const float diagonal = 1.4142f;
            for (int cy = 0; cy < cw; cy++)
            {
                for (int cx = 0; cx < cw; cx++)
                {
                    int i = cy * cw + cx;
                    if (cx > 0) d[i] = Math.Min(d[i], d[i - 1] + 1);
                    if (cy > 0) d[i] = Math.Min(d[i], d[i - cw] + 1);
                    if (cx > 0 && cy > 0) d[i] = Math.Min(d[i], d[i - cw - 1] + diagonal);
                    if (cx < cw - 1 && cy > 0) d[i] = Math.Min(d[i], d[i - cw + 1] + diagonal);
                }
            }

            for (int cy = cw - 1; cy >= 0; cy--)
            {
                for (int cx = cw - 1; cx >= 0; cx--)
                {
                    int i = cy * cw + cx;
                    if (cx < cw - 1) d[i] = Math.Min(d[i], d[i + 1] + 1);
                    if (cy < cw - 1) d[i] = Math.Min(d[i], d[i + cw] + 1);
                    if (cx < cw - 1 && cy < cw - 1) d[i] = Math.Min(d[i], d[i + cw + 1] + diagonal);
                    if (cx > 0 && cy < cw - 1) d[i] = Math.Min(d[i], d[i + cw - 1] + diagonal);
                }
            }

            return d;
        }

        var distances = Profile.Time("farmland: distances");
        float[] town = Distances(Cover.Built), water = Distances(Cover.Water);
        distances.Dispose();
        float Smooth(float[] grid, int wx, int wy)
        {
            double fx = (wx + 0.5) / cell - 0.5, fy = (wy + 0.5) / cell - 0.5;
            int ix = Math.Clamp((int)Math.Floor(fx), 0, cw - 2), iy = Math.Clamp((int)Math.Floor(fy), 0, cw - 2);
            float tx = (float)Math.Clamp(fx - ix, 0, 1), ty = (float)Math.Clamp(fy - iy, 0, 1);
            return (grid[iy * cw + ix] * (1 - tx) + grid[iy * cw + ix + 1] * tx) * (1 - ty) + (grid[(iy + 1) * cw + ix] * (1 - tx) + grid[(iy + 1) * cw + ix + 1] * tx) * ty;
        }

        double waterCells = WaterKm / (pixelKm * cell);
        double townCells = townReach / (double)cell;
        // A field or pasture is scored for its cell's cut-off and again for itself; both give the
        // same wild land round it and the same score, so they're kept from the first time.
        var aroundKept = new float[w * w];
        var scoreKept = new float[w * w];
        Array.Fill(aroundKept, float.NaN);
        float Score(int x, int y, bool pasture, float need)
        {
            int at = (y + margin) * w + x + margin;
            if (float.IsNaN(aroundKept[at])) (aroundKept[at], scoreKept[at]) = Unkept(x, y, pasture, at);
            return aroundKept[at] >= need ? scoreKept[at] : -1f;
        }

        (float Around, float Score) Unkept(int x, int y, bool pasture, int at)
        {
            float far = (float)Math.Min(Smooth(town, x + margin, y + margin) / townCells, 1.0);
            // Only fields with at least "need" of wild land (or desert) round them can be new, and
            // of those the farthest from a town go first; the rest score -1 and are always kept.
            // How much is needed depends on how much of the cell HYDE says was already farmed then
            // (Need): where almost none was (Mato Grosso), any field can go; where most was (the
            // Nile delta), only a real frontier can, not a ring of village trees, which is what a
            // fixed 10% had taken away all over the delta. Pasture is measured against woods only,
            // so natural steppe and prairie stay grassland.
            // Smooth noise at two sizes (about 3 km and 0.8 km) sways both the frontier test and
            // the rank, so what goes has a ragged, patchy edge like real clearings rather than
            // following the smooth contours of the wild land round it, which made round blobs.
            float dry = (float)Math.Min(Smooth(water, x + margin, y + margin) / waterCells, 1.0);
            long wx = x0 + x, wy = y0 + y;
            float noise = 0.6f * TownShrink.Noise(wx / 20.0, wy / 20.0) + 0.4f * TownShrink.Noise(wx / 5.0 + 31.7, wy / 5.0 + 17.3);
            float around = (pasture ? woods[at] : wild[at]) * (1f + 0.3f * noise);
            return (around, 0.5f * around + 0.5f * far + dry + 0.6f * noise);
        }

        var cutoffs = Profile.Time("farmland: cell cut-offs");
        // Each HYDE cell's cut-off: the score above which its fields (or pastures) go. HYDE cells
        // are 62.5 land cover pixels across, so they're placed by their real position (rounding
        // that to 62 had the cells drift by up to a degree across the world, and left squares of
        // fields where the wrong cell said nothing had changed), with a ring of cells round the
        // square so the cut-offs blend across its edges.
        int hx0 = (int)Math.Floor(x0 / cellPixels) - 1, hy0 = (int)Math.Floor(y0 / cellPixels) - 1;
        int hx1 = (int)Math.Floor((x0 + size - 1) / cellPixels) + 1, hy1 = (int)Math.Floor((y0 + size - 1) / cellPixels) + 1;
        int cellsX = hx1 - hx0 + 1, cellsY = hy1 - hy0 + 1;
        var cropCut = new float[cellsX * cellsY];
        var grassCut = new float[cellsX * cellsY];
        var cropNeed = new float[cellsX * cellsY];
        var grassNeed = new float[cellsX * cellsY];
        double pixelKm2 = pixelKm * pixelKm;
        for (int hy = hy0; hy <= hy1; hy++)
        {
            for (int hx = hx0; hx <= hx1; hx++)
            {
                int slot = (hy - hy0) * cellsX + hx - hx0;
                cropCut[slot] = float.MaxValue;
                grassCut[slot] = float.MaxValue;
                if (hy < 0 || hy >= 180 * CellsPerDegree) continue;
                int wrapped = ((hx % (360 * CellsPerDegree)) + 360 * CellsPerDegree) % (360 * CellsPerDegree);
                int ci = hy * 360 * CellsPerDegree + wrapped;
                cropNeed[slot] = Need(keepCrop?[ci] ?? 1f, MinWildAround);
                grassNeed[slot] = Need(keepGrazing[ci], MinWoodsAround);
                var cropScores = new List<float>();
                var grassScores = new List<float>();
                // The square's own pixels in this cell: world pixel X is in cell floor(X / cellPixels).
                int ly0 = (int)Math.Ceiling(hy * cellPixels - y0), ly1 = (int)Math.Ceiling((hy + 1) * cellPixels - y0);
                int lx0 = (int)Math.Ceiling(hx * cellPixels - x0), lx1 = (int)Math.Ceiling((hx + 1) * cellPixels - x0);
                for (int y = ly0; y < ly1; y++)
                {
                    for (int x = lx0; x < lx1; x++)
                    {
                        if (x < -margin + frontier || y < -margin + frontier || x >= size + margin - frontier || y >= size + margin - frontier) continue;
                        byte k = window[(y + margin) * w + x + margin];
                        if (k == Cover.Crop && keepCrop != null) cropScores.Add(Score(x, y, false, cropNeed[slot]));
                        else if (k == Cover.Grass && newGrazingKm2 != null) grassScores.Add(Score(x, y, true, grassNeed[slot]));
                    }
                }

                if (keepCrop != null && cropScores.Count > 0 && keepCrop[ci] < 0.999f)
                {
                    cropScores.Sort();
                    int keep = (int)Math.Round(cropScores.Count * keepCrop[ci]);
                    cropCut[slot] = keep >= cropScores.Count ? float.MaxValue : cropScores[Math.Max(keep, 0)];
                }

                if (newGrazingKm2 != null && grassScores.Count > 0 && newGrazingKm2[ci] > 0.5f)
                {
                    grassScores.Sort();
                    int take = Math.Min(grassScores.Count, (int)Math.Round(newGrazingKm2[ci] / pixelKm2));
                    grassCut[slot] = take <= 0 ? float.MaxValue : grassScores[grassScores.Count - take];
                }
            }
        }

        // The wild land needed round a field, from how much of its cell was already farmed then.
        // Where most fields are new (under half kept), none is needed: there the old forest is
        // often gone altogether (the Khorat plateau's uplands were cleared to the last tree), so
        // the only wild land left is the trees along rivers, and needing it put every removal in
        // a band round them. Where most fields are old, the need rises to MinWildAround at 80%
        // kept, so only a real frontier goes, not the fields round village groves.
        static float Need(float keep, float most) => most * Math.Clamp((keep - 0.5f) / 0.3f, 0f, 1f);

        // A per-cell value blended between the four nearest cell centres, like Cut.
        float Blend(float[] grid, int x, int y)
        {
            double fx = (x0 + x + 0.5) / cellPixels - 0.5 - hx0, fy = (y0 + y + 0.5) / cellPixels - 0.5 - hy0;
            int ix = (int)Math.Floor(fx), iy = (int)Math.Floor(fy);
            float tx = (float)(fx - ix), ty = (float)(fy - iy);
            float G(int gx, int gy) => grid[Math.Clamp(gy, 0, cellsY - 1) * cellsX + Math.Clamp(gx, 0, cellsX - 1)];
            return (G(ix, iy) * (1 - tx) + G(ix + 1, iy) * tx) * (1 - ty) + (G(ix, iy + 1) * (1 - tx) + G(ix + 1, iy + 1) * tx) * ty;
        }

        float Cut(float[] cuts, int x, int y)
        {
            // Blended between the four nearest cell centres; a cell with nothing to take counts
            // as very high, so the blend never takes from it.
            double fx = (x0 + x + 0.5) / cellPixels - 0.5 - hx0, fy = (y0 + y + 0.5) / cellPixels - 0.5 - hy0;
            int ix = (int)Math.Floor(fx), iy = (int)Math.Floor(fy);
            float tx = (float)(fx - ix), ty = (float)(fy - iy);
            float C(int gx, int gy) => Math.Min(cuts[Math.Clamp(gy, 0, cellsY - 1) * cellsX + Math.Clamp(gx, 0, cellsX - 1)], 10f);
            return (C(ix, iy) * (1 - tx) + C(ix + 1, iy) * tx) * (1 - ty) + (C(ix, iy + 1) * (1 - tx) + C(ix + 1, iy + 1) * tx) * ty;
        }
        cutoffs.Dispose();

        var perPixel = Profile.Time("farmland: final pass");
        var removed = new bool[size * size];
        crops = 0;
        grasses = 0;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                byte k = kinds[y * size + x];
                if (k == Cover.Crop && keepCrop != null && Score(x, y, false, Blend(cropNeed, x, y)) > Cut(cropCut, x, y))
                {
                    removed[y * size + x] = true;
                    crops++;
                }
                else if (k == Cover.Grass && newGrazingKm2 != null && Score(x, y, true, Blend(grassNeed, x, y)) > Cut(grassCut, x, y))
                {
                    removed[y * size + x] = true;
                    grasses++;
                }
            }
        }

        // Settlements in the middle of land that's been turned back to the wild go too: the farm
        // towns of a cleared frontier (Rondônia's fishbone towns, the Virgin Lands' state farms)
        // weren't there before the fields were. A built point goes if at least SettlementWild of
        // the farmland and pasture within 2 km of it is being turned back.
        int ring = Math.Max(1, (int)Math.Round(2.0 / pixelKm));
        var gone = new float[size * size];
        var farmed = new float[size * size];
        for (int i = 0; i < gone.Length; i++)
        {
            gone[i] = removed[i] ? 1f : 0f;
            farmed[i] = kinds[i] is Cover.Crop or Cover.Grass || removed[i] ? 1f : 0f;
        }

        BoxBlur(gone, size, size, ring);
        BoxBlur(farmed, size, size, ring);
        for (int i = 0; i < removed.Length; i++)
        {
            if (kinds[i] != Cover.Built || farmed[i] < 0.2f || gone[i] < SettlementWild * farmed[i]) continue;
            removed[i] = true;
            crops++;
        }

        perPixel.Dispose();
        return removed;
    }

    /// <summary>Small pieces take the most common wild ground beside them; returns the big pieces, for copying.</summary>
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
                if (x > 0 && removed[at - 1] && !seen[at - 1]) { seen[at - 1] = true; queue.Enqueue(at - 1); }
                if (x < size - 1 && removed[at + 1] && !seen[at + 1]) { seen[at + 1] = true; queue.Enqueue(at + 1); }
                if (y > 0 && removed[at - size] && !seen[at - size]) { seen[at - size] = true; queue.Enqueue(at - size); }
                if (y < size - 1 && removed[at + size] && !seen[at + size]) { seen[at + size] = true; queue.Enqueue(at + size); }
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
                        if (removed[ny * size + nx] || k >= Cover.Count || k is Cover.Built or Cover.Water or Cover.Crop) continue;
                        counts[k]++;
                    }
                }

                int top = Cover.Shrub;
                for (int k = 0; k < Cover.Count; k++)
                {
                    if (counts[k] > counts[top]) top = k;
                }

                kinds[at] = (byte)top;
            }
        }

        return big;
    }

    private static void BoxBlur(float[] values, int w, int h, int r) => Filters.BoxBlur(values, w, h, r);
}
