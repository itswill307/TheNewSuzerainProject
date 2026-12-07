using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Tns.Tools.Terrain;

/// <summary>
/// terrain band: evens out a strip of the 500 m colour picture whose tone differs from the land
/// round it, such as one satellite pass in Blue Marble's mosaic, and saves the result as a picture
/// patch (PicturePatches); the picture itself isn't changed.
///
/// The strip is an outline traced along its edges. All round the outline, on a grid of cells about
/// 3 km across, the tool compares the land of one kind (forest by default) just inside with the
/// same kind just outside, per colour channel in linear light, and takes the difference as what
/// the strip needs there. Inside, the correction is the smoothest field that meets those values at
/// the edge (a solution of Laplace's equation, as in seamless cloning), so a strip lighter at one
/// end and hazier at the other, or brighter on one side, is matched all along, while everything
/// inside that isn't a smooth tone across it (rivers, clearings, reserves, terrain) stays as it is.
/// Where the edge runs along other ground (fields, water) it isn't measured, and the correction
/// there follows from the rest of the edge.
/// </summary>
public static class BandFix
{
    private const int Cell = 6, Reach = 2, Near = 1, MinPixels = 20, AlongEdge = 4;

    // With a seam given, how many pixels beyond the blended line on each side are measured.
    private const int SeamBand = 4;

    // With a seam given, a measured pixel has only the chosen kind of ground within this many pixels.
    private const int PureReach = 3;

    // With a seam given, the median along the edge is taken over fewer cells: measured right at the
    // seam, the step is clean enough to follow as it changes.
    private const int SeamAlongEdge = 2;

    /// <param name="share">How much of the step at the edge to take away: 1 matches the land outside; 0.5 meets it halfway, so a second band on the other side of a seam can take the rest.</param>
    /// <param name="seam">The seam, if the outline runs along one on one side only: the rest of the edge is then held at no change rather than measured.</param>
    /// <param name="lineWidth">Pixels within this distance of the seam take the colour of the land just beyond them (0 for none).</param>
    public static int Run(SurfaceRecipe recipe, string name, double[][] outline, byte kind, double share = 1.0, double[][] seam = null, double lineWidth = 0)
    {
        if (string.IsNullOrWhiteSpace(recipe.PictureEdits)) throw new InvalidDataException("The surface recipe needs \"pictureEdits\", a folder for picture patches.");
        string folder = recipe.Resolve(recipe.PictureEdits);
        IWorldPicture picture = SharpPicture(recipe, true, name);
        using var cover = new LandCover(recipe.Resolve(recipe.LandCover), 1L << 30);
        double per = picture.PerDegree;

        double west = outline.Min(p => p[0]), east = outline.Max(p => p[0]), south = outline.Min(p => p[1]), north = outline.Max(p => p[1]);
        double margin = (Reach + Near + 2) * Cell / per;
        long x0 = (long)Math.Floor((west - margin + 180) * per), y0 = (long)Math.Floor((90 - north - margin) * per);
        int w = (int)(Math.Ceiling((east + margin + 180) * per) - x0), h = (int)(Math.Ceiling((90 - south + margin) * per) - y0);
        w = (w + Cell - 1) / Cell * Cell;
        h = (h + Cell - 1) / Cell * Cell;

        // The pixels, in linear light, which kind of ground each is, and whether it is inside.
        var lin = new float[3][];
        for (int c = 0; c < 3; c++) lin[c] = new float[w * h];
        var rgb = new byte[w * h * 3];
        var has = new bool[w * h];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                if (!picture.TryGet(x0 + x, y0 + y, out byte r, out byte g, out byte b)) continue;
                int i = y * w + x;
                rgb[i * 3] = r; rgb[i * 3 + 1] = g; rgb[i * 3 + 2] = b;
                lin[0][i] = ColourTable.SrgbToLinear[r];
                lin[1][i] = ColourTable.SrgbToLinear[g];
                lin[2][i] = ColourTable.SrgbToLinear[b];
                has[i] = r + g + b > 0;
            }
        }

        double ratio = cover.PixelsPerDegree / per;
        long cx0 = (long)Math.Floor(x0 * ratio), cy0 = (long)Math.Floor(y0 * ratio);
        int ccw = (int)Math.Ceiling(w * ratio) + 2, cch = (int)Math.Ceiling(h * ratio) + 2;
        var kinds = new byte[ccw * cch];
        cover.Read(cx0, cy0, ccw, cch, kinds);
        // Whether the chosen kind of ground is all round a pixel, for about 1.5 km.
        bool Pure(int x, int y)
        {
            for (int dy = -PureReach; dy <= PureReach; dy++)
                for (int dx = -PureReach; dx <= PureReach; dx++)
                    if (!Kind(x + dx, y + dy)) return false;
            return true;
        }

        bool Kind(int x, int y)
        {
            long kx = (long)Math.Floor((x0 + x + 0.5) * ratio) - cx0, ky = (long)Math.Floor((y0 + y + 0.5) * ratio) - cy0;
            return kx >= 0 && ky >= 0 && kx < ccw && ky < cch && kinds[ky * ccw + kx] == kind;
        }

        bool Inside(double lon, double lat)
        {
            bool inside = false;
            for (int i = 0, j = outline.Length - 1; i < outline.Length; j = i++)
            {
                double xi = outline[i][0], yi = outline[i][1], xj = outline[j][0], yj = outline[j][1];
                if ((yi > lat) != (yj > lat) && lon < (xj - xi) * (lat - yi) / (yj - yi) + xi) inside = !inside;
            }

            return inside;
        }

        var inside = new bool[w * h];
        for (int y = 0; y < h; y++)
        {
            double lat = 90 - (y0 + y + 0.5) / per;
            for (int x = 0; x < w; x++) inside[y * w + x] = Inside((x0 + x + 0.5) / per - 180, lat);
        }

        // Cells: mostly inside or outside, and the mean log light of the chosen kind in each.
        int gw = w / Cell, gh = h / Cell;
        var cellIn = new bool[gw * gh];
        var sum = new double[3][];
        for (int c = 0; c < 3; c++) sum[c] = new double[gw * gh];
        var count = new int[gw * gh];
        for (int gy = 0; gy < gh; gy++)
        {
            for (int gx = 0; gx < gw; gx++)
            {
                int g = gy * gw + gx, ins = 0;
                for (int y = gy * Cell; y < gy * Cell + Cell; y++)
                {
                    for (int x = gx * Cell; x < gx * Cell + Cell; x++)
                    {
                        int i = y * w + x;
                        if (inside[i]) ins++;
                        if (!has[i] || !Kind(x, y) || lin[0][i] <= 0 || lin[1][i] <= 0 || lin[2][i] <= 0) continue;
                        for (int c = 0; c < 3; c++) sum[c][g] += Math.Log(lin[c][i]);
                        count[g]++;
                    }
                }

                cellIn[g] = ins * 2 > Cell * Cell;
            }
        }

        // The seam, if given, in this picture's pixels, and how far a point is from it.
        double[][] seamPx = seam?.Select(p => new[] { (p[0] + 180) * per - x0, (90 - p[1]) * per - y0 }).ToArray();
        (double Distance, double Qx, double Qy, double Nx, double Ny) SeamDistance(double px, double py)
        {
            var best = (double.MaxValue, 0.0, 0.0, 0.0, 0.0);
            for (int k = 0; k + 1 < seamPx.Length; k++)
            {
                double ax = seamPx[k][0], ay = seamPx[k][1], bx = seamPx[k + 1][0], by = seamPx[k + 1][1];
                double dx = bx - ax, dy = by - ay, t = Math.Clamp(((px - ax) * dx + (py - ay) * dy) / (dx * dx + dy * dy), 0, 1);
                double qx = ax + dx * t, qy = ay + dy * t, d = Math.Sqrt((px - qx) * (px - qx) + (py - qy) * (py - qy));
                double l = Math.Sqrt(dx * dx + dy * dy);
                if (d < best.Item1) best = (d, qx, qy, -dy / l, dx / l);
            }

            return best;
        }

        double[] seamD = null;
        if (seamPx != null)
        {
            seamD = new double[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    seamD[y * w + x] = SeamDistance(x + 0.5, y + 0.5).Distance;
        }

        // What the strip needs at each inside cell near the edge.
        var field = new double[3][];
        for (int c = 0; c < 3; c++) field[c] = new double[gw * gh];
        var fixedCell = new bool[gw * gh];
        int measured = 0, edgeCells = 0;
        for (int gy = 0; gy < gh; gy++)
        {
            for (int gx = 0; gx < gw; gx++)
            {
                int g = gy * gw + gx;
                if (!cellIn[g]) continue;
                bool edge = false;
                for (int dy = -Near; dy <= Near && !edge; dy++)
                {
                    for (int dx = -Near; dx <= Near; dx++)
                    {
                        int ax = gx + dx, ay = gy + dy;
                        if (ax >= 0 && ay >= 0 && ax < gw && ay < gh && !cellIn[ay * gw + ax]) { edge = true; break; }
                    }
                }

                if (!edge) continue;
                edgeCells++;

                // With a seam given, the rest of the edge (where no seam runs) is held at no change.
                if (seamPx != null && SeamDistance((gx + 0.5) * Cell, (gy + 0.5) * Cell).Distance > 2.5 * Cell)
                {
                    fixedCell[g] = true;
                    continue;
                }

                var sIn = new double[3];
                var sOut = new double[3];
                int nIn = 0, nOut = 0;
                if (seamD != null)
                {
                    var aIn = new double[3];
                    var aOut = new double[3];
                    int anIn = 0, anOut = 0;

                    // Along a seam, only the pixels just beyond the blended line on each side count:
                    // land a few kilometres off can differ for real (a dark ridge beside a pale plain).
                    for (int y = Math.Max(0, (gy - Reach) * Cell); y < Math.Min(h, (gy + Reach + 1) * Cell); y++)
                    {
                        for (int x = Math.Max(0, (gx - Reach) * Cell); x < Math.Min(w, (gx + Reach + 1) * Cell); x++)
                        {
                            int i = y * w + x;
                            if (seamD[i] <= lineWidth + 0.5 || seamD[i] > lineWidth + SeamBand + 0.5) continue;
                            if (!has[i] || !Kind(x, y) || lin[0][i] <= 0 || lin[1][i] <= 0 || lin[2][i] <= 0) continue;

                            // Preferably not right beside other ground either: forest along a river or
                            // round a clearing is darker or paler than the forest further in. Where the
                            // Xingu ran along Pará's strip, it doubled the step measured.
                            bool pure = Pure(x, y);
                            if (inside[i]) { for (int c = 0; c < 3; c++) { aIn[c] += Math.Log(lin[c][i]); if (pure) sIn[c] += Math.Log(lin[c][i]); } anIn++; if (pure) nIn++; }
                            else { for (int c = 0; c < 3; c++) { aOut[c] += Math.Log(lin[c][i]); if (pure) sOut[c] += Math.Log(lin[c][i]); } anOut++; if (pure) nOut++; }
                        }
                    }

                    // Where there's too little of it (all along BR-163 the forest is cut into strips),
                    // every pixel of the kind counts.
                    if (nIn < MinPixels || nOut < MinPixels) (sIn, sOut, nIn, nOut) = (aIn, aOut, anIn, anOut);
                }
                else
                {
                    for (int dy = -Reach; dy <= Reach; dy++)
                    {
                        for (int dx = -Reach; dx <= Reach; dx++)
                        {
                            int ax = gx + dx, ay = gy + dy;
                            if (ax < 0 || ay < 0 || ax >= gw || ay >= gh) continue;
                            int a = ay * gw + ax;
                            if (cellIn[a]) { for (int c = 0; c < 3; c++) sIn[c] += sum[c][a]; nIn += count[a]; }
                            else { for (int c = 0; c < 3; c++) sOut[c] += sum[c][a]; nOut += count[a]; }
                        }
                    }
                }

                if (nIn < MinPixels || nOut < MinPixels) continue;
                for (int c = 0; c < 3; c++) field[c][g] = (sOut[c] / nOut - sIn[c] / nIn) * share;
                fixedCell[g] = true;
                measured++;
            }
        }

        if (measured == 0) throw new InvalidDataException("No part of the outline's edge has the chosen kind of ground on both sides to measure.");

        // Each edge cell's measure is noisy (a clearing, a cloud shadow), so it takes the median of
        // those along the edge within AlongEdge cells (fewer along a named seam): the step of a seam
        // changes only slowly along it.
        int along = seamD != null ? SeamAlongEdge : AlongEdge;
        var raw = new double[3][];
        for (int c = 0; c < 3; c++) raw[c] = (double[])field[c].Clone();
        for (int g = 0; g < gw * gh; g++)
        {
            if (!fixedCell[g]) continue;
            int gx = g % gw, gy = g / gw;
            for (int c = 0; c < 3; c++)
            {
                var near = new List<double>();
                for (int dy = -along; dy <= along; dy++)
                {
                    for (int dx = -along; dx <= along; dx++)
                    {
                        int ax = gx + dx, ay = gy + dy;
                        if (ax >= 0 && ay >= 0 && ax < gw && ay < gh && fixedCell[ay * gw + ax]) near.Add(raw[c][ay * gw + ax]);
                    }
                }

                near.Sort();
                field[c][g] = near[near.Count / 2];
            }
        }

        // The smoothest field inside that meets the measured edge (over-relaxed Gauss-Seidel).
        for (int iteration = 0; iteration < 4000; iteration++)
        {
            double change = 0;
            for (int gy = 0; gy < gh; gy++)
            {
                for (int gx = 0; gx < gw; gx++)
                {
                    int g = gy * gw + gx;
                    if (!cellIn[g] || fixedCell[g]) continue;
                    for (int c = 0; c < 3; c++)
                    {
                        double s = 0;
                        int n = 0;
                        if (gx > 0 && cellIn[g - 1]) { s += field[c][g - 1]; n++; }
                        if (gx < gw - 1 && cellIn[g + 1]) { s += field[c][g + 1]; n++; }
                        if (gy > 0 && cellIn[g - gw]) { s += field[c][g - gw]; n++; }
                        if (gy < gh - 1 && cellIn[g + gw]) { s += field[c][g + gw]; n++; }
                        if (n == 0) continue;
                        double next = field[c][g] + 1.9 * (s / n - field[c][g]);
                        change = Math.Max(change, Math.Abs(next - field[c][g]));
                        field[c][g] = next;
                    }
                }
            }

            if (change < 1e-5) break;
        }

        // Outside cells take the nearest inside value, so the blend between cells is smooth at the edge.
        var filled = (bool[])cellIn.Clone();
        for (int pass = 0; pass < 3; pass++)
        {
            var next = (bool[])filled.Clone();
            for (int g = 0; g < gw * gh; g++)
            {
                if (filled[g]) continue;
                int gx = g % gw, gy = g / gw;
                foreach (int a in new[] { gx > 0 ? g - 1 : -1, gx < gw - 1 ? g + 1 : -1, gy > 0 ? g - gw : -1, gy < gh - 1 ? g + gw : -1 })
                {
                    if (a < 0 || !filled[a]) continue;
                    for (int c = 0; c < 3; c++) field[c][g] = field[c][a];
                    next[g] = true;
                    break;
                }
            }

            filled = next;
        }

        double At(double[] f, int x, int y)
        {
            double fx = (x + 0.5) / Cell - 0.5, fy = (y + 0.5) / Cell - 0.5;
            int ix = Math.Clamp((int)Math.Floor(fx), 0, gw - 2), iy = Math.Clamp((int)Math.Floor(fy), 0, gh - 2);
            double tx = Math.Clamp(fx - ix, 0, 1), ty = Math.Clamp(fy - iy, 0, 1);
            return (f[iy * gw + ix] * (1 - tx) + f[iy * gw + ix + 1] * tx) * (1 - ty) + (f[(iy + 1) * gw + ix] * (1 - tx) + f[(iy + 1) * gw + ix + 1] * tx) * ty;
        }

        // The patch: corrected pixels inside, transparent outside.
        var outRgb = new byte[w * h * 3];
        var alpha = new byte[w * h];
        var mean = new double[3];
        long changed = 0;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                if (!inside[i] || !has[i]) continue;
                for (int c = 0; c < 3; c++)
                {
                    double factor = Math.Exp(At(field[c], x, y));
                    mean[c] += factor;
                    double l = lin[c][i] * factor;
                    double s = l <= 0.0031308 ? l * 12.92 : 1.055 * Math.Pow(l, 1 / 2.4) - 0.055;
                    outRgb[i * 3 + c] = (byte)Math.Clamp(Math.Round(s * 255), 0, 255);
                }

                alpha[i] = 255;
                changed++;
            }
        }

        // The pixels on the seam itself are often a blend of the two passes, a thin line once the
        // step either side is gone: they take the colour of the corrected land just beyond them.
        long relined = 0;
        if (seamPx != null && lineWidth > 0)
        {
            var copy = (byte[])outRgb.Clone();
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    if (alpha[i] == 0) continue;
                    var (d, qx, qy, snx, sny) = SeamDistance(x + 0.5, y + 0.5);
                    if (d > lineWidth) continue;
                    double vx = x + 0.5 - qx, vy = y + 0.5 - qy;
                    if (d < 0.25)
                    {
                        // On the line: step along its normal, towards whichever side is inside.
                        (vx, vy) = (snx, sny);
                        int tx = (int)Math.Floor(qx + vx * 3), ty = (int)Math.Floor(qy + vy * 3);
                        if (tx < 0 || ty < 0 || tx >= w || ty >= h || alpha[ty * w + tx] == 0) (vx, vy) = (-vx, -vy);
                    }

                    double len = Math.Sqrt(vx * vx + vy * vy);
                    var acc = new double[3];
                    int n = 0;
                    for (double o = lineWidth + 1; o <= lineWidth + 3; o += 1)
                    {
                        int sx = (int)Math.Floor(qx + vx / len * o), sy = (int)Math.Floor(qy + vy / len * o);
                        if (sx < 0 || sy < 0 || sx >= w || sy >= h || alpha[sy * w + sx] == 0) continue;
                        for (int c = 0; c < 3; c++) acc[c] += copy[(sy * w + sx) * 3 + c];
                        n++;
                    }

                    if (n == 0) continue;
                    for (int c = 0; c < 3; c++) outRgb[i * 3 + c] = (byte)Math.Round(acc[c] / n);
                    relined++;
                }
            }
        }

        PicturePatches.Save(folder, name, "500m", x0, y0, w, h, outRgb, alpha);
        if (relined > 0) Console.WriteLine($"  {relined:#,0} pixels on the seam line took the colour beside them");
        Console.WriteLine($"Band \"{name}\": {changed:#,0} pixels, edge measured in {measured} of {edgeCells} cells; " +
                          $"mean change red {mean[0] / changed:0.000}, green {mean[1] / changed:0.000}, blue {mean[2] / changed:0.000} times; " +
                          $"saved to {Path.Combine(folder, name + ".png")}");
        return 0;
    }

    /// <summary>
    /// The 500 m picture, with the recipe's picture patches laid over when patched is true, all but
    /// the one named except (the patch being remade), so each strip is measured against its
    /// neighbours as they now look.
    /// </summary>
    private static IWorldPicture SharpPicture(SurfaceRecipe recipe, bool patched, string except = null)
    {
        byte[] coarse = PngImage.ReadRgb(recipe.Resolve(recipe.ColourImage), out int cw0, out int ch0);
        IWorldPicture picture = new TiledPicture(recipe.Resolve(recipe.DetailImages), new ImagePicture(coarse, cw0, ch0), new BlockCache(1L << 30));
        if (!patched || string.IsNullOrWhiteSpace(recipe.PictureEdits)) return picture;
        var patches = PicturePatches.Load(recipe.Resolve(recipe.PictureEdits));
        patches.All.RemoveAll(p => string.Equals(p.Name, except, StringComparison.OrdinalIgnoreCase));
        return new PatchedPicture(picture, patches);
    }

    /// <summary>
    /// terrain seam: finds the exact line of a seam near a roughly drawn one (two points). Tries
    /// moving it up to about 10 km sideways and turning it a little, and keeps the line across which
    /// forest is most consistently lighter on one side than the other, measured in short pieces all
    /// along it (each comparing strips 1 to 6 km either side). Prints the line, the step and how
    /// many pieces agree in sign, so a real seam (most agree) can be told from a chance edge.
    /// </summary>
    public static int Seam(SurfaceRecipe recipe, double[][] line, byte kind, bool patched = false, bool profile = false, bool trace = false)
    {
        IWorldPicture picture = SharpPicture(recipe, patched);
        using var cover = new LandCover(recipe.Resolve(recipe.LandCover), 1L << 30);
        double per = picture.PerDegree, ratio = cover.PixelsPerDegree / per;
        double ax = (line[0][0] + 180) * per, ay = (90 - line[0][1]) * per, bx = (line[1][0] + 180) * per, by = (90 - line[1][1]) * per;
        double length = Math.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay));
        double ux = (bx - ax) / length, uy = (by - ay) / length, nx = -uy, ny = ux;
        var cache = new Dictionary<(long, long), float>();
        float Light(long x, long y)
        {
            if (cache.TryGetValue((x, y), out float v)) return v;
            v = float.NaN;
            long kx = (long)Math.Floor((x + 0.5) * ratio), ky = (long)Math.Floor((y + 0.5) * ratio);
            var k = new byte[1];
            cover.Read(kx, ky, 1, 1, k);
            if (k[0] == kind && picture.TryGet(x, y, out byte r, out byte g, out byte b) && r + g + b > 0)
                v = MathF.Log(ColourTable.SrgbToLinear[r] * 0.3f + ColourTable.SrgbToLinear[g] * 0.6f + ColourTable.SrgbToLinear[b] * 0.1f);
            cache[(x, y)] = v;
            return v;
        }

        // --profile: the forest's mean light at each distance across the line as given, east to west.
        if (profile)
        {
            Console.WriteLine("  km (east -, west +)  light (log, relative to the line)");
            double zero = double.NaN;
            for (int o = -30; o <= 30; o += 2)
            {
                double s = 0;
                int n = 0;
                for (double t = 0; t < length; t += 2)
                {
                    float l = Light((long)Math.Round(ax + ux * t + nx * o), (long)Math.Round(ay + uy * t + ny * o));
                    if (!float.IsNaN(l)) { s += l; n++; }
                }

                double mean = n > 0 ? s / n : double.NaN;
                if (o == 0) zero = mean;
                Console.WriteLine($"  {o * 111.195 / per,6:+0.0;-0.0}  {mean,8:0.000}");
            }

            return 0;
        }

        // The step across a line, in pieces of about 10 km: their median and how many agree in sign.
        (double Step, double Agree, int Pieces) Measure(double sx, double sy, double ex, double ey)
        {
            double len = Math.Sqrt((ex - sx) * (ex - sx) + (ey - sy) * (ey - sy));
            double dx = (ex - sx) / len, dy = (ey - sy) / len, px = -dy, py = dx;
            var steps = new List<double>();
            int piece = 22;
            for (double t = 0; t + piece <= len; t += piece)
            {
                double a = 0, b = 0;
                int na = 0, nb = 0;
                for (double s = t; s < t + piece; s += 2)
                {
                    for (int o = 2; o <= 13; o += 2)
                    {
                        double cx = sx + dx * s, cy = sy + dy * s;
                        float l = Light((long)Math.Round(cx + px * o), (long)Math.Round(cy + py * o));
                        float r = Light((long)Math.Round(cx - px * o), (long)Math.Round(cy - py * o));
                        if (!float.IsNaN(l)) { a += l; na++; }
                        if (!float.IsNaN(r)) { b += r; nb++; }
                    }
                }

                if (na >= 20 && nb >= 20) steps.Add(a / na - b / nb);
            }

            if (steps.Count == 0) return (0, 0, 0);
            steps.Sort();
            double median = steps[steps.Count / 2];
            double agree = steps.Count(s => Math.Sign(s) == Math.Sign(median)) / (double)steps.Count;
            return (median, agree, steps.Count);
        }

        double bestScore = -1, bestSx = 0, bestSy = 0, bestEx = 0, bestEy = 0;
        (double Step, double Agree, int Pieces) best = default;
        for (int shiftA = -22; shiftA <= 22; shiftA += 2)
        {
            for (int shiftB = -22; shiftB <= 22; shiftB += 2)
            {
                double sx = ax + nx * shiftA, sy = ay + ny * shiftA, ex = bx + nx * shiftB, ey = by + ny * shiftB;
                var m = Measure(sx, sy, ex, ey);
                double score = Math.Abs(m.Step) * m.Agree;
                if (m.Pieces < 3 || score <= bestScore) continue;
                (bestScore, bestSx, bestSy, bestEx, bestEy, best) = (score, sx, sy, ex, ey, m);
            }
        }

        string P(double x, double y) => $"{(x / per - 180).ToString("0.####", CultureInfo.InvariantCulture)},{(90 - y / per).ToString("0.####", CultureInfo.InvariantCulture)}";

        // --trace: follows the seam in pieces of about 55 km from the snapped start, each piece
        // starting where the last ended and free to end anywhere within about 8 km across, since a seam
        // is not quite straight, though never more than about 8 km off the whole snapped line. Prints the polyline, ready for a band's outline.
        if (trace)
        {
            double pieceLen = 0.5 * per;
            int pieces = Math.Max(1, (int)Math.Round(length / pieceLen));
            pieceLen = length / pieces;
            double cx = bestSx + (bestEx - bestSx) / length * 0, cy = bestSy;
            double tx = (bestEx - bestSx), ty = (bestEy - bestSy), tl = Math.Sqrt(tx * tx + ty * ty);
            tx /= tl; ty /= tl;
            double tx0 = tx, ty0 = ty;
            double tnx = -ty, tny = tx;
            var points = new List<string> { P(cx, cy) };
            for (int k = 0; k < pieces; k++)
            {
                // Each piece ends near the whole snapped line, so one stray piece cannot lead the rest astray.
                double ex0 = bestSx + tx0 * pieceLen * (k + 1), ey0 = bestSy + ty0 * pieceLen * (k + 1);
                double bestPiece = -1, px = ex0, py = ey0;
                (double Step, double Agree, int Pieces) pm = default;
                for (int shift = -16; shift <= 16; shift++)
                {
                    double ex = ex0 + tnx * shift, ey = ey0 + tny * shift;
                    var m = Measure(cx, cy, ex, ey);
                    double score = Math.Abs(m.Step) * m.Agree;
                    if (m.Pieces < 3 || score <= bestPiece) continue;
                    (bestPiece, px, py, pm) = (score, ex, ey, m);
                }

                if (pm.Agree < 0.7) { px = ex0; py = ey0; }
                Console.WriteLine($"  piece {k + 1}: {P(cx, cy)} to {P(px, py)}, west side {(Math.Exp(pm.Step) - 1) * 100:+0.0;-0.0}%, {pm.Agree:0%} agree");
                (cx, cy) = (px, py);
                points.Add(P(cx, cy));
            }

            Console.WriteLine("trace " + string.Join(";", points));
            return 0;
        }

        Console.WriteLine($"seam {P(bestSx, bestSy)};{P(bestEx, bestEy)}: the west side is " +
                          $"{(Math.Exp(best.Step) - 1) * 100:+0.0;-0.0}% brighter than the east; {best.Agree:0%} of {best.Pieces} pieces agree");
        return 0;
    }

    /// <summary>
    /// terrain seam --scan: looks for seams all over a box. In each band of latitude (bandDeg tall),
    /// tries every straight line at a range of tilts and prints those across which forest is lighter
    /// on one side, steadily down the band: where it crosses the band's middle, its tilt (degrees of
    /// longitude per degree of latitude, going south), the step and the share of rows that agree.
    /// </summary>
    public static int Scan(SurfaceRecipe recipe, double[] box, byte kind, bool patched = false, double bandDeg = 1.0, double minStep = 0.03, int minBands = 3)
    {
        IWorldPicture picture = SharpPicture(recipe, patched);
        using var cover = new LandCover(recipe.Resolve(recipe.LandCover), 1L << 30);
        double per = picture.PerDegree, ratio = cover.PixelsPerDegree / per;
        long x0 = (long)Math.Floor((box[0] + 180) * per), y0 = (long)Math.Floor((90 - box[3]) * per);
        int w = (int)Math.Round((box[2] - box[0]) * per), h = (int)Math.Round((box[3] - box[1]) * per);
        var light = new float[w * h];
        var k = new byte[1];
        System.Threading.Tasks.Parallel.For(0, h, () => new byte[1], (y, _, kb) =>
        {
            for (int x = 0; x < w; x++)
            {
                light[y * w + x] = float.NaN;
                cover.Read((long)Math.Floor((x0 + x + 0.5) * ratio), (long)Math.Floor((y0 + y + 0.5) * ratio), 1, 1, kb);
                if (kb[0] != kind || !picture.TryGet(x0 + x, y0 + y, out byte r, out byte g, out byte b) || r + g + b == 0) continue;
                light[y * w + x] = MathF.Log(ColourTable.SrgbToLinear[r] * 0.3f + ColourTable.SrgbToLinear[g] * 0.6f + ColourTable.SrgbToLinear[b] * 0.1f);
            }

            return kb;
        }, _ => { });

        // The step across each pixel, along its row: forest 2 to 13 pixels right minus 2 to 13 left,
        // averaged over 4 rows to steady it.
        const int Rows = 4;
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
                    float v = light[(yr * Rows + dy) * w + x];
                    if (!float.IsNaN(v)) { s += v; c++; }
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

        int bandRows = (int)Math.Round(bandDeg * per / Rows);
        var tilts = new List<double>();
        for (double t = -0.5; t <= 0.5001; t += 0.025) tilts.Add(t);
        var hits = new List<Hit>();
        for (int b0 = 0; b0 + bandRows / 2 <= hr; b0 += bandRows)
        {
            int b1 = Math.Min(hr, b0 + bandRows);
            double mid = (b0 + b1) / 2.0;
            var best = new (double Score, double Step, double Agree, double Tilt)[w];
            System.Threading.Tasks.Parallel.For(0, w, xc =>
            {
                var top = (0.0, 0.0, 0.0, 0.0);
                foreach (double t in tilts)
                {
                    var values = new List<double>(b1 - b0);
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
            });

            for (int xc = 0; xc < w; xc++)
            {
                var b = best[xc];
                if (Math.Abs(b.Step) < minStep || b.Agree < 0.7) continue;
                bool peak = true;
                for (int o = -20; o <= 20 && peak; o++)
                {
                    if (o != 0 && xc + o >= 0 && xc + o < w && best[xc + o].Score > b.Score) peak = false;
                }

                if (!peak) continue;
                double half = (b1 - b0) * Rows / 2.0;
                double Lon(double dx) => (x0 + xc + dx) / per - 180;
                double Lat(double dy) => 90 - (y0 + mid * Rows + dy) / per;
                hits.Add(new Hit(b0 / bandRows, Lon(-b.Tilt * half), Lat(-half), Lon(b.Tilt * half), Lat(half), b.Tilt, b.Step, b.Agree));
            }
        }

        // Join hits from one band to the next into seams: the bottom of one meets the top of the
        // next within about 7 km, lighter on the same side, at much the same tilt. A seam runs
        // straight for hundreds of km; a river or the edge of a clearing doesn't.
        var next = new int[hits.Count];
        var hasPrev = new bool[hits.Count];
        Array.Fill(next, -1);
        for (int i = 0; i < hits.Count; i++)
        {
            double bestGap = 0.065;
            for (int j = 0; j < hits.Count; j++)
            {
                var a = hits[i];
                var c = hits[j];
                if (c.Band != a.Band + 1 || Math.Sign(c.Step) != Math.Sign(a.Step) || Math.Abs(c.Tilt - a.Tilt) > 0.2) continue;
                double gap = Math.Abs(c.TopLon - a.BottomLon);
                if (gap >= bestGap || hasPrev[j]) continue;
                bestGap = gap;
                next[i] = j;
            }

            if (next[i] >= 0) hasPrev[next[i]] = true;
        }

        var seams = new List<(double Score, string Text)>();
        for (int i = 0; i < hits.Count; i++)
        {
            if (hasPrev[i]) continue;
            var chain = new List<Hit>();
            for (int c = i; c >= 0; c = next[c]) chain.Add(hits[c]);
            if (chain.Count < minBands) continue;
            double meanStep = chain.Average(h => h.Step);
            double km = (chain[0].TopLat - chain[^1].BottomLat) * 111.2;
            string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
            string line = string.Join(";", chain.Select(h => $"{F(h.TopLon)},{F(h.TopLat)}").Append($"{F(chain[^1].BottomLon)},{F(chain[^1].BottomLat)}"));
            seams.Add((Math.Abs(meanStep) * km, $"{km,5:0} km  east side {(Math.Exp(meanStep) - 1) * 100,6:+0.0;-0.0}%  (bands {string.Join(" ", chain.Select(h => $"{(Math.Exp(h.Step) - 1) * 100:+0;-0}"))})  line {line}"));
        }

        Console.WriteLine($"{hits.Count} straight steps found; {seams.Count} of them join into seams {minBands} or more bands long, strongest first:");
        foreach (var s in seams.OrderByDescending(s => s.Score)) Console.WriteLine(s.Text);
        return 0;
    }

    private readonly record struct Hit(int Band, double TopLon, double TopLat, double BottomLon, double BottomLat, double Tilt, double Step, double Agree);

    public static double[][] ParseOutline(string text) =>
        text.Split(';').Select(p => p.Split(',').Select(v => double.Parse(v, CultureInfo.InvariantCulture)).ToArray()).ToArray();
}
