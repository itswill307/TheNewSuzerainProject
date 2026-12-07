using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Tns.Core.Terrain;

namespace Tns.Tools.Terrain;

/// <summary>
/// Finds the seams between Blue Marble's satellite passes over a box without any tracing by hand,
/// and evens them out as the picture is read (SeamEvenedPicture), for the automatic colour.
///
/// A seam is a straight step in brightness that runs for hundreds of kilometres at the slant of
/// the satellite's track, with the same side lighter all along. Real ground rarely does that: a
/// river, a dune field or the edge of a plateau wanders, changes side or stops. The search is the
/// one of terrain seam --scan, made for any class of ground: in bands of latitude one degree tall
/// it tries every straight line at a range of slants and keeps those across which ground of one
/// class (today's land cover) is steadily lighter on one side; hits that line up from band to band
/// for three bands or more (about 330 km) are a seam. Each seam is then followed row by row to the
/// pixel, since a correction even a kilometre off the true line would draw a new line.
/// </summary>
internal static class SeamEvening
{
    public sealed class Seam
    {
        public int Kind;
        /// <summary>Points every RowsPerPoint picture rows, north to south: latitude, longitude, and the step (log light, east minus west).</summary>
        public double[] Lat, Lon, Step;
        public double North => Lat[0];
        public double South => Lat[^1];
        public double MeanStep => Step.Average();
        public double Km => (North - South) * 111.2;
        /// <summary>Median height east of the line minus west of it, in metres, and the share of points on that side.</summary>
        public double Rise, RiseAgree;
        /// <summary>Mean height difference across the line regardless of side, in metres: high in mountains.</summary>
        public double Relief;
        /// <summary>False when the step follows the heights, so it is real ground and left alone.</summary>
        public bool Kept = true;
    }

    // A step whose ground is higher on the same side for most of its length is an escarpment,
    // a range front or a valley side: ETOPO shows it too, so it is real and kept.
    private const double RiseMetres = 60;
    private const double RiseAgreeShare = 0.7;
    // In mountains the light changes with slopes, shadow, snow and plant cover, so a straight line
    // through rugged ground is not trusted as a seam either.
    private const double ReliefMetres = 150;
    private static readonly double[] RiseKm = { 3, 6, 9, 12, 15, 18, 21, 24 };

    private const int Rows = 4;            // picture rows averaged per step measurement
    private const double BandDeg = 1.0;     // height of a search band
    private const double MinStep = 0.03;    // about 3% lighter
    private const double MinAgree = 0.7;    // share of rows in a band lighter on the same side
    private const int MinBands = 3;         // about 330 km
    private const double ChunkDeg = 15;     // the box is searched in strips of longitude this wide
    private const double OverlapDeg = 1;

    /// <summary>Seams of the given classes within the boxes (west, south, east, north), duplicates removed.</summary>
    public static List<Seam> Find(IWorldPicture picture, LandCover cover, IEnumerable<double[]> boxes, int[] kinds,
        Func<double, double, float?> height = null)
    {
        var all = new List<Seam>();
        foreach (var box in boxes)
            for (double west = box[0]; west < box[2] - 1e-9; west += ChunkDeg)
            {
                double east = Math.Min(box[2], west + ChunkDeg + OverlapDeg);
                all.AddRange(FindIn(picture, cover, new[] { Math.Max(-180, west - OverlapDeg), box[1], east, box[3] }, kinds));
            }
        // The same seam found twice (another class, an overlapping strip or box): keep the strongest.
        var kept = new List<Seam>();
        foreach (var s in all.OrderByDescending(s => Math.Abs(s.MeanStep) * s.Km))
            if (!kept.Any(k => SameLine(k, s))) kept.Add(s);
        if (height != null)
            System.Threading.Tasks.Parallel.ForEach(kept, s => MeasureRise(s, height));
        return kept;
    }

    /// <summary>Sets Rise, RiseAgree and Kept from the heights 3 to 24 km either side of the line.</summary>
    private static void MeasureRise(Seam s, Func<double, double, float?> height)
    {
        var rises = new List<double>();
        for (int i = 0; i < s.Lat.Length; i += 3)
        {
            double perKm = 1.0 / (111.2 * Math.Cos(s.Lat[i] * Math.PI / 180.0));
            double east = 0, west = 0;
            int n = 0;
            foreach (double km in RiseKm)
            {
                float? e = height(s.Lon[i] + km * perKm, s.Lat[i]), w = height(s.Lon[i] - km * perKm, s.Lat[i]);
                if (e == null || w == null) continue;
                east += e.Value; west += w.Value; n++;
            }
            if (n > 0) rises.Add((east - west) / n);
        }
        if (rises.Count == 0) return;
        rises.Sort();
        s.Rise = rises[rises.Count / 2];
        s.RiseAgree = rises.Count(r => Math.Sign(r) == Math.Sign(s.Rise)) / (double)rises.Count;
        s.Relief = rises.Average(Math.Abs);
        s.Kept = !(Math.Abs(s.Rise) >= RiseMetres && s.RiseAgree >= RiseAgreeShare) && s.Relief < ReliefMetres;
    }

    private static bool SameLine(Seam a, Seam b)
    {
        double north = Math.Min(a.North, b.North), south = Math.Max(a.South, b.South);
        if (north - south < 0.25) return false;
        int close = 0, compared = 0;
        for (double lat = south; lat <= north; lat += 0.1)
        {
            compared++;
            if (Math.Abs(LonAt(a, lat) - LonAt(b, lat)) < 0.1) close++;
        }
        return close * 2 >= compared;
    }

    private static double LonAt(Seam s, double lat)
    {
        double t = (s.North - lat) / (s.North - s.South) * (s.Lat.Length - 1);
        int i = Math.Clamp((int)Math.Floor(t), 0, s.Lat.Length - 2);
        double f = t - i;
        return s.Lon[i] + (s.Lon[i + 1] - s.Lon[i]) * f;
    }

    private static List<Seam> FindIn(IWorldPicture picture, LandCover cover, double[] box, int[] kinds)
    {
        double per = picture.PerDegree, ratio = cover.PixelsPerDegree / per;
        long x0 = (long)Math.Floor((box[0] + 180) * per), y0 = (long)Math.Floor((90 - box[3]) * per);
        int w = (int)Math.Round((box[2] - box[0]) * per), h = (int)Math.Round((box[3] - box[1]) * per);
        var light = new float[w * h];
        var kind = new byte[w * h];
        long cx0 = (long)Math.Floor((x0 + 0.5) * ratio);
        int cw = (int)Math.Ceiling(w * ratio) + 2;
        System.Threading.Tasks.Parallel.For(0, h, () => new byte[cw], (y, _, row) =>
        {
            cover.Read(cx0, (long)Math.Floor((y0 + y + 0.5) * ratio), cw, 1, row);
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                kind[i] = row[Math.Clamp((int)((long)Math.Floor((x0 + x + 0.5) * ratio) - cx0), 0, cw - 1)];
                light[i] = float.NaN;
                if (!picture.TryGet(x0 + x, y0 + y, out byte r, out byte g, out byte b) || r + g + b == 0) continue;
                light[i] = MathF.Log(ColourTable.SrgbToLinear[r] * 0.3f + ColourTable.SrgbToLinear[g] * 0.6f + ColourTable.SrgbToLinear[b] * 0.1f);
            }
            return row;
        }, _ => { });

        var seams = new List<Seam>();
        int hr = h / Rows;
        foreach (int k in kinds)
        {
            var step = Steps(light, kind, (byte)k, w, h);
            foreach (var chain in Chains(step, w, hr, per))
            {
                var seam = Trace(chain, step, w, hr, per, x0, y0);
                if (seam != null) { seam.Kind = k; seams.Add(seam); }
            }
        }
        return seams;
    }

    // The step across each pixel along its row: ground of the class 2 to 13 pixels east minus 2 to
    // 13 west (mean log light), over Rows rows. NaN where either side has too little of the class.
    private static float[] Steps(float[] light, byte[] kind, byte k, int w, int h)
    {
        int hr = h / Rows;
        var step = new float[w * hr];
        System.Threading.Tasks.Parallel.For(0, hr, yr =>
        {
            var sum = new double[w + 1];
            var cnt = new int[w + 1];
            for (int x = 0; x < w; x++)
            {
                double s = 0; int c = 0;
                for (int dy = 0; dy < Rows; dy++)
                {
                    int i = (yr * Rows + dy) * w + x;
                    if (kind[i] == k && !float.IsNaN(light[i])) { s += light[i]; c++; }
                }
                sum[x + 1] = sum[x] + s;
                cnt[x + 1] = cnt[x] + c;
            }
            for (int x = 0; x < w; x++)
            {
                step[yr * w + x] = float.NaN;
                if (x < 13 || x + 14 > w) continue;
                int nr = cnt[x + 14] - cnt[x + 2], nl = cnt[x - 1] - cnt[x - 12];
                if (nr < 16 || nl < 16) continue;
                step[yr * w + x] = (float)((sum[x + 14] - sum[x + 2]) / nr - (sum[x - 1] - sum[x - 12]) / nl);
            }
        });
        return step;
    }

    private readonly record struct Hit(int Band, int B0, int B1, double Mid, int X, double Tilt, double Step);

    // Straight steps in each band, joined from band to band (the bottom of one meets the top of the
    // next within about 7 km, lighter on the same side, at much the same slant).
    private static List<List<Hit>> Chains(float[] step, int w, int hr, double per)
    {
        int bandRows = (int)Math.Round(BandDeg * per / Rows);
        var tilts = new List<double>();
        for (double t = -0.5; t <= 0.5001; t += 0.025) tilts.Add(t);
        var hits = new List<Hit>();
        for (int b0 = 0; b0 + bandRows / 2 <= hr; b0 += bandRows)
        {
            int b1 = Math.Min(hr, b0 + bandRows);
            double mid = (b0 + b1) / 2.0;
            var best = new (double Score, double Step, double Agree, double Tilt)[w];
            System.Threading.Tasks.Parallel.For(0, w, () => new List<double>(b1 - b0), (xc, _, values) =>
            {
                var top = (0.0, 0.0, 0.0, 0.0);
                foreach (double t in tilts)
                {
                    values.Clear();
                    for (int yr = b0; yr < b1; yr++)
                    {
                        int x = (int)Math.Round(xc + t * (yr - mid) * Rows);
                        if (x < 0 || x >= w) continue;
                        float v = step[yr * w + x];
                        if (!float.IsNaN(v)) values.Add(v);
                    }
                    if (values.Count < (b1 - b0) / 3) continue;
                    values.Sort();
                    double median = values[values.Count / 2];
                    double agree = values.Count(v => Math.Sign(v) == Math.Sign(median)) / (double)values.Count;
                    double score = Math.Abs(median) * (2 * agree - 1);
                    if (score > top.Item1) top = (score, median, agree, t);
                }
                best[xc] = top;
                return values;
            }, _ => { });
            for (int xc = 0; xc < w; xc++)
            {
                var b = best[xc];
                if (Math.Abs(b.Step) < MinStep || b.Agree < MinAgree) continue;
                bool peak = true;
                for (int o = -20; o <= 20 && peak; o++)
                    if (o != 0 && xc + o >= 0 && xc + o < w && best[xc + o].Score > b.Score) peak = false;
                if (peak) hits.Add(new Hit(b0 / bandRows, b0, b1, mid, xc, b.Tilt, b.Step));
            }
        }

        double XAt(Hit hit, double yr) => hit.X + hit.Tilt * (yr - hit.Mid) * Rows;
        var next = new int[hits.Count];
        var hasPrev = new bool[hits.Count];
        Array.Fill(next, -1);
        for (int i = 0; i < hits.Count; i++)
        {
            double bestGap = 0.065 * per;
            for (int j = 0; j < hits.Count; j++)
            {
                Hit a = hits[i], c = hits[j];
                if (c.Band != a.Band + 1 || Math.Sign(c.Step) != Math.Sign(a.Step) || Math.Abs(c.Tilt - a.Tilt) > 0.2 || hasPrev[j]) continue;
                double gap = Math.Abs(XAt(c, c.B0) - XAt(a, a.B1));
                if (gap >= bestGap) continue;
                bestGap = gap;
                next[i] = j;
            }
            if (next[i] >= 0) hasPrev[next[i]] = true;
        }
        var chains = new List<List<Hit>>();
        for (int i = 0; i < hits.Count; i++)
        {
            if (hasPrev[i]) continue;
            var chain = new List<Hit>();
            for (int c = i; c >= 0; c = next[c]) chain.Add(hits[c]);
            if (chain.Count >= MinBands) chains.Add(chain);
        }
        return chains;
    }

    // Follows a chain row by row: in each group of Rows rows, the pixel near the chain's line where
    // the step is strongest on the chain's side, then a running median over about 15 km so a dune or
    // a wadi beside the seam cannot pull the line off it. The step comes from each band, steadied by
    // its neighbours.
    private static Seam Trace(List<Hit> chain, float[] step, int w, int hr, double per, long x0, long y0)
    {
        int first = chain[0].B0, last = chain[^1].B1;
        int n = last - first;
        if (n < 8) return null;
        int sign = Math.Sign(chain.Sum(c => c.Step));
        var predicted = new double[n];
        var bandOf = new int[n];
        for (int i = 0; i < n; i++)
        {
            int yr = first + i;
            int b = chain.FindIndex(c => yr >= c.B0 && yr < c.B1);
            bandOf[i] = Math.Max(0, b);
            var hit = chain[bandOf[i]];
            predicted[i] = hit.X + hit.Tilt * (yr - hit.Mid) * Rows;
        }
        var found = new double[n];
        for (int i = 0; i < n; i++)
        {
            int yr = first + i, centre = (int)Math.Round(predicted[i]);
            double bestValue = 0; int bestX = centre;
            for (int x = Math.Max(0, centre - 12); x <= Math.Min(w - 1, centre + 12); x++)
            {
                float v = step[yr * w + x];
                if (!float.IsNaN(v) && v * sign > bestValue) { bestValue = v * sign; bestX = x; }
            }
            found[i] = bestX;
        }
        const int Half = 7;
        var line = new double[n];
        var window = new List<double>(2 * Half + 1);
        for (int i = 0; i < n; i++)
        {
            window.Clear();
            for (int j = Math.Max(0, i - Half); j <= Math.Min(n - 1, i + Half); j++) window.Add(found[j] - predicted[j]);
            window.Sort();
            line[i] = predicted[i] + Math.Clamp(window[window.Count / 2], -8, 8);
        }
        var bandSteps = chain.Select((c, i) =>
        {
            var near = new List<double> { c.Step };
            if (i > 0) near.Add(chain[i - 1].Step);
            if (i + 1 < chain.Count) near.Add(chain[i + 1].Step);
            near.Sort();
            return near[near.Count / 2];
        }).ToArray();
        var seam = new Seam { Lat = new double[n], Lon = new double[n], Step = new double[n] };
        for (int i = 0; i < n; i++)
        {
            int yr = first + i;
            seam.Lat[i] = 90 - (y0 + (yr + 0.5) * Rows) / per;
            seam.Lon[i] = (x0 + line[i] + 0.5) / per - 180;
            // Between band middles the step changes gradually.
            var hit = chain[bandOf[i]];
            int b = bandOf[i];
            int other = yr < hit.Mid ? b - 1 : b + 1;
            if (other < 0 || other >= chain.Count) { seam.Step[i] = bandSteps[b]; continue; }
            double t = Math.Abs(yr - hit.Mid) / Math.Abs(chain[other].Mid - hit.Mid);
            seam.Step[i] = bandSteps[b] + (bandSteps[other] - bandSteps[b]) * t;
        }
        return seam;
    }

    public static void Save(string path, IEnumerable<Seam> seams)
    {
        string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        File.WriteAllLines(path, new[] { "class,km,east_side_percent,rise_m,rise_agree,relief_m,evened,north,south,line" }.Concat(seams.Select(s =>
            $"{Cover.Names[s.Kind]},{s.Km:0},{F((Math.Exp(s.MeanStep) - 1) * 100)},{s.Rise:0},{F(s.RiseAgree)},{s.Relief:0},{(s.Kept ? "yes" : "no")},{F(s.North)},{F(s.South)}," +
            string.Join(";", Enumerable.Range(0, s.Lat.Length).Where(i => i % 15 == 0 || i == s.Lat.Length - 1).Select(i => $"{F(s.Lon[i])} {F(s.Lat[i])}")))));
    }
}

/// <summary>
/// A picture with the seams evened out: across each seam, half the step is taken from the lighter
/// side and given to the darker side, fading to nothing about TaperKm away on each side and over
/// half a degree beyond the seam's ends. The step at the seam goes; the difference in tone between
/// the two passes becomes a gentle slope about 100 km wide, too gradual to see. Pixels away from
/// every seam are returned unchanged.
/// </summary>
internal sealed class SeamEvenedPicture : IWorldPicture
{
    public const double TaperKm = 50;
    private const double EndFadeDeg = 0.5;
    private readonly IWorldPicture _inner;
    private readonly List<SeamEvening.Seam> _seams;
    private readonly Dictionary<int, int[]> _byDegree = new(); // floor(latitude) -> seams near it

    public double PerDegree => _inner.PerDegree;

    public SeamEvenedPicture(IWorldPicture inner, List<SeamEvening.Seam> seams)
    {
        _inner = inner;
        _seams = seams;
        var lists = new Dictionary<int, List<int>>();
        for (int s = 0; s < seams.Count; s++)
            for (int lat = (int)Math.Floor(seams[s].South - EndFadeDeg); lat <= (int)Math.Floor(seams[s].North + EndFadeDeg); lat++)
            {
                if (!lists.TryGetValue(lat, out var list)) lists[lat] = list = new List<int>();
                list.Add(s);
            }
        foreach (var (lat, list) in lists) _byDegree[lat] = list.ToArray();
    }

    private const int Corridor = 4; // pixels either side of the traced line (about 2 km) where the step may lie
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(int Seam, long Row), RowCorrection> _rows = new();

    /// <summary>
    /// One seam's correction in one picture row (log light): Change for the pixels of the corridor
    /// from Start; Half west of it (lightening or darkening the west side), minus Half east of it.
    /// </summary>
    private sealed record RowCorrection(long Start, float[] Change, double Half);

    // A seam is ragged at the pixel scale, so the step is taken away where the row's light actually
    // jumps: within a few pixels of the traced line, the largest jumps on the seam's side are removed
    // until the seam's step is used up. A fixed straight cut a pixel off the true edge would leave a
    // thin bright or dark line.
    private RowCorrection RowFix(int s, long y, double seamX, double step)
    {
        return _rows.GetOrAdd((s, y), _ =>
        {
            long start = (long)Math.Round(seamX) - Corridor - 1;
            int n = 2 * Corridor + 3;
            var light = new double[n];
            var table = ColourTable.SrgbToLinear;
            for (int i = 0; i < n; i++)
                light[i] = _inner.TryGet(start + i, y, out byte r, out byte g, out byte b)
                    ? Math.Log(Math.Max(1e-4, table[r] * 0.3 + table[g] * 0.6 + table[b] * 0.1)) : double.NaN;
            int sign = Math.Sign(step);
            var jump = new double[n - 1];
            for (int j = 0; j < n - 1; j++)
                jump[j] = double.IsNaN(light[j]) || double.IsNaN(light[j + 1]) ? 0 : Math.Max(0, sign * (light[j + 1] - light[j]));
            var removed = new double[n - 1];
            double left = Math.Abs(step);
            foreach (int j in Enumerable.Range(0, n - 1).OrderByDescending(j => jump[j]))
            {
                if (left <= 0 || jump[j] <= 0) break;
                removed[j] = Math.Min(jump[j], left);
                left -= removed[j];
            }
            double total = Math.Abs(step) - left;
            double half = sign * total / 2;
            var change = new float[n];
            double sum = half;
            for (int i = 0; i < n; i++)
            {
                change[i] = (float)sum;
                if (i < n - 1) sum -= sign * removed[i];
            }
            return new RowCorrection(start, change, half);
        });
    }

    public bool TryGet(long x, long y, out byte r, out byte g, out byte b)
    {
        if (!_inner.TryGet(x, y, out r, out g, out b)) return false;
        double lat = 90 - (y + 0.5) / PerDegree, lon = (x + 0.5) / PerDegree - 180;
        if (!_byDegree.TryGetValue((int)Math.Floor(lat), out var near)) return true;
        double kmPerLon = 111.2 * Math.Cos(lat * Math.PI / 180);
        double change = 0;
        foreach (int s in near)
        {
            var seam = _seams[s];
            // Where along the seam, and the seam's longitude there (straight on past its ends).
            double fade = 1;
            int n = seam.Lat.Length;
            double t = (seam.North - lat) / (seam.North - seam.South) * (n - 1);
            double seamLon, step;
            if (t < 0 || t > n - 1)
            {
                bool north = t < 0;
                double beyond = north ? lat - seam.North : seam.South - lat;
                if (beyond > EndFadeDeg) continue;
                fade = 1 - beyond / EndFadeDeg;
                int a = north ? 0 : n - 1, c = north ? Math.Min(n - 1, 30) : Math.Max(0, n - 31);
                double slope = (seam.Lon[c] - seam.Lon[a]) / (seam.Lat[c] - seam.Lat[a]);
                seamLon = seam.Lon[a] + slope * (lat - seam.Lat[a]);
                step = seam.Step[a];
            }
            else
            {
                int i = Math.Min((int)Math.Floor(t), n - 2);
                double f = t - i;
                seamLon = seam.Lon[i] + (seam.Lon[i + 1] - seam.Lon[i]) * f;
                step = seam.Step[i] + (seam.Step[i + 1] - seam.Step[i]) * f;
            }
            double d = (lon - seamLon) * kmPerLon;
            if (Math.Abs(d) >= TaperKm) continue;
            double seamX = (seamLon + 180) * PerDegree - 0.5;
            var fix = RowFix(s, y, seamX, step);
            int at = (int)(x - fix.Start);
            if (at >= 0 && at < fix.Change.Length) change += fix.Change[at] * fade;
            else change += fix.Half * (at < 0 ? 1 : -1) * (1 - Math.Abs(d) / TaperKm) * fade;
        }
        if (change == 0) return true;
        float k = (float)Math.Exp(change);
        var table = ColourTable.SrgbToLinear;
        r = ColourTable.LinearToSrgb(table[r] * k);
        g = ColourTable.LinearToSrgb(table[g] * k);
        b = ColourTable.LinearToSrgb(table[b] * k);
        return true;
    }
}
