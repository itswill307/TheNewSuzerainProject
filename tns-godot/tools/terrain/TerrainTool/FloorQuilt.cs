using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Tns.Tools.Terrain;

/// <summary>Somewhere a block of the world's land cover can be read from, in Cover's kinds (x from 180 W, y from 90 N).</summary>
public interface ICoverReader
{
    void Read(long x0, long y0, int width, int height, byte[] classes);
}

/// <summary>
/// Where each copied patch of a drained floor came from, so the colour detail can be copied from
/// the same place as the land cover (DetailBaker). Patches sit on one grid over the whole world,
/// Block land cover pixels a side; for each, the offset in land cover pixels from the patch to
/// the land it copies. Saved as patches.csv beside the edited WorldCover files.
/// </summary>
public sealed class PatchMap
{
    public const string FileName = "patches.csv";

    /// <summary>Land cover pixels along each side of a patch, about 3.6 km at 148 m.</summary>
    public const int Block = 24;

    private readonly Dictionary<(long X, long Y), (int Dx, int Dy)> _offsets = new();

    public int PixelsPerDegree { get; }
    public int Count => _offsets.Count;

    public PatchMap(int pixelsPerDegree) => PixelsPerDegree = pixelsPerDegree;

    /// <summary>Forgets the patches in these land cover squares (column from 180 W, row from 90 S), before they're made again.</summary>
    public int RemoveIn(HashSet<(int Column, int Row)> squares)
    {
        int size = PixelsPerDegree * LandCover.FileSpanDeg;
        long worldHeight = 180L * PixelsPerDegree;
        var gone = _offsets.Keys.Where(k =>
        {
            long x = k.X * Block, y = k.Y * Block;
            return squares.Contains(((int)(x / size), (int)((worldHeight - 1 - y) / size)));
        }).ToList();
        foreach (var key in gone) _offsets.Remove(key);
        return gone.Count;
    }

    /// <summary>Takes another map's patches in these land cover squares, in place of its own there.</summary>
    public void ReplaceIn(PatchMap from, HashSet<(int Column, int Row)> squares)
    {
        RemoveIn(squares);
        int size = PixelsPerDegree * LandCover.FileSpanDeg;
        long worldHeight = 180L * PixelsPerDegree;
        foreach (var (key, offset) in from._offsets)
        {
            long x = key.X * Block, y = key.Y * Block;
            if (squares.Contains(((int)(x / size), (int)((worldHeight - 1 - y) / size)))) _offsets[key] = offset;
        }
    }

    public void Set(long blockX, long blockY, int dx, int dy)
    {
        lock (_offsets) _offsets[(blockX, blockY)] = (dx, dy);
    }

    /// <summary>The offset of the copy covering a world land cover pixel (x from 180 W, y from 90 N), if any.</summary>
    public bool TryGet(double worldX, double worldY, out int dx, out int dy)
    {
        bool found = _offsets.TryGetValue(((long)Math.Floor(worldX / Block), (long)Math.Floor(worldY / Block)), out var offset);
        (dx, dy) = offset;
        return found;
    }

    /// <summary>Share of a patch's width either side of its edge over which it blends into the next.</summary>
    private const double Feather = 0.2;

    /// <summary>
    /// The copies that the land at a world land cover pixel takes its colour detail from, with
    /// weights adding to 1: its own patch's, blended with its neighbours' near a join, so the
    /// detail of two copies from differently lit places does not meet along a straight edge.
    /// Returns how many there are, up to 4, in <paramref name="into"/>; 0 if the pixel is in no patch.
    /// </summary>
    public int Donors(double worldX, double worldY, (long Bx, long By, int Dx, int Dy, float Weight)[] into)
    {
        // Measured from patch centres, a join lies halfway between two of them.
        double gx = worldX / Block - 0.5, gy = worldY / Block - 0.5;
        long ix = (long)Math.Floor(gx), iy = (long)Math.Floor(gy);
        float tx = Ramp(gx - ix), ty = Ramp(gy - iy);
        int count = 0;
        float total = 0;
        for (int j = 0; j <= 1; j++)
        {
            for (int i = 0; i <= 1; i++)
            {
                float weight = (i == 0 ? 1 - tx : tx) * (j == 0 ? 1 - ty : ty);
                if (weight <= 0 || !_offsets.TryGetValue((ix + i, iy + j), out var offset)) continue;
                into[count++] = (ix + i, iy + j, offset.Dx, offset.Dy, weight);
                total += weight;
            }
        }

        for (int k = 0; k < count; k++) into[k].Weight /= total;
        return count;
    }

    /// <summary>0 well inside the first patch, 1 well inside the second, blending across the join at 0.5.</summary>
    private static float Ramp(double f)
    {
        double t = Math.Clamp((f - (0.5 - Feather)) / (2 * Feather), 0, 1);
        return (float)(t * t * (3 - 2 * t));
    }

    public void Save(string path)
    {
        using var writer = new StreamWriter(path);
        writer.WriteLine($"# Copied patches of drained ground (terrain era). Patches are {Block} land cover pixels a side at {PixelsPerDegree} pixels per degree;");
        writer.WriteLine("# block_x and block_y count patches from 180 W and 90 N, dx and dy are land cover pixels to the land copied.");
        writer.WriteLine("block_x,block_y,dx,dy");
        foreach (var ((x, y), (dx, dy)) in _offsets.OrderBy(p => p.Key.Y).ThenBy(p => p.Key.X)) writer.WriteLine($"{x},{y},{dx},{dy}");
    }

    public static PatchMap Load(string path, int pixelsPerDegree)
    {
        var map = new PatchMap(pixelsPerDegree);
        foreach (string line in File.ReadLines(path))
        {
            if (line.Length == 0 || line[0] == '#' || line.StartsWith("block_x", StringComparison.Ordinal)) continue;
            string[] parts = line.Split(',');
            map.Set(long.Parse(parts[0], CultureInfo.InvariantCulture), long.Parse(parts[1], CultureInfo.InvariantCulture),
                int.Parse(parts[2], CultureInfo.InvariantCulture), int.Parse(parts[3], CultureInfo.InvariantCulture));
        }

        return map;
    }
}

/// <summary>
/// Fills a drained reservoir floor with real land copied from round it, in overlapping square
/// patches (image quilting, after Efros and Freeman 2001). Each patch is chosen, out of a few
/// hundred places tried, as the one whose kinds of ground best match what is already beside it:
/// patches laid before it, and the real land along the old shore. Where it overlaps a patch laid
/// before, the join runs along the line where the two disagree least. Copied land has the same
/// fine character as the land round it, which made-up patterns did not: they read as too smooth.
/// </summary>
public static class FloorQuilt
{
    /// <summary>Overlap between neighbouring patches, in pixels.</summary>
    private const int Overlap = 8;

    /// <summary>How far round the box land may be copied from, in pixels (40 km at 148 m).</summary>
    private const int DonorMargin = 270;

    /// <summary>Places tried for each patch, and the spacing of the places it may copy from.</summary>
    private const int Tries = 250;
    private const int DonorStep = 3;

    /// <summary>Most water and town a place copied from may hold: not a lake or a town copied into a valley.</summary>
    private const double MaxDonorWater = 0.01, MaxDonorBuilt = 0.05;

    /// <summary>Mismatched pixels a km of distance is worth when choosing: nearer land is a little preferred.</summary>
    private const double DistancePerKm = 1.0;

    /// <summary>How much a patch's mix differing from the country's costs (matchMix), per pixel of patch per unit of difference.</summary>
    private const double MixWeight = 0.3;

    /// <summary>Pixels to a side of the cells a place's mix is counted on.</summary>
    private const int MixCell = 4;

    /// <summary>
    /// The kinds of ground for the floor (region minus channel) in box coordinates, or null if
    /// there is no land to copy. Records each patch's offset in <paramref name="patches"/>.
    /// </summary>
    public static byte[] Fill(ICoverReader working, long x0, long y0, int width, int height, bool[] region, bool[] channel, PatchMap patches, int tries = Tries,
        double maxDonorCrop = 1.0, double maxDonorGrass = 1.0, double maxDonorBuilt = MaxDonorBuilt, bool matchMix = false, bool ownBlocksOnly = false)
    {
        var setup = Profile.Time("quilt: setup");
        int m = DonorMargin, size = PatchMap.Block + Overlap;
        long bigX0 = x0 - m, bigY0 = y0 - m;
        int w = width + 2 * m, h = height + 2 * m;
        var kinds = new byte[w * h];
        working.Read(bigX0, bigY0, w, h, kinds);

        var inRegion = new bool[w * h];
        var target = new bool[w * h];
        int tx0 = int.MaxValue, ty0 = int.MaxValue, tx1 = -1, ty1 = -1;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int i = y * width + x;
                if (!region[i]) continue;
                int at = (y + m) * w + x + m;
                inRegion[at] = true;
                if (channel[i]) continue;
                target[at] = true;
                tx0 = Math.Min(tx0, x + m);
                ty0 = Math.Min(ty0, y + m);
                tx1 = Math.Max(tx1, x + m);
                ty1 = Math.Max(ty1, y + m);
            }
        }

        if (tx1 < 0) return null;

        // Places land may be copied from: a whole patch of real land, outside the reservoir, with
        // next to no water or town in it.
        int[] blocked = IntegralBlocked(w, h, inRegion, kinds);
        int[] water = IntegralOf(w, h, kinds, Cover.Water);
        int[] built = IntegralOf(w, h, kinds, Cover.Built);
        // For farmland turned back to wild land: copy only from land with little farmland (and
        // for pasture, little grassland) on it.
        int[] crop = maxDonorCrop < 1.0 ? IntegralOf(w, h, kinds, Cover.Crop) : null;
        int[] grass = maxDonorGrass < 1.0 ? IntegralOf(w, h, kinds, Cover.Grass) : null;
        int area = size * size;
        var donors = new List<(int X, int Y)>();
        for (int y = 0; y + size <= h; y += DonorStep)
        {
            for (int x = 0; x + size <= w; x += DonorStep)
            {
                if (Sum(blocked, w, x, y, size) == 0 && Sum(water, w, x, y, size) <= MaxDonorWater * area
                    && Sum(built, w, x, y, size) <= maxDonorBuilt * area
                    && (crop == null || Sum(crop, w, x, y, size) <= maxDonorCrop * area)
                    && (grass == null || Sum(grass, w, x, y, size) <= maxDonorGrass * area))
                {
                    donors.Add((x, y));
                }
            }
        }

        if (donors.Count == 0) return null;

        // The usual mix of the country round (not town or water): a patch whose mix differs from
        // it costs more, so a town's gaps fill with the farmland, woods and grass of the country
        // round it in about the same shares. Without it, the first patch laid in a big gap set the
        // kind for the whole gap: round Beijing 70% of the old suburbs became forest.
        double[] mixTarget = null;
        int[][] kindSums = new int[Cover.Count][];
        int mixWidth = 0;
        const int mixSpan = (PatchMap.Block + Overlap) / MixCell;
        if (matchMix)
        {
            var counts = new long[Cover.Count];
            long all = 0;
            for (int i = 0; i < w * h; i++)
            {
                byte k = kinds[i];
                if (inRegion[i] || k >= Cover.Count || k is Cover.Built or Cover.Water) continue;
                counts[k]++;
                all++;
            }

            if (all > 0)
            {
                mixTarget = counts.Select(c => c / (double)all).ToArray();
                // Counted on a grid of MixCell-pixel cells: 11 full-size tables, one for each kind, took
                // about 290 MB and most of the setup time of every fill. A place's mix is read from the
                // cells its patch covers, which is close enough for a preference.
                mixWidth = (w + MixCell - 1) / MixCell;
                int mixHeight = (h + MixCell - 1) / MixCell;
                for (int k = 0; k < Cover.Count; k++)
                {
                    if (counts[k] > 0) kindSums[k] = new int[(mixWidth + 1) * (mixHeight + 1)];
                }

                var cellCounts = new int[Cover.Count][];
                for (int k = 0; k < Cover.Count; k++) if (kindSums[k] != null) cellCounts[k] = new int[mixWidth * mixHeight];
                for (int y = 0; y < h; y++)
                {
                    int row = y / MixCell * mixWidth;
                    for (int x = 0; x < w; x++)
                    {
                        byte k = kinds[y * w + x];
                        if (k < Cover.Count && cellCounts[k] != null) cellCounts[k][row + x / MixCell]++;
                    }
                }

                for (int k = 0; k < Cover.Count; k++)
                {
                    if (cellCounts[k] == null) continue;
                    int[] sums = kindSums[k], cells = cellCounts[k];
                    for (int y = 0; y < mixHeight; y++)
                    {
                        int run = 0;
                        for (int x = 0; x < mixWidth; x++)
                        {
                            run += cells[y * mixWidth + x];
                            sums[(y + 1) * (mixWidth + 1) + x + 1] = sums[y * (mixWidth + 1) + x + 1] + run;
                        }
                    }
                }
            }
        }

        setup.Dispose();
        using var search = Profile.Time("quilt: patches");
        var current = (byte[])kinds.Clone();
        var filled = new bool[w * h];
        var random = new Random(unchecked((int)(x0 * 31 + y0)));
        double pixelKm = 111.195 / patches.PixelsPerDegree;
        var constraints = new List<(int I, int J, byte Kind)>();
        var errors = new float[size * size];
        var offsets = new int[size * size];
        var wanted = new byte[size * size];

        long firstBlockX = (long)Math.Floor((bigX0 + tx0) / (double)PatchMap.Block), lastBlockX = (long)Math.Floor((bigX0 + tx1) / (double)PatchMap.Block);
        long firstBlockY = (long)Math.Floor((bigY0 + ty0) / (double)PatchMap.Block), lastBlockY = (long)Math.Floor((bigY0 + ty1) / (double)PatchMap.Block);
        for (long by = firstBlockY; by <= lastBlockY; by++)
        {
            for (long bx = firstBlockX; bx <= lastBlockX; bx++)
            {
                // The patch: this block, and the overlap to the west and north of it.
                int coreX = (int)(bx * PatchMap.Block - bigX0), coreY = (int)(by * PatchMap.Block - bigY0);
                int ox = coreX - Overlap, oy = coreY - Overlap;
                bool any = false;
                for (int j = 0; j < PatchMap.Block && !any; j++)
                {
                    for (int i = 0; i < PatchMap.Block; i++)
                    {
                        int x = coreX + i, y = coreY + j;
                        if (x >= 0 && y >= 0 && x < w && y < h && target[y * w + x])
                        {
                            any = true;
                            break;
                        }
                    }
                }

                if (!any) continue;

                // What it has to fit: patches already laid, and real land.
                constraints.Clear();
                for (int j = 0; j < size; j++)
                {
                    for (int i = 0; i < size; i++)
                    {
                        int x = ox + i, y = oy + j;
                        if (x < 0 || y < 0 || x >= w || y >= h) continue;
                        int at = y * w + x;
                        if (filled[at] || (!inRegion[at] && kinds[at] < Cover.Count && kinds[at] != Cover.Water)) constraints.Add((i, j, current[at]));
                    }
                }

                // Try places at random and keep the best, with a little choice among the nearly
                // best, so the same piece of land is not copied over and over.
                var scored = new List<(double Score, int X, int Y)>(tries);
                int nc = constraints.Count;
                if (offsets.Length < nc)
                {
                    offsets = new int[size * size];
                    wanted = new byte[size * size];
                }

                for (int c = 0; c < nc; c++)
                {
                    offsets[c] = constraints[c].J * w + constraints[c].I;
                    wanted[c] = constraints[c].Kind;
                }

                // A place whose score is already past the best so far by more than the margin a
                // place may be chosen within can never be chosen, as the best only gets lower: it
                // stops being counted there. The same places are chosen as counting them all.
                double runningBest = double.MaxValue;
                for (int t = 0; t < tries; t++)
                {
                    var (sx, sy) = donors[random.Next(donors.Count)];
                    double km = Math.Sqrt((double)(sx - ox) * (sx - ox) + (double)(sy - oy) * (sy - oy)) * pixelKm;
                    double mixCost = 0;
                    if (mixTarget != null)
                    {
                        for (int k = 0; k < Cover.Count; k++)
                        {
                            if (kindSums[k] == null) continue;
                            mixCost += Math.Abs(Sum(kindSums[k], mixWidth, (sx + MixCell / 2) / MixCell, (sy + MixCell / 2) / MixCell, mixSpan) / (double)area - mixTarget[k]);
                        }

                        mixCost *= area * MixWeight;
                    }

                    double limit = runningBest == double.MaxValue ? double.MaxValue : runningBest * 1.1 + 2 + 1e-6 - km - mixCost;
                    int mismatch = 0, origin = sy * w + sx;
                    bool over = false;
                    for (int c = 0; c < nc; c++)
                    {
                        if (kinds[origin + offsets[c]] != wanted[c] && ++mismatch > limit)
                        {
                            over = true;
                            break;
                        }
                    }

                    if (over) continue;
                    double total = mismatch + km * DistancePerKm + mixCost;
                    scored.Add((total, sx, sy));
                    if (total < runningBest) runningBest = total;
                }

                double best = scored.Min(s => s.Score);
                var good = scored.Where(s => s.Score <= best * 1.1 + 2).ToList();
                var (_, dx0, dy0) = good[random.Next(good.Count)];

                // Where it overlaps patches laid before, join along the line of least
                // disagreement: down through the west overlap, across through the north one.
                for (int j = 0; j < size; j++)
                {
                    for (int i = 0; i < size; i++)
                    {
                        int x = ox + i, y = oy + j;
                        bool inside = x >= 0 && y >= 0 && x < w && y < h;
                        errors[j * size + i] = inside && filled[y * w + x] && current[y * w + x] != kinds[(dy0 + j) * w + dx0 + i] ? 1f : 0f;
                    }
                }

                int[] westCut = Cut(errors, size, Overlap, vertical: true);
                int[] northCut = Cut(errors, size, Overlap, vertical: false);
                for (int j = 0; j < size; j++)
                {
                    for (int i = 0; i < size; i++)
                    {
                        int x = ox + i, y = oy + j;
                        if (x < 0 || y < 0 || x >= w || y >= h) continue;
                        int at = y * w + x;
                        if (!target[at]) continue;
                        bool takeNew = !filled[at] || (i >= westCut[j] && j >= northCut[i]);
                        if (!takeNew) continue;
                        current[at] = kinds[(dy0 + j) * w + dx0 + i];
                        filled[at] = true;
                    }
                }

                // Squares filled side by side at once (towns, farmland) both fill the blocks on the
                // edge between them, and whichever finished last used to win, so the list differed a
                // little from run to run. Such a block belongs to the square holding its top-left corner.
                long cornerX = bx * PatchMap.Block, cornerY = by * PatchMap.Block;
                if (!ownBlocksOnly || (cornerX >= x0 && cornerX < x0 + width && cornerY >= y0 && cornerY < y0 + height)) patches.Set(bx, by, dx0 - ox, dy0 - oy);
            }
        }

        var result = new byte[width * height];
        Array.Fill(result, Cover.Unknown);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int at = (y + m) * w + x + m;
                if (target[at]) result[y * width + x] = filled[at] ? current[at] : (byte)Cover.Grass;
            }
        }

        return result;
    }

    /// <summary>
    /// The cheapest line through the overlap band of a patch (vertical: the west band, one column
    /// per row; otherwise the north band, one row per column), by dynamic programming. Pixels
    /// before the line keep what was there.
    /// </summary>
    private static int[] Cut(float[] errors, int size, int band, bool vertical)
    {
        float E(int along, int across) => vertical ? errors[along * size + across] : errors[across * size + along];
        var cost = new float[size, band];
        var from = new int[size, band];
        for (int a = 0; a < size; a++)
        {
            for (int c = 0; c < band; c++)
            {
                float best = 0;
                int pick = c;
                if (a > 0)
                {
                    best = float.MaxValue;
                    for (int d = -1; d <= 1; d++)
                    {
                        int p = c + d;
                        if (p < 0 || p >= band || cost[a - 1, p] >= best) continue;
                        best = cost[a - 1, p];
                        pick = p;
                    }
                }

                cost[a, c] = best + E(a, c);
                from[a, c] = pick;
            }
        }

        var line = new int[size];
        int end = 0;
        for (int c = 1; c < band; c++)
        {
            if (cost[size - 1, c] < cost[size - 1, end]) end = c;
        }

        for (int a = size - 1; a >= 0; a--)
        {
            line[a] = end;
            end = from[a, end];
        }

        return line;
    }

    /// <summary>A summed-area table of the pixels of one kind of ground.</summary>
    private static int[] IntegralOf(int w, int h, byte[] kinds, byte kind)
    {
        var sums = new int[(w + 1) * (h + 1)];
        int stride = w + 1;
        for (int y = 0; y < h; y++)
        {
            int row = 0, at = y * w, above = y * stride + 1, here = (y + 1) * stride + 1;
            for (int x = 0; x < w; x++)
            {
                if (kinds[at + x] == kind) row++;
                sums[here + x] = sums[above + x] + row;
            }
        }

        return sums;
    }

    /// <summary>A summed-area table of the pixels no patch may be copied from: in the gap, or with no land cover.</summary>
    private static int[] IntegralBlocked(int w, int h, bool[] inRegion, byte[] kinds)
    {
        var sums = new int[(w + 1) * (h + 1)];
        int stride = w + 1;
        for (int y = 0; y < h; y++)
        {
            int row = 0, at = y * w, above = y * stride + 1, here = (y + 1) * stride + 1;
            for (int x = 0; x < w; x++)
            {
                if (inRegion[at + x] || kinds[at + x] >= Cover.Count) row++;
                sums[here + x] = sums[above + x] + row;
            }
        }

        return sums;
    }

    private static int Sum(int[] sums, int w, int x, int y, int size)
    {
        int stride = w + 1;
        return sums[(y + size) * stride + x + size] - sums[y * stride + x + size] - sums[(y + size) * stride + x] + sums[y * stride + x];
    }
}
