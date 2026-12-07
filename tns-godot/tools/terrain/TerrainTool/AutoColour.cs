using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Tns.Core.Terrain;

namespace Tns.Tools.Terrain;

/// <summary>
/// Bare-ground colour and detail made without hand-drawn outlines (palette "autoAreas").
///
/// 1. Colour. The picture's colour of each class (bare, shrub, grass) is measured on a grid of
///    about 2.3 km, from pixels that are wholly that class in today's land cover (the picture shows
///    today), then softened, and drawn wherever the 1946 cover has the class. Every cell can be snapped
///    to the nearest colour of a small library (k-means over all automatic areas), and the labels
///    are smoothed so each patch of one colour is a whole landform rather than speckle. Snapping
///    removes the picture's small capture-strip shifts; the real differences between landforms
///    are larger than a library step and survive.
/// 2. Detail. Local brightness (the picture divided by its own 9 km average) is taken only where
///    the ground is bare in both maps all round. Where 1946 bare ground is not bare today (irrigated
///    circles, towns, roads), the detail is copied in blocks from nearby unchanged ground of the
///    same library colour.
/// </summary>
internal sealed class AutoColour
{
    public const int CellsPerDegree = 48;
    public const int DetailPerDegree = 192;
    /// <summary>The land-cover classes whose colour and detail are measured. Bare ground comes first.</summary>
    public static readonly int[] Classes = { Cover.Bare, Cover.Shrub, Cover.Grass };
    private static readonly int[] ClassIndex = MakeClassIndex();
    private readonly Area[] _areas;
    /// <summary>One library per class; null where a class has too little unchanged ground to measure.</summary>
    public float[][][] Libraries { get; }
    private float[][] Library; // the class being snapped

    private static int[] MakeClassIndex()
    {
        var index = Enumerable.Repeat(-1, 256).ToArray();
        for (int k = 0; k < Classes.Length; k++) index[Classes[k]] = k;
        return index;
    }

    public static bool Handles(int cover) => ClassIndex[cover] >= 0;

    public sealed class Area
    {
        public AuthoredPalette.AutoArea Spec;
        public int West, North, Width, Height; // grid cells from -180 and from 90
        public float[][] Colours = new float[Classes.Length][]; // per class: snapped, softened, linear RGB
        public float[][] Known = new float[Classes.Length][];   // per class: 1 where measured nearby, fading to 0
        public byte[] Label;                                     // bare-ground library label, for copy-fill
        public float[][] Share = new float[Classes.Length][];   // per class: its share of the cell's 1946 ground
        public float[] ColourConfidence;                         // the classes' measured confidence, weighted by share
        public float[] DetailCoverage;                           // share of the cell's detail samples that hold detail
        public int DWest, DNorth, DWidth, DHeight; // detail samples
        public float[] Variation;
        public byte[] DetailState;               // 0 none, 1 measured, 2 copied

        public float Weight(double latitude, double longitude)
        {
            var b = Spec.Bounds;
            double dx = Math.Min(longitude - b[0], b[2] - longitude);
            double dy = Math.Min(latitude - b[1], b[3] - latitude);
            float t = (float)Math.Clamp(Math.Min(dx, dy) / Spec.FadeDegrees, 0, 1);
            return t * t * (3 - 2 * t);
        }
    }

    public AutoColour(AuthoredPalette.AutoArea[] specs, int librarySize, IWorldPicture picture,
        LandCover historical, LandCover modern, string debugFolder)
    {
        if (debugFolder != null) Directory.CreateDirectory(debugFolder);
        _areas = specs.Select(spec => new Area { Spec = spec }).ToArray();

        // 1. Measure the colour of each class on ground that is that class then and now.
        var measured = new List<(float[] Rgb, float[] Count, float[] Known)[]>();
        foreach (var area in _areas)
        {
            var started = DateTime.Now;
            measured.Add(MeasureColour(area, picture, historical, modern));
            Console.WriteLine($"Auto colour for {area.Spec.Name}: measured {area.Width} x {area.Height} cells in {(DateTime.Now - started).TotalSeconds:0} s.");
        }

        // 2. One library per class for every automatic area.
        Libraries = new float[Classes.Length][][];
        var libraryFile = new Dictionary<string, object>();
        for (int k = 0; k < Classes.Length; k++)
        {
            int kk = k;
            Libraries[k] = MakeLibrary(measured.Where((m, a) => _areas[a].Spec.FitLibrary).Select(m => (m[kk].Rgb, m[kk].Count)).ToList(), librarySize, Cover.Names[Classes[k]]);
            if (Libraries[k] == null) continue;
            Library = Libraries[k];
            for (int a = 0; a < _areas.Length; a++)
            {
                SnapAndSoften(_areas[a], k, measured[a][k].Rgb, measured[a][k].Count);
                _areas[a].Known[k] = measured[a][k].Known;
                if (debugFolder != null)
                {
                    string stem = Path.Combine(debugFolder, $"{Slug(_areas[a].Spec.Name)}_{Cover.Names[Classes[k]]}");
                    SaveColour(stem + "_measured.png", measured[a][k].Rgb, _areas[a].Width, _areas[a].Height);
                    SaveColour(stem + "_snapped.png", _areas[a].Colours[k], _areas[a].Width, _areas[a].Height);
                }
            }
            libraryFile[Cover.Names[Classes[k]]] = Libraries[k].Select(c => Hex(c)).ToArray();
        }
        if (Libraries[0] == null) throw new InvalidDataException("Too little bare ground in the automatic areas to make a colour library.");
        foreach (var area in _areas) area.ColourConfidence = ColourConfidenceOf(area);
        if (debugFolder != null)
            File.WriteAllText(Path.Combine(debugFolder, "library.json"), JsonSerializer.Serialize(libraryFile, new JsonSerializerOptions { WriteIndented = true }));

        // 3. Detail from unchanged ground, copied into changed ground.
        foreach (var area in _areas)
        {
            var started = DateTime.Now;
            int copied = MeasureDetail(area, picture, historical, modern, debugFolder);
            area.DetailCoverage = DetailCoverageOf(area);
            Console.WriteLine($"Auto detail for {area.Spec.Name}: {area.DWidth} x {area.DHeight} samples, {copied:N0} copied into changed ground, {(DateTime.Now - started).TotalSeconds:0} s.");
            if (debugFolder != null) SaveDetail(Path.Combine(debugFolder, $"{Slug(area.Spec.Name)}_detail.png"), area);
        }
    }

    // How sure the measured colour is in each cell: every measured class's confidence, weighted by
    // its share of the measured classes there. A cell of well-measured sand with a little unmeasured
    // grass is mostly sure; one that is mostly grass the area could not measure is not.
    private static float[] ColourConfidenceOf(Area area)
    {
        int n = area.Width * area.Height;
        var confidence = new float[n];
        for (int i = 0; i < n; i++)
        {
            float shares = 0, sure = 0;
            for (int k = 0; k < Classes.Length; k++)
            {
                float share = area.Share[k][i];
                shares += share;
                if (area.Known[k] != null && area.Colours[k] != null) sure += share * area.Known[k][i];
            }
            confidence[i] = shares > 0.01f ? sure / shares : 0;
        }
        return confidence;
    }

    // The share of each colour cell's detail samples that hold measured or copied detail.
    private static float[] DetailCoverageOf(Area area)
    {
        var coverage = new float[area.Width * area.Height];
        var samples = new float[area.Width * area.Height];
        for (int y = 0; y < area.DHeight; y++)
        {
            int cy = (area.DNorth + y) * CellsPerDegree / DetailPerDegree - area.North;
            if (cy < 0 || cy >= area.Height) continue;
            for (int x = 0; x < area.DWidth; x++)
            {
                int cx = (area.DWest + x) * CellsPerDegree / DetailPerDegree - area.West;
                if (cx < 0 || cx >= area.Width) continue;
                int i = cy * area.Width + cx;
                samples[i]++;
                if (area.DetailState[y * area.DWidth + x] != 0) coverage[i]++;
            }
        }
        for (int i = 0; i < coverage.Length; i++) coverage[i] = samples[i] > 0 ? coverage[i] / samples[i] : 0;
        Filters.BoxBlur(coverage, area.Width, area.Height, 1);
        return coverage;
    }

    private static string Slug(string name) => new string(name.Select(c => char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : '_').ToArray());

    private static (float[] Rgb, float[] Count, float[] Known)[] MeasureColour(Area area, IWorldPicture picture, LandCover historical, LandCover modern)
    {
        var b = area.Spec.Bounds;
        area.West = (int)Math.Floor((b[0] + 180) * CellsPerDegree);
        area.North = (int)Math.Floor((90 - b[3]) * CellsPerDegree);
        area.Width = (int)Math.Ceiling((b[2] + 180) * CellsPerDegree) - area.West;
        area.Height = (int)Math.Ceiling((90 - b[1]) * CellsPerDegree) - area.North;
        int w = area.Width, h = area.Height, classes = Classes.Length;
        var rgb = new float[classes][];
        var count = new float[classes][];
        for (int k = 0; k < classes; k++) { rgb[k] = new float[w * h * 3]; count[k] = new float[w * h]; area.Share[k] = new float[w * h]; }
        var total = new float[w * h]; // picture pixels with any known 1946 cover
        double perCell = picture.PerDegree / CellsPerDegree;
        int coverPerDegree = historical.PixelsPerDegree;
        var table = ColourTable.SrgbToLinear;
        // One row of cells at a time: read both cover maps for the row, then the picture's pixels.
        int coverRows = (int)Math.Ceiling((double)coverPerDegree / CellsPerDegree) + 3;
        long coverWest = (long)Math.Floor((area.West / (double)CellsPerDegree) * coverPerDegree);
        int coverWidth = (int)Math.Ceiling(w / (double)CellsPerDegree * coverPerDegree) + 2;
        var before = new byte[coverWidth * coverRows];
        var now = new byte[coverWidth * coverRows];
        for (int y = 0; y < h; y++)
        {
            long coverNorth = (long)Math.Floor((area.North + y) / (double)CellsPerDegree * coverPerDegree);
            historical.Read(coverWest, coverNorth, coverWidth, coverRows, before);
            modern.Read(coverWest, coverNorth, coverWidth, coverRows, now);
            long py0 = (long)Math.Floor((area.North + y) * perCell), py1 = (long)Math.Floor((area.North + y + 1) * perCell);
            for (int x = 0; x < w; x++)
            {
                long px0 = (long)Math.Floor((area.West + x) * perCell), px1 = (long)Math.Floor((area.West + x + 1) * perCell);
                int i = y * w + x;
                for (long py = py0; py < py1; py++)
                    for (long px = px0; px < px1; px++)
                    {
                        // Every cover pixel under the picture pixel's footprint must be the same
                        // measured class, then and now, so a field or road inside it cannot pass.
                        long cx0 = (long)Math.Floor(px / picture.PerDegree * coverPerDegree) - coverWest;
                        long cx1 = (long)Math.Ceiling((px + 1) / picture.PerDegree * coverPerDegree) - 1 - coverWest;
                        long cy0 = (long)Math.Floor(py / picture.PerDegree * coverPerDegree) - coverNorth;
                        long cy1 = (long)Math.Ceiling((py + 1) / picture.PerDegree * coverPerDegree) - 1 - coverNorth;
                        if (cx0 < 0 || cy0 < 0 || cx1 >= coverWidth || cy1 >= coverRows) continue;
                        // Shares follow the 1946 cover, where the colour will be drawn.
                        byte then = before[(int)(cy0 * coverWidth + cx0)];
                        if (then != Cover.Unknown)
                        {
                            total[i]++;
                            if (ClassIndex[then] >= 0) area.Share[ClassIndex[then]][i]++;
                        }
                        // The colour follows today's cover, which is what the picture shows: every
                        // cover pixel under the picture pixel's footprint must be the same measured
                        // class today, so a field or road inside it cannot pass. What the ground was
                        // in 1946 does not matter here; the colour is drawn wherever 1946 had the class.
                        byte kind = now[(int)(cy0 * coverWidth + cx0)];
                        if (kind == Cover.Unknown || ClassIndex[kind] < 0) continue;
                        bool same = true;
                        for (long cy = cy0; cy <= cy1 && same; cy++)
                            for (long cx = cx0; cx <= cx1; cx++)
                                if (now[(int)(cy * coverWidth + cx)] != kind) { same = false; break; }
                        if (!same) continue;
                        int k = ClassIndex[kind];
                        if (!picture.TryGet(px, py, out byte pr, out byte pg, out byte pb)) continue;
                        rgb[k][i * 3] += table[pr]; rgb[k][i * 3 + 1] += table[pg]; rgb[k][i * 3 + 2] += table[pb]; count[k][i]++;
                    }
            }
        }
        // Each class's share of the 1946 ground, softened like the colour (about 5 km).
        Filters.BoxBlur(total, w, h, 2);
        Filters.BoxBlur(total, w, h, 2);
        for (int k = 0; k < classes; k++)
        {
            Filters.BoxBlur(area.Share[k], w, h, 2);
            Filters.BoxBlur(area.Share[k], w, h, 2);
            for (int i = 0; i < w * h; i++) area.Share[k][i] = total[i] > 0 ? area.Share[k][i] / total[i] : 0;
        }
        var result = new (float[] Rgb, float[] Count, float[] Known)[classes];
        for (int k = 0; k < classes; k++) result[k] = Fill(rgb[k], count[k], w, h);
        return result;
    }

    // Soften (about 5 km), filling cells that measured nothing from wider around. Known is 1 where the
    // colour came from within about 20 km, 0.5 from within about 75 km, and 0 beyond, then softened,
    // so the baker falls back to the palette colour where nothing of the class was measured.
    private static (float[] Rgb, float[] Count, float[] Known) Fill(float[] rgb, float[] count, int w, int h)
    {
        var result = new float[rgb.Length];
        var known = new float[w * h];
        var filled = new bool[w * h];
        foreach (var (radius, confidence) in new[] { (2, 1f), (8, 1f), (32, 0.5f) })
        {
            var sum = new float[3][];
            for (int c = 0; c < 3; c++)
            {
                sum[c] = new float[w * h];
                for (int i = 0; i < w * h; i++) sum[c][i] = rgb[i * 3 + c];
                Filters.BoxBlur(sum[c], w, h, radius);
                Filters.BoxBlur(sum[c], w, h, radius);
            }
            var weight = (float[])count.Clone();
            Filters.BoxBlur(weight, w, h, radius);
            Filters.BoxBlur(weight, w, h, radius);
            for (int i = 0; i < w * h; i++)
            {
                if (filled[i] || weight[i] < 0.5f) continue;
                for (int c = 0; c < 3; c++) result[i * 3 + c] = sum[c][i] / weight[i];
                filled[i] = true;
                known[i] = confidence;
            }
        }
        // Cells with nothing near take the area's mean, which the baker then ignores (known 0).
        double mr = 0, mg = 0, mb = 0, total = 0;
        for (int i = 0; i < w * h; i++) { mr += rgb[i * 3]; mg += rgb[i * 3 + 1]; mb += rgb[i * 3 + 2]; total += count[i]; }
        if (total > 0)
            for (int i = 0; i < w * h; i++)
                if (!filled[i]) { result[i * 3] = (float)(mr / total); result[i * 3 + 1] = (float)(mg / total); result[i * 3 + 2] = (float)(mb / total); }
        Filters.BoxBlur(known, w, h, 4);
        Filters.BoxBlur(known, w, h, 4);
        return (result, count, known);
    }

    // ---- Library ----

    private static float[] ToLab(float r, float g, float b)
    {
        double x = 0.4124 * r + 0.3576 * g + 0.1805 * b;
        double y = 0.2126 * r + 0.7152 * g + 0.0722 * b;
        double z = 0.0193 * r + 0.1192 * g + 0.9505 * b;
        static double F(double t) => t > 0.008856 ? Math.Cbrt(t) : 7.787 * t + 16.0 / 116;
        double fx = F(x / 0.95047), fy = F(y), fz = F(z / 1.08883);
        return new[] { (float)(116 * fy - 16), (float)(500 * (fx - fy)), (float)(200 * (fy - fz)) };
    }

    private static float[][] MakeLibrary(List<(float[] Rgb, float[] Count)> measured, int k, string className)
    {
        // Cells that measured enough unchanged bare ground, weighted by how much.
        var points = new List<(float[] Lab, float[] Rgb, float W)>();
        foreach (var (rgb, count) in measured)
            for (int i = 0; i < count.Length; i++)
                if (count[i] >= 4)
                    points.Add((ToLab(rgb[i * 3], rgb[i * 3 + 1], rgb[i * 3 + 2]), new[] { rgb[i * 3], rgb[i * 3 + 1], rgb[i * 3 + 2] }, count[i]));
        if (points.Count < 4 * k) { Console.WriteLine($"Auto colour library for {className}: only {points.Count:N0} cells, not measured."); return null; }
        var random = new Random(1946);
        var centres = new List<float[]> { points[random.Next(points.Count)].Lab };
        var nearest = new double[points.Count];
        while (centres.Count < k)
        {
            double total = 0;
            for (int i = 0; i < points.Count; i++)
            {
                nearest[i] = centres.Min(c => Distance(points[i].Lab, c)) * points[i].W;
                total += nearest[i];
            }
            double pick = random.NextDouble() * total;
            int chosen = 0;
            for (; chosen < points.Count - 1 && (pick -= nearest[chosen]) > 0; chosen++) { }
            centres.Add(points[chosen].Lab);
        }
        var assignment = new int[points.Count];
        var rgbCentres = new float[k][];
        for (int iteration = 0; iteration < 30; iteration++)
        {
            System.Threading.Tasks.Parallel.For(0, points.Count, i =>
            {
                int best = 0; double bestDistance = double.MaxValue;
                for (int c = 0; c < k; c++)
                {
                    double d = Distance(points[i].Lab, centres[c]);
                    if (d < bestDistance) { bestDistance = d; best = c; }
                }
                assignment[i] = best;
            });
            var lab = new double[k, 3]; var rgb = new double[k, 3]; var weight = new double[k];
            for (int i = 0; i < points.Count; i++)
            {
                int c = assignment[i]; float w = points[i].W; weight[c] += w;
                for (int j = 0; j < 3; j++) { lab[c, j] += points[i].Lab[j] * w; rgb[c, j] += points[i].Rgb[j] * w; }
            }
            for (int c = 0; c < k; c++)
            {
                if (weight[c] == 0) continue;
                centres[c] = new[] { (float)(lab[c, 0] / weight[c]), (float)(lab[c, 1] / weight[c]), (float)(lab[c, 2] / weight[c]) };
                rgbCentres[c] = new[] { (float)(rgb[c, 0] / weight[c]), (float)(rgb[c, 1] / weight[c]), (float)(rgb[c, 2] / weight[c]) };
            }
        }
        // Lightest first, so the library file reads in order.
        var order = Enumerable.Range(0, k).Where(c => rgbCentres[c] != null).OrderByDescending(c => centres[c][0]).ToArray();
        Console.WriteLine($"Auto colour library for {className}: {order.Length} colours from {points.Count:N0} cells: " +
            string.Join(" ", order.Select(c => Hex(rgbCentres[c]))));
        return order.Select(c => rgbCentres[c]).ToArray();
    }

    private static double Distance(float[] a, float[] b)
    {
        double l = a[0] - b[0], x = a[1] - b[1], y = a[2] - b[2];
        return l * l + x * x + y * y;
    }

    private static string Hex(float[] linear) =>
        $"#{ColourTable.LinearToSrgb(linear[0]):x2}{ColourTable.LinearToSrgb(linear[1]):x2}{ColourTable.LinearToSrgb(linear[2]):x2}";

    private void SnapAndSoften(Area area, int classIndex, float[] rgb, float[] count)
    {
        int w = area.Width, h = area.Height;
        var labLibrary = Library.Select(c => ToLab(c[0], c[1], c[2])).ToArray();
        var label = new byte[w * h];
        System.Threading.Tasks.Parallel.For(0, w * h, i =>
        {
            var lab = ToLab(rgb[i * 3], rgb[i * 3 + 1], rgb[i * 3 + 2]);
            int best = 0; double bestDistance = double.MaxValue;
            for (int c = 0; c < labLibrary.Length; c++)
            {
                double d = Distance(lab, labLibrary[c]);
                if (d < bestDistance) { bestDistance = d; best = c; }
            }
            label[i] = (byte)best;
        });

        // Majority over about 11 km, three times: patches become whole landforms, speckle goes.
        // A cell's vote counts by how much unchanged bare ground it measured, so colours inferred
        // from farther away cannot outvote measured ones.
        var confidence = new float[w * h];
        for (int i = 0; i < w * h; i++) confidence[i] = 0.05f + Math.Min(1f, count[i] / 12f);
        int radius = area.Spec.SmoothCells;
        for (int pass = 0; pass < 3; pass++)
        {
            var next = new byte[label.Length];
            System.Threading.Tasks.Parallel.For(0, h, y =>
            {
                var votes = new float[Library.Length];
                for (int x = 0; x < w; x++)
                {
                    Array.Clear(votes);
                    for (int dy = -radius; dy <= radius; dy++)
                    {
                        int yy = Math.Clamp(y + dy, 0, h - 1);
                        for (int dx = -radius; dx <= radius; dx++)
                        {
                            int at = yy * w + Math.Clamp(x + dx, 0, w - 1);
                            votes[label[at]] += confidence[at];
                        }
                    }
                    int best = label[y * w + x];
                    for (int c = 0; c < votes.Length; c++) if (votes[c] > votes[best]) best = c;
                    next[y * w + x] = (byte)best;
                }
            });
            label = next;
        }
        if (classIndex == 0) area.Label = label;

        // Without snapping, the softened measured colour is used as it is (the labels still guide copying).
        if (!area.Spec.Snap) { area.Colours[classIndex] = (float[])rgb.Clone(); return; }

        // Library colours with soft edges (about 6 km), so a change of colour is a gradual one.
        area.Colours[classIndex] = new float[w * h * 3];
        for (int c = 0; c < 3; c++)
        {
            var channel = new float[w * h];
            for (int i = 0; i < w * h; i++) channel[i] = Library[label[i]][c];
            Filters.BoxBlur(channel, w, h, area.Spec.BlendCells);
            Filters.BoxBlur(channel, w, h, area.Spec.BlendCells);
            for (int i = 0; i < w * h; i++) area.Colours[classIndex][i * 3 + c] = channel[i];
        }
    }

    // ---- Detail ----

    private const int BackgroundRadius = 16; // about 9 km per pass at 192 per degree
    private const int Block = 12, Overlap = 4, DonorRadius = 72, DonorStep = 3;

    private static int MeasureDetail(Area area, IWorldPicture picture, LandCover historical, LandCover modern, string debugFolder)
    {
        var b = area.Spec.Bounds;
        area.DWest = (int)Math.Floor((b[0] + 180) * DetailPerDegree);
        area.DNorth = (int)Math.Floor((90 - b[3]) * DetailPerDegree);
        area.DWidth = (int)Math.Ceiling((b[2] + 180) * DetailPerDegree) - area.DWest;
        area.DHeight = (int)Math.Ceiling((90 - b[1]) * DetailPerDegree) - area.DNorth;
        int w = area.DWidth, h = area.DHeight;
        var luminance = new float[w * h];
        var sampleClass = new byte[w * h]; // index into Classes where unchanged all round, else 255
        var wanted = new bool[w * h]; // bare in 1946
        int coverPerDegree = historical.PixelsPerDegree;
        double coverPerSample = (double)coverPerDegree / DetailPerDegree;
        long coverWest = (long)Math.Floor(area.DWest * coverPerSample) - 2;
        int coverWidth = (int)Math.Ceiling(w * coverPerSample) + 6;
        const int RowsPerBand = 64;
        int bandCoverRows = (int)Math.Ceiling(RowsPerBand * coverPerSample) + 6;
        var before = new byte[coverWidth * bandCoverRows];
        var now = new byte[coverWidth * bandCoverRows];
        var table = ColourTable.SrgbToLinear;
        for (int y0 = 0; y0 < h; y0 += RowsPerBand)
        {
            long coverNorth = (long)Math.Floor((area.DNorth + y0) * coverPerSample) - 2;
            historical.Read(coverWest, coverNorth, coverWidth, bandCoverRows, before);
            modern.Read(coverWest, coverNorth, coverWidth, bandCoverRows, now);
            int y1 = Math.Min(h, y0 + RowsPerBand);
            System.Threading.Tasks.Parallel.For(y0, y1, y =>
            {
                double latitude = 90 - (area.DNorth + y + 0.5) / DetailPerDegree;
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    long cx = (long)Math.Floor((area.DWest + x + 0.5) * coverPerSample) - coverWest;
                    long cy = (long)Math.Floor((area.DNorth + y + 0.5) * coverPerSample) - coverNorth;
                    int centre = (int)(cy * coverWidth + cx);
                    byte kind = before[centre];
                    wanted[i] = kind == Cover.Bare;
                    // Unchanged all round: the same measured class then and now in the 3 x 3 cover pixels about it.
                    bool all = kind != Cover.Unknown && ClassIndex[kind] >= 0 && (area.Spec.VegetationDetail || kind == Cover.Bare);
                    for (int dy = -1; dy <= 1 && all; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int at = centre + dy * coverWidth + dx;
                            if (before[at] != kind || now[at] != kind) { all = false; break; }
                        }
                    double longitude = (area.DWest + x + 0.5) / DetailPerDegree - 180;
                    float light = Luminance(picture, latitude, longitude, table);
                    luminance[i] = light;
                    sampleClass[i] = all && light > 0 ? (byte)ClassIndex[kind] : (byte)255;
                }
            });
        }

        // Brightness relative to the local average of unchanged ground of the same class, so a
        // shrub patch beside bright sand is not darkened twice (its colour already differs).
        var variation = new float[w * h];
        var state = new byte[w * h];
        float strength = area.Spec.Strength;
        var background = new float[w * h];
        var weight = new float[w * h];
        for (int k = 0; k < Classes.Length; k++)
        {
            bool any = false;
            for (int i = 0; i < w * h; i++)
            {
                bool mine = sampleClass[i] == k;
                any |= mine;
                background[i] = mine ? luminance[i] : 0;
                weight[i] = mine ? 1 : 0;
            }
            if (!any) continue;
            for (int pass = 0; pass < 2; pass++)
            {
                Filters.BoxBlur(background, w, h, BackgroundRadius);
                Filters.BoxBlur(weight, w, h, BackgroundRadius);
            }
            for (int i = 0; i < w * h; i++)
            {
                if (sampleClass[i] != k || weight[i] < 0.05f) continue;
                float mean = Math.Max(0.025f, background[i] / weight[i]);
                variation[i] = Math.Clamp((luminance[i] / mean - 1) * strength, -0.3f, 0.3f);
                state[i] = 1;
            }
        }

        // Holdout check: hide measured detail in a box, fill it, and compare with what was hidden.
        float[] hidden = null;
        int hx0 = 0, hy0 = 0, hw = 0, hh = 0;
        if (area.Spec.Holdout != null)
        {
            var hb = area.Spec.Holdout;
            hx0 = Math.Clamp((int)Math.Floor((hb[0] + 180) * DetailPerDegree) - area.DWest, 0, w);
            hy0 = Math.Clamp((int)Math.Floor((90 - hb[3]) * DetailPerDegree) - area.DNorth, 0, h);
            hw = Math.Clamp((int)Math.Ceiling((hb[2] + 180) * DetailPerDegree) - area.DWest, 0, w) - hx0;
            hh = Math.Clamp((int)Math.Ceiling((90 - hb[1]) * DetailPerDegree) - area.DNorth, 0, h) - hy0;
            hidden = new float[hw * hh];
            for (int y = 0; y < hh; y++)
                for (int x = 0; x < hw; x++)
                {
                    int i = (hy0 + y) * w + hx0 + x;
                    hidden[y * hw + x] = state[i] == 1 ? variation[i] : float.NaN;
                    if (state[i] == 1) { state[i] = 0; variation[i] = 0; wanted[i] = true; }
                }
        }

        int copied = area.Spec.CopyFill ? CopyFill(area, variation, state, wanted) : 0;
        area.Variation = variation;
        area.DetailState = state;
        if (hidden != null) ReportHoldout(area, hidden, hx0, hy0, hw, hh, debugFolder);
        return copied;
    }

    private static void ReportHoldout(Area area, float[] hidden, int x0, int y0, int hw, int hh, string debugFolder)
    {
        int w = area.DWidth;
        double error = 0, flat = 0, sx = 0, sy = 0, sxx = 0, syy = 0, sxy = 0; int n = 0, filled = 0;
        for (int y = 0; y < hh; y++)
            for (int x = 0; x < hw; x++)
            {
                float truth = hidden[y * hw + x];
                if (float.IsNaN(truth)) continue;
                int i = (y0 + y) * w + x0 + x;
                float guess = area.Variation[i];
                if (area.DetailState[i] == 2) filled++;
                n++; error += (guess - truth) * (guess - truth); flat += truth * truth;
                sx += guess; sy += truth; sxx += guess * guess; syy += truth * truth; sxy += guess * truth;
            }
        if (n == 0) return;
        double cov = sxy / n - sx / n * (sy / n), vx = sxx / n - sx / n * (sx / n), vy = syy / n - sy / n * (sy / n);
        Console.WriteLine($"Holdout in {area.Spec.Name}: {n:N0} hidden samples, {filled * 100.0 / n:0}% filled, " +
            $"RMS {Math.Sqrt(error / n):0.000} against {Math.Sqrt(flat / n):0.000} for flat ground, " +
            $"brightness s.d. {Math.Sqrt(Math.Max(0, vx)):0.000} filled vs {Math.Sqrt(Math.Max(0, vy)):0.000} hidden, " +
            $"correlation {cov / Math.Sqrt(Math.Max(1e-12, vx * vy)):0.00}");
        if (debugFolder == null) return;
        // Hidden detail on the left, the fill on the right.
        var canvas = new Canvas(2 * hw + 8, hh, (0, 0, 0));
        for (int y = 0; y < hh; y++)
            for (int x = 0; x < hw; x++)
            {
                float truth = hidden[y * hw + x];
                byte a = float.IsNaN(truth) ? (byte)0 : (byte)Math.Clamp(128 + truth * 400, 0, 255);
                byte b = (byte)Math.Clamp(128 + area.Variation[(y0 + y) * w + x0 + x] * 400, 0, 255);
                canvas.Set(x, y, (a, a, a));
                canvas.Set(hw + 8 + x, y, (b, b, b));
            }
        canvas.SavePng(Path.Combine(debugFolder, $"{Slug(area.Spec.Name)}_holdout.png"));
    }

    private static float Luminance(IWorldPicture source, double latitude, double longitude, float[] table)
    {
        double x = (longitude + 180) * source.PerDegree - 0.5;
        double y = (90 - latitude) * source.PerDegree - 0.5;
        long ix = (long)Math.Floor(x), iy = (long)Math.Floor(y);
        float fx = (float)(x - ix), fy = (float)(y - iy);
        float a = At(ix, iy), b = At(ix + 1, iy), c = At(ix, iy + 1), d = At(ix + 1, iy + 1);
        if (Math.Min(Math.Min(a, b), Math.Min(c, d)) < 0) return 0;
        return (a * (1 - fx) + b * fx) * (1 - fy) + (c * (1 - fx) + d * fx) * fy;

        float At(long column, long row)
        {
            if (!source.TryGet(column, row, out byte r, out byte g, out byte bl)) return -1;
            return 0.2126f * table[r] + 0.7152f * table[g] + 0.0722f * table[bl];
        }
    }

    /// <summary>
    /// Fills ground that was bare in 1946 but has no unchanged detail, block by block, from the
    /// nearby unchanged block that best continues what is already there and has the same library
    /// colour. Blocks overlap and are blended across the overlap.
    /// </summary>
    private static int CopyFill(Area area, float[] variation, byte[] state, bool[] wanted)
    {
        int w = area.DWidth, h = area.DHeight;
        // Summed table of measured samples, to test a whole donor block in one step.
        var sum = new int[(w + 1) * (h + 1)];
        for (int y = 0; y < h; y++)
        {
            int row = 0;
            for (int x = 0; x < w; x++)
            {
                row += state[y * w + x] == 1 && wanted[y * w + x] ? 1 : 0; // donors: measured bare ground only
                sum[(y + 1) * (w + 1) + x + 1] = sum[y * (w + 1) + x + 1] + row;
            }
        }
        int Measured(int x, int y, int size) =>
            sum[(y + size) * (w + 1) + x + size] - sum[y * (w + 1) + x + size] - sum[(y + size) * (w + 1) + x] + sum[y * (w + 1) + x];

        int LabelAt(int x, int y)
        {
            double longitude = (area.DWest + x + 0.5) / DetailPerDegree - 180;
            double latitude = 90 - (area.DNorth + y + 0.5) / DetailPerDegree;
            int cx = Math.Clamp((int)Math.Floor((longitude + 180) * CellsPerDegree) - area.West, 0, area.Width - 1);
            int cy = Math.Clamp((int)Math.Floor((90 - latitude) * CellsPerDegree) - area.North, 0, area.Height - 1);
            return area.Label[cy * area.Width + cx];
        }

        int copied = 0;
        int stride = Block - Overlap;
        for (int by = 0; by + Block <= h; by += stride)
            for (int bx = 0; bx + Block <= w; bx += stride)
            {
                bool needed = false;
                for (int y = by; y < by + Block && !needed; y++)
                    for (int x = bx; x < bx + Block; x++)
                        if (wanted[y * w + x] && state[y * w + x] == 0) { needed = true; break; }
                if (!needed) continue;
                int label = LabelAt(bx + Block / 2, by + Block / 2);
                double bestScore = double.MaxValue; int bestX = -1, bestY = -1;
                var gate = new object();
                System.Threading.Tasks.Parallel.For(0, 2 * DonorRadius / DonorStep + 1, row =>
                {
                    int oy = -DonorRadius + row * DonorStep;
                    double rowScore = double.MaxValue; int rowX = -1, rowY = -1;
                    for (int ox = -DonorRadius; ox <= DonorRadius; ox += DonorStep)
                    {
                        int dx0 = bx + ox, dy0 = by + oy;
                        if (dx0 < 0 || dy0 < 0 || dx0 + Block > w || dy0 + Block > h) continue;
                        if (Measured(dx0, dy0, Block) < Block * Block) continue;
                        if (LabelAt(dx0 + Block / 2, dy0 + Block / 2) != label) continue; // same library colour only
                        double score = 0;
                        int compared = 0; double error = 0;
                        for (int y = 0; y < Block; y++)
                            for (int x = 0; x < Block; x++)
                            {
                                int target = (by + y) * w + bx + x;
                                if (state[target] == 0) continue;
                                double d = variation[target] - variation[(dy0 + y) * w + dx0 + x];
                                error += d * d; compared++;
                            }
                        score += compared > 0 ? error / compared * 50 : 0;
                        score += 1e-4 * Math.Sqrt(ox * ox + oy * oy); // nearer wins a tie
                        if (score < rowScore) { rowScore = score; rowX = dx0; rowY = dy0; }
                    }
                    lock (gate)
                        if (rowX >= 0 && (rowScore < bestScore || (rowScore == bestScore && (rowY < bestY || (rowY == bestY && rowX < bestX)))))
                        { bestScore = rowScore; bestX = rowX; bestY = rowY; }
                });
                if (bestX < 0) continue;
                for (int y = 0; y < Block; y++)
                    for (int x = 0; x < Block; x++)
                    {
                        int target = (by + y) * w + bx + x;
                        if (state[target] == 1 || !wanted[target]) continue; // never into ground that was not bare in 1946
                        float donor = variation[(bestY + y) * w + bestX + x];
                        if (state[target] == 2)
                        {
                            // Already copied by the previous block: blend across the overlap.
                            float t = Math.Min(Math.Min(x, y) + 1, Overlap) / (float)(Overlap + 1);
                            variation[target] = variation[target] * (1 - t) + donor * t;
                        }
                        else
                        {
                            variation[target] = donor;
                            state[target] = 2;
                            copied++;
                        }
                    }
            }
        return copied;
    }

    // ---- Lookups for the baker ----
    // Where areas overlap, each counts by its share of their summed fade weights, and the whole by
    // that sum up to 1. Two crossing fades add to 1, so one area hands over to the next without a dip,
    // and a lone area is unchanged.

    public float Weight(double latitude, double longitude)
    {
        float weight = 0;
        foreach (var area in _areas) weight = Math.Max(weight, area.Weight(latitude, longitude));
        return weight;
    }

    // The factor that turns each area's fade weight into its share here (0 where none covers).
    private float Scale(double latitude, double longitude)
    {
        float sum = 0;
        foreach (var area in _areas)
        {
            float w = area.Weight(latitude, longitude);
            sum += w;
        }
        return sum > 0 ? Math.Min(1, sum) / sum : 0;
    }

    // Bilinear lookup in an area's colour grid (stride values per cell).
    private static float CellValue(Area area, float[] v, int stride, int offset, double latitude, double longitude)
    {
        double x = (longitude + 180) * CellsPerDegree - area.West - 0.5;
        double y = (90 - latitude) * CellsPerDegree - area.North - 0.5;
        int ix = Math.Clamp((int)Math.Floor(x), 0, area.Width - 2), iy = Math.Clamp((int)Math.Floor(y), 0, area.Height - 2);
        float fx = (float)Math.Clamp(x - ix, 0, 1), fy = (float)Math.Clamp(y - iy, 0, 1);
        int at = iy * area.Width + ix;
        float top = v[at * stride + offset] * (1 - fx) + v[(at + 1) * stride + offset] * fx;
        float bottom = v[(at + area.Width) * stride + offset] * (1 - fx) + v[(at + area.Width + 1) * stride + offset] * fx;
        return top * (1 - fy) + bottom * fy;
    }

    /// <summary>
    /// The measured colour of a class here, blended over the base colour by the areas' fade and by how
    /// near a measurement of that class was. Classes that are not measured keep the base colour.
    /// </summary>
    public (float R, float G, float B) ClassColour(int cover, (float R, float G, float B) palette, double latitude, double longitude)
    {
        int k = ClassIndex[cover];
        if (k < 0) return palette;
        float r = palette.R, g = palette.G, b = palette.B;
        float scale = Scale(latitude, longitude);
        if (scale > 0) foreach (var area in _areas)
        {
            float weight = area.Weight(latitude, longitude) * scale;
            if (weight <= 0 || area.Colours[k] == null) continue;
            float t = weight * CellValue(area, area.Known[k], 1, 0, latitude, longitude);
            r += t * (CellValue(area, area.Colours[k], 3, 0, latitude, longitude) - palette.R);
            g += t * (CellValue(area, area.Colours[k], 3, 1, latitude, longitude) - palette.G);
            b += t * (CellValue(area, area.Colours[k], 3, 2, latitude, longitude) - palette.B);
        }
        return (r, g, b);
    }

    /// <summary>How sure the measured colour is here, by the share of each measured class (0 to 1).</summary>
    public float ColourConfidence(double latitude, double longitude)
    {
        float value = 0;
        float scale = Scale(latitude, longitude);
        if (scale > 0) foreach (var area in _areas)
            value += area.Weight(latitude, longitude) * scale * CellValue(area, area.ColourConfidence, 1, 0, latitude, longitude);
        return Math.Clamp(value, 0, 1);
    }

    /// <summary>The share of the ground here that has measured or copied brightness detail (0 to 1).</summary>
    public float DetailCoverage(double latitude, double longitude)
    {
        float value = 0;
        float scale = Scale(latitude, longitude);
        if (scale > 0) foreach (var area in _areas)
            value += area.Weight(latitude, longitude) * scale * CellValue(area, area.DetailCoverage, 1, 0, latitude, longitude);
        return Math.Clamp(value, 0, 1);
    }

    public float Multiplier(double latitude, double longitude)
    {
        float value = 0;
        float scale = Scale(latitude, longitude);
        if (scale > 0) foreach (var area in _areas)
        {
            float weight = area.Weight(latitude, longitude) * scale;
            if (weight <= 0) continue;
            double x = (longitude + 180) * DetailPerDegree - area.DWest - 0.5;
            double y = (90 - latitude) * DetailPerDegree - area.DNorth - 0.5;
            int ix = Math.Clamp((int)Math.Floor(x), 0, area.DWidth - 2), iy = Math.Clamp((int)Math.Floor(y), 0, area.DHeight - 2);
            float fx = (float)Math.Clamp(x - ix, 0, 1), fy = (float)Math.Clamp(y - iy, 0, 1);
            var v = area.Variation;
            int at = iy * area.DWidth + ix;
            float top = v[at] * (1 - fx) + v[at + 1] * fx;
            float bottom = v[at + area.DWidth] * (1 - fx) + v[at + area.DWidth + 1] * fx;
            value += weight * (top * (1 - fy) + bottom * fy);
        }
        return 1 + value;
    }

    // ---- Pictures for checking ----

    private static void SaveColour(string path, float[] rgb, int w, int h)
    {
        var canvas = new Canvas(w, h, (0, 0, 0));
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 3;
                canvas.Set(x, y, (ColourTable.LinearToSrgb(rgb[i]), ColourTable.LinearToSrgb(rgb[i + 1]), ColourTable.LinearToSrgb(rgb[i + 2])));
            }
        canvas.SavePng(path);
    }

    private static void SaveDetail(string path, Area area)
    {
        // Every fourth sample: grey for measured detail, tinted blue where it was copied, black where none.
        int step = 4, w = area.DWidth / step, h = area.DHeight / step;
        var canvas = new Canvas(w, h, (0, 0, 0));
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = (y * step) * area.DWidth + x * step;
                byte grey = (byte)Math.Clamp(128 + area.Variation[i] * 400, 0, 255);
                canvas.Set(x, y, area.DetailState[i] switch
                {
                    1 => (grey, grey, grey),
                    2 => ((byte)(grey * 0.7), (byte)(grey * 0.8), (byte)Math.Min(255, grey * 1.2 + 30)),
                    _ => ((byte)0, (byte)0, (byte)0),
                });
            }
        canvas.SavePng(path);
    }
}
