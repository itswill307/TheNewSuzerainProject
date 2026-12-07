using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Tns.Tools.Terrain;

/// <summary>
/// terrain deblock: finds and smooths the squares of JPEG compression in the 500 m picture.
///
/// NASA gives the 500 m Blue Marble as JPEG tiles of 21600 pixels, each 90 degrees across, so the
/// 8 x 8 blocks of the compression sit on one grid for the whole world: x and y multiples of 8.
/// Where the picture was noisy (in cloudy places, made of fewer clear days), the compression kept
/// little more than each block's own colour, and the ground shows as a quilt of flat squares about
/// 4 km across, some bluish or yellow. Such a place has much bigger steps between neighbouring pixels
/// on the grid's lines than between neighbours inside a block; elsewhere the two are about equal.
/// </summary>
public static class Deblock
{
    /// <summary>Patches made here start with this, and lie over all the others.</summary>
    public const string Prefix = "deblock_";

    private const int Block = 8;

    // How much bigger the steps on the grid's lines are than those inside the blocks, in levels of
    // 0 to 255, added up over two differences of colour, is what the scan measures. Every block of
    // a JPEG is close to one flat colour, so all ground has some: Pará's forest, where no squares
    // show, about 1 to 1.6; the squares in Gabon, bluish and yellow beside each other, about 2.6;
    // and 87% of the world's land 2 or more, mostly farmland and savanna whose own texture hides
    // the squares. So the scan also counts odd blocks (OddBlocks), which is what shows: in smooth
    // forest, Gabon's squares made 15% of a cell's blocks odd against 1% to 5% round them.

    // A patch fades out over this many blocks at the edges of its box.
    private const int FadeBlocks = 8;

    // How many degrees from the box, each way, the texture can be borrowed from.
    private const int DonorReach = 6;

    // The most of its blocks a square degree lending its texture can have odd (see OddBlocks).
    private const double DonorOdd = 0.005;

    /// <summary>
    /// terrain deblock --phases: the mean step between neighbouring pixels at each place along a
    /// 16-pixel stretch of the grid, in brightness and in two differences of colour, to see which
    /// grid the blocks keep to.
    /// </summary>
    public static int Phases(SurfaceRecipe recipe, double[] box)
    {
        IWorldPicture picture = SharpPicture(recipe, null);
        double per = picture.PerDegree;
        long x0 = (long)Math.Floor((box[0] + 180) * per), y0 = (long)Math.Floor((90 - box[3]) * per);
        int w = (int)(Math.Ceiling((box[2] + 180) * per) - x0), h = (int)(Math.Ceiling((90 - box[1]) * per) - y0);
        var v = new float[3][];
        for (int c = 0; c < 3; c++) v[c] = new float[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                if (picture.TryGet(x0 + x, y0 + y, out byte r, out byte g, out byte b))
                {
                    v[0][y * w + x] = (r + 2 * g + b) * 0.25f;
                    v[1][y * w + x] = b - g;
                    v[2][y * w + x] = r - g;
                }

        var sum = new double[3, 16];
        var n = new long[16];
        for (int y = 1; y < h; y++)
            for (int x = 1; x < w; x++)
            {
                int i = y * w + x;
                int px = (int)((x0 + x) % 16), py = (int)((y0 + y) % 16);
                for (int c = 0; c < 3; c++)
                {
                    sum[c, px] += Math.Abs(v[c][i] - v[c][i - 1]);
                    sum[c, py] += Math.Abs(v[c][i] - v[c][i - w]);
                }

                n[px]++;
                n[py]++;
            }

        Console.WriteLine("place  brightness  blue-green  red-green");
        for (int p = 0; p < 16; p++) Console.WriteLine($"{p,5}  {sum[0, p] / n[p],10:0.00}  {sum[1, p] / n[p],10:0.00}  {sum[2, p] / n[p],9:0.00}");
        return 0;
    }

    /// <summary>
    /// terrain deblock --scan: scores squares of a box (0.5 degrees unless given) for how blocky they
    /// are, and prints the blocky ones, the worst first. Water isn't counted. The CSV also gives each
    /// square's share of forest and of odd blocks. except leaves one patch out, to measure the
    /// picture as it was before it.
    /// </summary>
    public static int Scan(SurfaceRecipe recipe, double[] box, double cellDeg = 0.5, double min = 2.0, string csv = null, string except = null)
    {
        IWorldPicture picture = SharpPicture(recipe, except);
        using var cover = new LandCover(recipe.Resolve(recipe.LandCover), 1L << 30);
        double per = picture.PerDegree;
        int cellPx = (int)Math.Round(cellDeg * per / Block) * Block;
        long x0 = (long)Math.Floor((box[0] + 180) * per / cellPx) * cellPx, y0 = (long)Math.Floor((90 - box[3]) * per / cellPx) * cellPx;
        int across = (int)Math.Ceiling(((box[2] + 180) * per - x0) / cellPx), down = (int)Math.Ceiling(((90 - box[1]) * per - y0) / cellPx);
        var score = new double[across * down];
        var texture = new double[across * down];
        var brightExcess = new double[across * down];
        var land = new double[across * down];
        var forest = new double[across * down];
        var odd = new double[across * down];
        double ratio = cover.PixelsPerDegree / per;
        var started = DateTime.Now;
        int done = 0;

        Parallel.For(0, across * down, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) }, k =>
        {
            int cx = k % across, cy = k / across;
            long px0 = x0 + (long)cx * cellPx, py0 = y0 + (long)cy * cellPx;
            // One pixel more on the west and north, for the step into the first column and row.
            int n = cellPx + 1;
            var ch = new[] { new float[n * n], new float[n * n], new float[n * n] };
            var ok = new bool[n * n];
            int ccw = (int)Math.Ceiling(n * ratio) + 2;
            var kinds = new byte[ccw * ccw];
            long kx0 = (long)Math.Floor((px0 - 1) * ratio), ky0 = (long)Math.Floor((py0 - 1) * ratio);
            lock (cover) cover.Read(kx0, ky0, ccw, ccw, kinds);
            int landCount = 0, treeCount = 0;
            for (int y = 0; y < n; y++)
            {
                for (int x = 0; x < n; x++)
                {
                    long gx = px0 - 1 + x, gy = py0 - 1 + y;
                    if (!picture.TryGet(gx, gy, out byte r, out byte g, out byte b)) continue;
                    int kx = (int)(Math.Floor(gx * ratio) - kx0), ky = (int)(Math.Floor(gy * ratio) - ky0);
                    byte kind = kx >= 0 && ky >= 0 && kx < ccw && ky < ccw ? kinds[ky * ccw + kx] : Cover.Unknown;
                    if (kind == Cover.Water || kind == Cover.Unknown) continue;
                    Channels(ch, y * n + x, r, g, b);
                    ok[y * n + x] = true;
                    if (x > 0 && y > 0)
                    {
                        landCount++;
                        if (kind == Cover.Tree) treeCount++;
                    }
                }
            }

            var (excess, bright, inside) = Steps(ch, ok, n, n, 1, 1, n, n, px0 - 1, py0 - 1);
            brightExcess[k] = bright;
            land[k] = landCount / (double)(cellPx * cellPx);
            forest[k] = landCount > 0 ? treeCount / (double)landCount : 0;
            odd[k] = OddBlocks(ch, ok, n, cellPx / Block);
            texture[k] = inside;
            score[k] = land[k] > 0.2 ? excess : 0;
            int d = System.Threading.Interlocked.Increment(ref done);
            if (d % 2000 == 0) Console.WriteLine($"  {d:#,0} of {across * down:#,0} squares, {(DateTime.Now - started).TotalMinutes:0.0} min");
        });

        var blocky = Enumerable.Range(0, across * down).Where(k => score[k] >= min).OrderByDescending(k => score[k]).ToList();
        string Where(int k)
        {
            double w = (x0 + (long)(k % across) * cellPx) / per - 180, n = 90 - (y0 + (long)(k / across) * cellPx) / per;
            return $"{w.ToString("0.0#", CultureInfo.InvariantCulture)},{(n - cellPx / per).ToString("0.0#", CultureInfo.InvariantCulture)},{(w + cellPx / per).ToString("0.0#", CultureInfo.InvariantCulture)},{n.ToString("0.0#", CultureInfo.InvariantCulture)}";
        }

        int landSquares = Enumerable.Range(0, across * down).Count(k => land[k] > 0.2);
        Console.WriteLine($"{landSquares:#,0} squares of land, {blocky.Count:#,0} of them blocky (steps on the 8-pixel grid {min:0.0#} levels bigger than inside the blocks, or more), the worst first:");
        foreach (int k in blocky.Take(60))
            Console.WriteLine($"  {score[k]:0.00} levels of colour, {brightExcess[k]:0.00} of brightness   box {Where(k)}   brightness steps inside blocks {texture[k]:0.0}");
        if (csv != null)
        {
            using var file = new StreamWriter(csv);
            file.WriteLine("box,score,texture,land,forest,odd");
            for (int k = 0; k < across * down; k++)
                if (land[k] > 0.2) file.WriteLine($"\"{Where(k)}\",{score[k].ToString("0.000", CultureInfo.InvariantCulture)},{texture[k].ToString("0.00", CultureInfo.InvariantCulture)},{land[k].ToString("0.00", CultureInfo.InvariantCulture)},{forest[k].ToString("0.00", CultureInfo.InvariantCulture)},{odd[k].ToString("0.0000", CultureInfo.InvariantCulture)}");
            Console.WriteLine($"All squares of land written to {csv}");
        }

        return 0;
    }

    /// <summary>
    /// terrain deblock &lt;name&gt; &lt;w,s,e,n&gt;: smooths the blocky parts of a box, as a picture patch
    /// (deblock_&lt;name&gt;). Each block's colour is replaced by the median of its own and its eight
    /// neighbours' (an odd bluish or yellow square takes the colour round it), and the pixels
    /// take a smooth blend of those between the blocks' middles, with texture borrowed from the
    /// nearest square degree of clean forest, as little of the ground's own is left. That's done
    /// fully inside the box, fading out over its last 16 km; blocks more than a quarter water, and
    /// those next to them, are left as they are, so no sea runs into the coast.
    /// </summary>
    public static int Run(SurfaceRecipe recipe, string name, double[] box)
    {
        if (string.IsNullOrWhiteSpace(recipe.PictureEdits)) throw new InvalidDataException("The surface recipe needs \"pictureEdits\", a folder for picture patches.");
        string folder = recipe.Resolve(recipe.PictureEdits);
        string patchName = name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) ? name : Prefix + name;
        IWorldPicture picture = SharpPicture(recipe, patchName);
        using var cover = new LandCover(recipe.Resolve(recipe.LandCover), 1L << 30);
        double per = picture.PerDegree;

        // Whole blocks, and two more all round for the neighbours.
        long bx0 = (long)Math.Floor((box[0] + 180) * per / Block) - 2, by0 = (long)Math.Floor((90 - box[3]) * per / Block) - 2;
        int bw = (int)(Math.Ceiling((box[2] + 180) * per / Block) - bx0) + 2, bh = (int)(Math.Ceiling((90 - box[1]) * per / Block) - by0) + 2;
        int w = bw * Block, h = bh * Block;
        var area = Area.Read(picture, cover, bx0, by0, bw, bh);
        var (rgb, has, mean, wet) = (area.Rgb, area.Has, area.Mean, area.Wet);
        long x0 = area.X0, y0 = area.Y0;
        var weight = new float[bw * bh];

        // Texture borrowed from a square degree of forest near the box, the one whose blocks show
        // least, laid over the box again and again, mirrored each time so no seam shows. Where the
        // JPEG kept only each block's colour, nothing of the ground's own fine texture is left, and
        // without it the patch showed as a smooth, foggy square in the forest round it. A box of
        // the same size beside this one was used at first, but round the whole of Gabon there's
        // sea, savanna or more of the same squares on every side.
        const int degreeBlocks = 30;
        int donorBlocks = degreeBlocks + 2, dw = donorBlocks * Block;
        Area donor = null;
        double donorScore = double.MaxValue;
        long cx = (bx0 + bw / 2) / degreeBlocks * degreeBlocks, cy = (by0 + bh / 2) / degreeBlocks * degreeBlocks;
        for (int j = -DonorReach; j <= DonorReach; j++)
        {
            for (int i = -DonorReach; i <= DonorReach; i++)
            {
                long sx = cx + i * degreeBlocks, sy = cy + j * degreeBlocks;
                double west = sx * Block / per - 180, north = 90 - sy * Block / per, east = west + 1, south = north - 1;
                // Not from the box itself: that's the blocky forest being mended.
                if (west < box[2] && east > box[0] && south < box[3] && north > box[1]) continue;
                var candidate = Area.Read(picture, cover, sx - 1, sy - 1, donorBlocks, donorBlocks);
                if (candidate.Tree.Count(t => t) < 0.9 * dw * dw) continue;
                double odd = OddShare(candidate, donorBlocks, donorBlocks);
                if (odd > DonorOdd) continue;
                // The nearest, so its grain matches the forest at the box's edge: the cleanest one
                // first chosen, 2° further off, had half the grain of the forest beside the box, and
                // the patch looked soft against it.
                double dx = Math.Max(0, Math.Max(box[0] - east, west - box[2])), dy = Math.Max(0, Math.Max(box[1] - north, south - box[3]));
                double score = Math.Sqrt(dx * dx + dy * dy) + odd;
                if (score >= donorScore) continue;
                (donor, donorScore) = (candidate, score);
            }
        }

        if (donor == null) Console.WriteLine("  no square degree near the box is forest nearly all over with few odd blocks; no texture borrowed");
        else
            Console.WriteLine($"  texture borrowed from the square degree at {(donor.X0 + Block) / per - 180:0.#}° E, {90 - (donor.Y0 + Block) / per:0.#}° N (north-west corner)");

        // Fully inside the box, fading out over its last few blocks. Every place has some blocking
        // (see the scan), so how blocky a place measures can't say where the squares show; the box,
        // drawn round where they do, says that.
        for (int by = 2; by < bh - 2; by++)
        {
            for (int bx = 2; bx < bw - 2; bx++)
            {
                int edge = Math.Min(Math.Min(bx - 2, bw - 3 - bx), Math.Min(by - 2, bh - 3 - by));
                double t = Math.Clamp((edge + 0.5) / FadeBlocks, 0, 1);
                weight[by * bw + bx] = (float)(t * t * (3 - 2 * t));
            }
        }

        // None next to water: the coast, lakes and big rivers. Water pixels themselves are left as
        // they were anywhere.
        var smoothWeight = new float[bw * bh];
        var median = new float[3][];
        for (int c = 0; c < 3; c++) median[c] = (float[])mean[c].Clone();
        var values = new List<float>(9);
        for (int by = 1; by < bh - 1; by++)
        {
            for (int bx = 1; bx < bw - 1; bx++)
            {
                int k = by * bw + bx;
                bool nearWater = false;
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                        nearWater |= wet[k + dy * bw + dx];

                smoothWeight[k] = nearWater ? 0 : weight[k];
                if (nearWater) continue;
                for (int c = 0; c < 3; c++)
                {
                    values.Clear();
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                            values.Add(mean[c][k + dy * bw + dx]);
                    values.Sort();
                    median[c][k] = values[4];
                }
            }
        }

        // Each pixel: the smooth blend of the median colours, and the borrowed texture: what the
        // borrowed box's pixel differs from the smooth blend of its own blocks' colours, kept to
        // twice its usual size either way, so a river or a clearing there comes over as no more than
        // a speckle. A pixel's own difference from its block's colour is left out: inside a block
        // it's mostly the ringing of the compression, and it drew the old squares' outlines.
        var outRgb = new byte[w * h * 3];
        var alpha = new byte[w * h];
        long changed = 0;
        double shift = 0;
        float Bilinear(float[] grid, double fx, double fy)
        {
            return Lerp(grid, bw, bh, fx, fy);
        }

        // The borrowed texture: what each pixel of the square degree differs from the smooth blend
        // of the median of its blocks' colours, the same smoothing the box gets, so the mottling
        // from block to block comes over too, not only what's inside each block, and how big that
        // usually is (its standard deviation, per colour). With the inside alone the patch was
        // softer than the forest round it, and its edge showed.
        var texture = new float[3][];
        var limit = new float[3];
        for (int c = 0; c < 3; c++)
        {
            texture[c] = new float[dw * dw];
            if (donor == null) continue;
            var donorMedian = (float[])donor.Mean[c].Clone();
            var near = new float[9];
            for (int by = 1; by < donorBlocks - 1; by++)
            {
                for (int bx = 1; bx < donorBlocks - 1; bx++)
                {
                    int j = 0;
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                            near[j++] = donor.Mean[c][(by + dy) * donorBlocks + bx + dx];
                    Array.Sort(near);
                    donorMedian[by * donorBlocks + bx] = near[4];
                }
            }

            double sum2 = 0;
            long n = 0;
            for (int y = Block; y < dw - Block; y++)
            {
                for (int x = Block; x < dw - Block; x++)
                {
                    int i = y * dw + x;
                    if (!donor.Has[i] || !donor.Tree[i]) continue;
                    float d = donor.Rgb[c][i] - Lerp(donorMedian, donorBlocks, donorBlocks, (x + 0.5) / Block - 0.5, (y + 0.5) / Block - 0.5);
                    texture[c][i] = d;
                    sum2 += d * d;
                    n++;
                }
            }

            limit[c] = n > 0 ? 2 * (float)Math.Sqrt(sum2 / n) : 0;
        }

        // A pixel of the box's place in the square degree, mirrored at its edges.
        int span = degreeBlocks * Block;
        int Mirror(long v)
        {
            long m = ((v % (2 * span)) + 2 * span) % (2 * span);
            return Block + (int)(m < span ? m : 2 * span - 1 - m);
        }

        for (int y = Block; y < h - Block; y++)
        {
            for (int x = Block; x < w - Block; x++)
            {
                int i = y * w + x, k = (y / Block) * bw + x / Block;
                if (!has[i] || area.Water[i]) continue;
                double fx = (x + 0.5) / Block - 0.5, fy = (y + 0.5) / Block - 0.5;
                float t = Math.Min(Bilinear(smoothWeight, fx, fy), smoothWeight[k] > 0 ? 1 : 0);
                if (t < 0.01f) continue;
                for (int c = 0; c < 3; c++)
                {
                    float smooth = Bilinear(median[c], fx, fy) + Math.Clamp(texture[c][Mirror(x0 + x) + Mirror(y0 + y) * dw], -limit[c], limit[c]);
                    float v = rgb[c][i] + t * (smooth - rgb[c][i]);
                    outRgb[i * 3 + c] = (byte)Math.Clamp(Math.Round(v), 0, 255);
                    shift += Math.Abs(v - rgb[c][i]);
                }

                alpha[i] = 255;
                changed++;
            }
        }

        int land = 0, full = 0, some = 0;
        for (int k = 0; k < bw * bh; k++)
        {
            if (wet[k]) continue;
            land++;
            if (smoothWeight[k] >= 0.99f) full++;
            else if (smoothWeight[k] > 0.01f) some++;
        }

        Console.WriteLine($"  of {land:#,0} blocks of land, {full:#,0} fixed fully and {some:#,0} partly");
        if (changed == 0)
        {
            Console.WriteLine($"Nothing in {string.Join(",", box)} is blocky; no patch written.");
            return 0;
        }

        PicturePatches.Save(folder, patchName, "500m", x0, y0, w, h, outRgb, alpha);
        Console.WriteLine($"Deblock \"{patchName}\": {changed:#,0} pixels changed, by {shift / changed / 3:0.0} levels on average; saved to {Path.Combine(folder, patchName + ".png")}");
        return 0;
    }

    /// <summary>Brightness and two differences of colour, the three things Steps measures.</summary>
    /// <summary>A grid of values at the blocks' middles, blended between them.</summary>
    private static float Lerp(float[] grid, int gw, int gh, double fx, double fy)
    {
        int ix = (int)Math.Floor(fx), iy = (int)Math.Floor(fy);
        float tx = (float)(fx - ix), ty = (float)(fy - iy);
        ix = Math.Clamp(ix, 0, gw - 2);
        iy = Math.Clamp(iy, 0, gh - 2);
        float a = grid[iy * gw + ix], b = grid[iy * gw + ix + 1], c = grid[(iy + 1) * gw + ix], d = grid[(iy + 1) * gw + ix + 1];
        return (a + (b - a) * tx) * (1 - ty) + (c + (d - c) * tx) * ty;
    }

    /// <summary>How far an area's pixels stray from the smooth blend of their blocks' median colours, on average (brightness).</summary>
    private static double Texture(Area a, int bw)
    {
        int w = bw * Block, h = a.Has.Length / w, bh = h / Block;
        var bright = new float[bw * bh];
        for (int k = 0; k < bw * bh; k++) bright[k] = (a.Mean[0][k] + 2 * a.Mean[1][k] + a.Mean[2][k]) / 4;
        var med = (float[])bright.Clone();
        var near = new float[9];
        for (int by = 1; by < bh - 1; by++)
            for (int bx = 1; bx < bw - 1; bx++)
            {
                int j = 0;
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                        near[j++] = bright[(by + dy) * bw + bx + dx];
                Array.Sort(near);
                med[by * bw + bx] = near[4];
            }

        double sum2 = 0;
        long n = 0;
        for (int y = Block; y < h - Block; y++)
            for (int x = Block; x < w - Block; x++)
            {
                int i = y * w + x;
                if (!a.Has[i] || !a.Tree[i]) continue;
                double d = (a.Rgb[0][i] + 2 * a.Rgb[1][i] + a.Rgb[2][i]) / 4 - Lerp(med, bw, bh, (x + 0.5) / Block - 0.5, (y + 0.5) / Block - 0.5);
                sum2 += d * d;
                n++;
            }

        return n > 0 ? Math.Sqrt(sum2 / n) : 0;
    }

    /// <summary>The share of an area's dry blocks whose colour is well off their neighbours' (see OddBlocks).</summary>
    private static double OddShare(Area a, int bw, int bh)
    {
        int odd = 0, total = 0;
        var values = new float[9];
        for (int by = 1; by < bh - 1; by++)
        {
            for (int bx = 1; bx < bw - 1; bx++)
            {
                int k = by * bw + bx;
                bool dry = true;
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                        dry &= !a.Wet[k + dy * bw + dx];
                if (!dry) continue;
                float off = 0;
                foreach (int c in new[] { 2, 0 })
                {
                    int j = 0;
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                            values[j++] = a.Mean[c][k + dy * bw + dx] - a.Mean[1][k + dy * bw + dx];
                    float own = values[4];
                    Array.Sort(values);
                    off += Math.Abs(own - values[4]);
                }

                total++;
                if (off > OddLevels) odd++;
            }
        }

        return total > 0 ? odd / (double)total : 1;
    }

    // A block counts as odd when its colour, blue against green and red against green added up, is
    // this many levels off the median of its own and its eight neighbours'.
    private const float OddLevels = 6;

    /// <summary>
    /// The share of a cell's blocks of land whose colour is well off their neighbours': the odd
    /// squares that show, as against the small steps every block has. ch starts one pixel west and
    /// north of the cell's first block.
    /// </summary>
    private static double OddBlocks(float[][] ch, bool[] ok, int n, int nb)
    {
        var mean = new[] { new float[nb * nb], new float[nb * nb] };
        var has = new bool[nb * nb];
        for (int by = 0; by < nb; by++)
        {
            for (int bx = 0; bx < nb; bx++)
            {
                double s1 = 0, s2 = 0;
                int count = 0;
                for (int y = 0; y < Block; y++)
                {
                    for (int x = 0; x < Block; x++)
                    {
                        int i = (1 + by * Block + y) * n + 1 + bx * Block + x;
                        if (!ok[i]) continue;
                        s1 += ch[1][i];
                        s2 += ch[2][i];
                        count++;
                    }
                }

                int k = by * nb + bx;
                has[k] = count >= Block * Block * 3 / 4;
                if (count > 0) (mean[0][k], mean[1][k]) = ((float)(s1 / count), (float)(s2 / count));
            }
        }

        int odd = 0, total = 0;
        var values = new float[9];
        for (int by = 1; by < nb - 1; by++)
        {
            for (int bx = 1; bx < nb - 1; bx++)
            {
                int k = by * nb + bx;
                bool all = true;
                for (int dy = -1; dy <= 1 && all; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                        all &= has[k + dy * nb + dx];
                if (!all) continue;
                float off = 0;
                for (int c = 0; c < 2; c++)
                {
                    int j = 0;
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                            values[j++] = mean[c][k + dy * nb + dx];
                    Array.Sort(values);
                    off += Math.Abs(mean[c][k] - values[4]);
                }

                total++;
                if (off > OddLevels) odd++;
            }
        }

        return total > 0 ? odd / (double)total : 0;
    }

    private static void Channels(float[][] ch, int i, byte r, byte g, byte b)
    {
        ch[0][i] = (r + 2 * g + b) * 0.25f;
        ch[1][i] = b - g;
        ch[2][i] = r - g;
    }

    /// <summary>
    /// How much bigger the mean step between neighbouring pixels is across the 8-pixel grid's lines
    /// than between neighbours inside the blocks (a block's middle five), added up over the three
    /// channels, and the mean step in brightness inside the blocks. Over pixels x1..x2-1, y1..y2-1
    /// of arrays whose pixel (0, 0) is world pixel (ox, oy); each step is to the pixel west or north.
    /// </summary>
    private static (double Colour, double Brightness, double Inside) Steps(float[][] ch, bool[] ok, int w, int h, int x1, int y1, int x2, int y2, long ox, long oy)
    {
        var sumOn = new double[3];
        var sumIn = new double[3];
        long nOn = 0, nIn = 0;
        for (int y = Math.Max(1, y1); y < Math.Min(h, y2); y++)
        {
            for (int x = Math.Max(1, x1); x < Math.Min(w, x2); x++)
            {
                int i = y * w + x;
                if (!ok[i]) continue;
                int phaseX = (int)(((ox + x) % Block + Block) % Block), phaseY = (int)(((oy + y) % Block + Block) % Block);
                if (ok[i - 1] && (phaseX == 0 || phaseX >= 2 && phaseX <= 6))
                {
                    var sum = phaseX == 0 ? sumOn : sumIn;
                    for (int c = 0; c < 3; c++) sum[c] += Math.Abs(ch[c][i] - ch[c][i - 1]);
                    if (phaseX == 0) nOn++; else nIn++;
                }

                if (ok[i - w] && (phaseY == 0 || phaseY >= 2 && phaseY <= 6))
                {
                    var sum = phaseY == 0 ? sumOn : sumIn;
                    for (int c = 0; c < 3; c++) sum[c] += Math.Abs(ch[c][i] - ch[c][i - w]);
                    if (phaseY == 0) nOn++; else nIn++;
                }
            }
        }

        if (nOn == 0 || nIn == 0) return (0, 0, 0);
        double colour = 0;
        for (int c = 1; c < 3; c++) colour += Math.Max(0, sumOn[c] / nOn - sumIn[c] / nIn);
        return (colour, Math.Max(0, sumOn[0] / nOn - sumIn[0] / nIn), sumIn[0] / nIn);
    }

    /// <summary>
    /// A box of whole blocks of the 500 m picture: its pixels, which are forest, each block's colour,
    /// which pixels are water, and which blocks are wet: more than a quarter water, or no picture. A
    /// block's colour is of its land alone, so a river through it doesn't darken it.
    /// </summary>
    private sealed class Area
    {
        public long X0, Y0;
        public float[][] Rgb, Mean;
        public bool[] Has, Tree, Water, Wet;

        public static Area Read(IWorldPicture picture, LandCover cover, long bx0, long by0, int bw, int bh)
        {
            long x0 = bx0 * Block, y0 = by0 * Block;
            int w = bw * Block, h = bh * Block;
            var a = new Area { X0 = x0, Y0 = y0, Rgb = new float[3][], Mean = new float[3][], Has = new bool[w * h], Tree = new bool[w * h], Water = new bool[w * h], Wet = new bool[bw * bh] };
            for (int c = 0; c < 3; c++)
            {
                a.Rgb[c] = new float[w * h];
                a.Mean[c] = new float[bw * bh];
            }

            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    if (!picture.TryGet(x0 + x, y0 + y, out byte r, out byte g, out byte b)) continue;
                    int i = y * w + x;
                    a.Rgb[0][i] = r; a.Rgb[1][i] = g; a.Rgb[2][i] = b;
                    a.Has[i] = true;
                }
            }

            double ratio = cover.PixelsPerDegree / picture.PerDegree;
            long kx0 = (long)Math.Floor(x0 * ratio), ky0 = (long)Math.Floor(y0 * ratio);
            int kw = (int)Math.Ceiling(w * ratio) + 2, kh = (int)Math.Ceiling(h * ratio) + 2;
            var kinds = new byte[kw * kh];
            cover.Read(kx0, ky0, kw, kh, kinds);

            for (int by = 0; by < bh; by++)
            {
                for (int bx = 0; bx < bw; bx++)
                {
                    int k = by * bw + bx, count = 0, water = 0;
                    var sum = new double[3];
                    for (int y = by * Block; y < (by + 1) * Block; y++)
                    {
                        for (int x = bx * Block; x < (bx + 1) * Block; x++)
                        {
                            int i = y * w + x;
                            if (!a.Has[i]) continue;
                            byte kind = kinds[(int)(Math.Floor((x0 + x) * ratio) - kx0) + (int)(Math.Floor((y0 + y) * ratio) - ky0) * kw];
                            a.Tree[i] = kind == Cover.Tree;
                            if (kind == Cover.Water)
                            {
                                a.Water[i] = true;
                                water++;
                                continue;
                            }

                            for (int c = 0; c < 3; c++) sum[c] += a.Rgb[c][i];
                            count++;
                        }
                    }

                    if (count == 0 || water * 4 > Block * Block) a.Wet[k] = true;
                    for (int c = 0; c < 3; c++) a.Mean[c][k] = count > 0 ? (float)(sum[c] / count) : 0;
                }
            }

            return a;
        }
    }

    /// <summary>The 500 m picture with the recipe's patches laid over, all but the one named except.</summary>
    private static IWorldPicture SharpPicture(SurfaceRecipe recipe, string except)
    {
        byte[] coarse = PngImage.ReadRgb(recipe.Resolve(recipe.ColourImage), out int cw, out int ch);
        IWorldPicture picture = new TiledPicture(recipe.Resolve(recipe.DetailImages), new ImagePicture(coarse, cw, ch), new BlockCache(1L << 30));
        if (string.IsNullOrWhiteSpace(recipe.PictureEdits)) return picture;
        var patches = PicturePatches.Load(recipe.Resolve(recipe.PictureEdits));
        patches.All.RemoveAll(p => string.Equals(p.Name, except, StringComparison.OrdinalIgnoreCase));
        return new PatchedPicture(picture, patches);
    }
}
