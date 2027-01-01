using System;
using System.Collections.Generic;

// Pure pixel alignment shared by the Windows bitmap adapter and platform tests.
// Rows contain 96 RGB or BGR triples. Both inputs must use the same channel order.
internal sealed class ScrollAlignment
{
    const int Columns = 96;
    internal const int RowBytes = Columns * 3;
    readonly int height;
    readonly byte[] previous;

    internal ScrollAlignment(int height, byte[] previous)
    {
        if (height < 40 || height > 32000 || previous == null || previous.Length != height * RowBytes)
            throw new ArgumentException("Invalid reference scanlines.");
        this.height = height;
        this.previous = previous;
    }

    internal static void SampleRow(byte[] row, int width, byte[] sample, int y)
    {
        for (int c = 0; c < Columns; c++)
        {
            int i = 4 * ((c + 1) * (width - 1) / (Columns + 1));
            int offset = y * RowBytes + c * 3;
            sample[offset] = row[i];
            sample[offset + 1] = row[i + 1];
            sample[offset + 2] = row[i + 2];
        }
    }

    // False means ambiguous or unrelated; a zero delta is a duplicate.
    internal bool TryMatch(byte[] next, out int delta, out int fixedTop, out int bodyEnd)
    {
        if (next == null || next.Length != previous.Length)
            throw new ArgumentException("Scanline dimensions changed.");
        delta = fixedTop = 0;
        bodyEnd = height;
        if (Error(previous, next, 0, 0, height, height) < .35)
            return true;
        int top, end, backTop, backEnd;
        int signed = DistinctShift(next, out top, out end);
        int forward = Math.Max(0, signed), backward = Math.Max(0, -signed);
        backTop = top;
        backEnd = end;
        if (signed == 0)
        {
            forward = Register(previous, next, out top, out end);
            backward = Register(next, previous, out backTop, out backEnd);
        }
        // Repeated rows can match in both directions. Never guess the sign.
        if ((forward == 0) == (backward == 0)) return false;
        delta = forward - backward;
        fixedTop = delta > 0 ? top : backTop;
        bodyEnd = delta > 0 ? end : backEnd;
        return true;
    }

    // The 96 sample columns can miss a thin grid line beside a sticky header.
    // Keep the cut inside the shared body, bounding the amount we re-copy on
    // every small movement. Leave TryMatch's reported fixed region unchanged.
    internal static int SeamInset(int top, int end, int delta)
    {
        return Math.Min(12, Math.Max(0, (end - top - Math.Abs(delta)) / 2));
    }

    static double Error(byte[] reference, byte[] next, int shift, int top, int end, int samples, int left = 0,
                        int right = RowBytes)
    {
        int n = 0;
        long sum = 0;
        int overlap = end - top - shift, step = Math.Max(1, overlap / samples);
        for (int y = top; y < end - shift; y += step)
        {
            int a = (shift + y) * RowBytes, b = y * RowBytes;
            for (int c = left; c < right; c++)
                sum += Math.Abs(reference[a + c] - next[b + c]);
            n += right - left;
        }
        return (double)sum / n;
    }
    static bool SameRow(byte[] reference, byte[] next, int y, int left, int right)
    {
        int start = y * RowBytes;
        for (int c = left; c < right; c++)
            if (Math.Abs(reference[start + c] - next[start + c]) > 1)
                return false;
        return true;
    }
    int FindShift(byte[] reference, byte[] next, int left, int right, out int top, out int end)
    {
        top = 0;
        end = height;
        while (top < end && SameRow(reference, next, top, left, right))
            top++;
        while (end > top && SameRow(reference, next, end - 1, left, right))
            end--;
        int minOverlap = Math.Max(20, (end - top) / 5), best = 0;
        double low = double.MaxValue, second = double.MaxValue;
        for (int shift = 1; shift <= end - top - minOverlap; shift++)
        {
            double e = Error(reference, next, shift, top, end, 60, left, right);
            if (e < low)
            {
                second = low;
                low = e;
                best = shift;
            }
            else if (e < second)
                second = e;
        }
        // A regular sampling stride can miss every transition of a repeated
        // row. Resolve close ties on all rows, including one-level color
        // differences after recomposition. Require a unique full-row match
        // and cap the search for repetitive textures.
        if (best > 0 && low <= 1 && second - low < .12)
        {
            int candidates = 0;
            double fullLow = double.MaxValue, fullSecond = double.MaxValue;
            for (int shift = 1; shift <= end - top - minOverlap; shift++)
            {
                if (Error(reference, next, shift, top, end, 60, left, right) - low >= .12) continue;
                if (++candidates > 8) return 0;
                double e = Error(reference, next, shift, top, end, height, left, right);
                if (e < fullLow)
                {
                    fullSecond = fullLow;
                    fullLow = e;
                    best = shift;
                }
                else if (e < fullSecond) fullSecond = e;
            }
            return fullLow <= 1 && fullSecond - fullLow >= .12 ? best : 0;
        }
        if (best == 0 || low > 3 || second - low < .12 ||
            Error(reference, next, best, top, end, height, left, right) > 3)
            return 0;
        return best;
    }
    int Register(byte[] reference, byte[] next, out int top, out int end)
    {
        int shift = FindShift(reference, next, 0, RowBytes, out top, out end);
        if (shift > 0)
            return shift;
        // A narrow animated element can spoil the full-width comparison. Only
        // accept a fallback offset when two disjoint bands independently agree.
        int votes = 0;
        top = 0;
        end = height;
        for (int band = 0; band < 3; band++)
        {
            int t, b;
            int step =
                FindShift(reference, next, 3 * (band * Columns / 3), 3 * ((band + 1) * Columns / 3), out t, out b);
            if (step == 0)
                continue;
            if (votes > 0 && step != shift)
                return 0;
            shift = step;
            votes++;
            top = Math.Max(top, t);
            end = Math.Min(end, b);
        }
        return votes >= 2 && end - top - shift >= 20 ? shift : 0;
    }
    // A repeating grid can give equally good average errors a whole row apart.
    // Count only unique scanlines in each band, so repeated icons, stripes and
    // blank backgrounds have no vote. Verify the winner over the moving body.
    int DistinctShift(byte[] next, out int top, out int end)
    {
        top = 0;
        end = height;
        int[] votes = new int[2 * height];
        int[] first = new int[votes.Length], last = new int[votes.Length];
        int winner = 0;
        for (int band = 0; band < 4; band++)
        {
            int left = band * RowBytes / 4;
            var rows = new Dictionary<ulong, int>();
            for (int y = 0; y < height; y++)
            {
                ulong hash = LineKey(previous, y, left);
                rows[hash] = rows.ContainsKey(hash) ? -1 : y;
            }
            var seen = new HashSet<ulong>();
            for (int y = 0; y < height; y++)
            {
                ulong hash = LineKey(next, y, left);
                int old;
                if (!rows.TryGetValue(hash, out old) || old < 0 || old == y || !seen.Add(hash)) continue;
                int slot = height + old - y;
                if (++votes[slot] == 1) first[slot] = y;
                last[slot] = y;
                if (votes[slot] > votes[winner]) winner = slot;
            }
        }
        if (votes[winner] < 8 || last[winner] - first[winner] < Math.Max(12, height / 12)) return 0;
        for (int i = 1; i < votes.Length; i++)
            if (i != winner && votes[i] * 2 >= votes[winner]) return 0;
        int delta = winner - height, distance = Math.Abs(delta);
        while (top < end && SameRow(previous, next, top, 0, RowBytes)) top++;
        while (end > top && SameRow(previous, next, end - 1, 0, RowBytes)) end--;
        if (end - top - distance < Math.Max(20, height / 5)) return 0;
        var a = delta > 0 ? previous : next;
        var b = delta > 0 ? next : previous;
        int good = 0;
        for (int band = 0; band < 4; band++)
            if (Error(a, b, distance, top, end, height, band * RowBytes / 4, (band+1) * RowBytes / 4) < 3) good++;
        return good >= 3 ? delta : 0;
    }
    static ulong LineKey(byte[] data, int y, int left)
    {
        ulong key = 14695981039346656037UL;
        int start = y * RowBytes + left;
        for (int i = start; i < start + RowBytes / 4; i++)
            key = unchecked((key ^ data[i]) * 1099511628211UL);
        return key;
    }
}
