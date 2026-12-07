using System;

namespace Tns.Tools.Terrain;

/// <summary>
/// Image filters shared by the bakers, written for speed but giving exactly the values the plain
/// versions gave (the same additions in the same order), so a bake comes out byte for byte the same.
/// </summary>
public static class Filters
{
    [ThreadStatic] private static float[] _prefix;
    [ThreadStatic] private static float[] _line;
    [ThreadStatic] private static int[] _deque;

    /// <summary>
    /// Replaces each value with the mean of the (2r+1) square round it, clipped to the picture:
    /// rows, then columns. The column pass keeps a running sum for every column at once, going down
    /// the rows, rather than walking down each column in turn, which read memory a row apart at
    /// every step and was most of the time in the colour detail bake.
    /// </summary>
    public static void BoxBlur(float[] values, int w, int h, int r)
    {
        using var _profile = Profile.Time("filter: box blur");
        float[] line = _line is { } l && l.Length >= w + 1 ? l : _line = new float[Math.Max(w + 1, 1024)];
        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            line[0] = 0;
            for (int x = 0; x < w; x++) line[x + 1] = line[x] + values[row + x];
            for (int x = 0; x < w; x++)
            {
                int a = Math.Max(x - r, 0), b = Math.Min(x + r + 1, w);
                values[row + x] = (line[b] - line[a]) / (b - a);
            }
        }

        // prefix[(y + 1) * w + x] is the sum of column x down to row y, added in the same order as
        // the plain version did, so the results are the same to the last bit.
        int needed = (h + 1) * w;
        float[] prefix = _prefix is { } p && p.Length >= needed ? p : _prefix = new float[needed];
        Array.Clear(prefix, 0, w);
        for (int y = 0; y < h; y++)
        {
            int above = y * w, here = (y + 1) * w, row = y * w;
            for (int x = 0; x < w; x++) prefix[here + x] = prefix[above + x] + values[row + x];
        }

        for (int y = 0; y < h; y++)
        {
            int a = Math.Max(y - r, 0), b = Math.Min(y + r + 1, h), count = b - a;
            int top = a * w, bottom = b * w, row = y * w;
            for (int x = 0; x < w; x++) values[row + x] = (prefix[bottom + x] - prefix[top + x]) / count;
        }
    }

    /// <summary>The largest value within the (2r+1) square round each point, rows then columns, with a sliding window.</summary>
    public static float[] MaxFilter(float[] values, int w, int h, int r)
    {
        using var _profile = Profile.Time("filter: max");
        var across = new float[values.Length];
        var result = new float[values.Length];
        int longest = Math.Max(w, h);
        int[] deque = _deque is { } d && d.Length >= longest ? d : _deque = new int[longest];
        for (int y = 0; y < h; y++) Line(values, y * w, across, y * w, w, r, deque);

        // Down the columns, row by row (van Herk and Gil-Werman): the rows are cut into blocks of
        // k = 2r + 1, and within each block every row keeps the largest value from the block's
        // start down to it (start) and from it down to the block's end or the last row (end). The
        // window of a row then covers the end part of one block and the start part of the next,
        // or one block from its start. Maxima are exact, so the result is the same as sliding a
        // window down each column, which read memory a whole row apart at every step.
        int k = 2 * r + 1;
        var start = new float[values.Length];
        var end = new float[values.Length];
        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            if (y % k == 0) Array.Copy(across, row, start, row, w);
            else for (int x = 0; x < w; x++) start[row + x] = Math.Max(start[row - w + x], across[row + x]);
        }

        for (int y = h - 1; y >= 0; y--)
        {
            int row = y * w;
            if (y % k == k - 1 || y == h - 1) Array.Copy(across, row, end, row, w);
            else for (int x = 0; x < w; x++) end[row + x] = Math.Max(end[row + w + x], across[row + x]);
        }

        for (int y = 0; y < h; y++)
        {
            int lo = Math.Max(y - r, 0), hi = Math.Min(y + r, h - 1), row = y * w;
            int loRow = lo * w, hiRow = hi * w;
            if (lo / k == hi / k)
            {
                // One block: from its start (the top of the picture), or to its end (the bottom).
                float[] from = lo % k == 0 ? start : end;
                int at = lo % k == 0 ? hiRow : loRow;
                Array.Copy(from, at, result, row, w);
            }
            else
            {
                for (int x = 0; x < w; x++) result[row + x] = Math.Max(end[loRow + x], start[hiRow + x]);
            }
        }

        return result;
    }

    private static void Line(float[] source, int from, float[] target, int to, int length, int r, int[] deque)
    {
        int head = 0, tail = 0;
        for (int i = 0; i < length + r; i++)
        {
            if (i < length)
            {
                float v = source[from + i];
                while (tail > head && source[from + deque[tail - 1]] <= v) tail--;
                deque[tail++] = i;
            }

            int centre = i - r;
            if (centre < 0) continue;
            while (deque[head] < centre - r) head++;
            target[to + centre] = source[from + deque[head]];
        }
    }
}
