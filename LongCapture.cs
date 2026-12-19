using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

// Match overlapping scanlines in the content area. Ambiguous matches leave the last good frame intact.
internal sealed class LongCapture : IDisposable
{
    readonly List<Bitmap> pieces = new List<Bitmap>();
    readonly int width, height;
    byte[] previous;
    internal int ViewStart { get; private set; }
    internal bool MovingBack { get; private set; }
    public int TotalHeight { get; private set; }
    const int Columns = 96;
    const int RowBytes = Columns * 3;
    public LongCapture(Bitmap first)
    {
        width = first.Width;
        height = first.Height;
        if (width < 32 || height < 40)
            throw new ArgumentException("长截图选区至少需要 32 × 40 像素。");
        CheckLimit(height);
        previous = Signature(first);
        pieces.Add(new Bitmap(first));
        TotalHeight = height;
    }
    void CheckLimit(int h)
    {
        if (h > 32000 || (long)h * width > 32000000)
            throw new InvalidOperationException("长图达到大小上限，请先完成并保存。");
    }
    byte[] Signature(Bitmap b)
    {
        var sample = new byte[height * RowBytes];
        var bits = b.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var row = new byte[width * 4];
            for (int y = 0; y < height; y++)
            {
                Marshal.Copy(IntPtr.Add(bits.Scan0, y * bits.Stride), row, 0, row.Length);
                for (int c = 0; c < Columns; c++)
                {
                    int i = 4 * ((c + 1) * (width - 1) / (Columns + 1));
                    int offset = y * RowBytes + c * 3;
                    sample[offset] = row[i];
                    sample[offset + 1] = row[i + 1];
                    sample[offset + 2] = row[i + 2];
                }
            }
        }
        finally
        {
            b.UnlockBits(bits);
        }
        return sample;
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
    // Preserve the original API used for forward-only captures.
    public int Append(Bitmap frame)
    {
        bool shortened;
        return Append(frame, false, out shortened);
    }
    public int Append(Bitmap frame, bool trimReverse, out bool shortened)
    {
        shortened = false;
        if (frame.Width != width || frame.Height != height)
            throw new ArgumentException("滚动区域尺寸已变化。");
        var next = Signature(frame);
        if (Error(previous, next, 0, 0, height, height) < .35)
            return 0;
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
        if ((forward == 0) == (backward == 0)) return -1;
        int start = ViewStart + forward - backward;
        int bottom = start + height;
        int added = Math.Max(0, -start) + Math.Max(0, bottom - TotalHeight);
        CheckLimit(TotalHeight + added);

        if (trimReverse && backward > 0 && start >= 0)
        {
            ReplaceEdge(frame, false, TotalHeight - bottom + height - backEnd, height - backEnd);
            shortened = true;
        }
        else if (start < 0)
        {
            // Retain the leading fixed header once, from the new top viewport.
            ReplaceEdge(frame, true, backTop, backTop - start);
            if (pointer.Handle != IntPtr.Zero)
                pointer.Position.Offset(pointerHorizontal ? -start : 0, pointerHorizontal ? 0 : -start);
            start = 0;
        }
        else if (bottom > TotalHeight)
        {
            ReplaceEdge(frame, false, height - end, height - end + added);
        }
        // Inside the covered range only the viewport moves. Continue matching
        // against the latest accepted frame, even when crossing the origin.
        ViewStart = start;
        MovingBack = backward > 0;
        previous = next;
        return forward + backward;
    }

    // Prepare both edge slices before changing any committed pixels.
    void ReplaceEdge(Bitmap frame, bool front, int remove, int insert)
    {
        int remaining = remove, count = 0, step = front ? 1 : -1;
        int index = front ? 0 : pieces.Count - 1;
        while (remaining > 0 && remaining >= pieces[index].Height)
        {
            remaining -= pieces[index].Height;
            count++;
            index += step;
        }
        Bitmap edge = null, partial = null;
        try
        {
            if (insert > 0)
                edge = frame.Clone(new Rectangle(0, front ? 0 : height - insert, width, insert), PixelFormat.Format32bppArgb);
            if (remaining > 0)
            {
                var source = pieces[index];
                partial = source.Clone(new Rectangle(0, front ? remaining : 0, width, source.Height - remaining),
                                       PixelFormat.Format32bppArgb);
                count++;
            }
            int first = front ? 0 : pieces.Count - count;
            for (int i = first; i < first + count; i++) pieces[i].Dispose();
            pieces.RemoveRange(first, count);
            if (partial != null) { pieces.Insert(first, partial); partial = null; }
            if (edge != null) { pieces.Insert(front ? 0 : pieces.Count, edge); edge = null; }
            TotalHeight += insert - remove;
        }
        finally
        {
            if (edge != null) edge.Dispose();
            if (partial != null) partial.Dispose();
        }
    }
    void Draw(Graphics g, int drawWidth, int drawHeight)
    {
        int y = 0;
        foreach (var part in pieces)
        {
            int next = y + part.Height;
            int destY = (int)((long)y * drawHeight / TotalHeight),
                bottom = (int)((long)next * drawHeight / TotalHeight);
            if (bottom > destY)
                g.DrawImage(part, new Rectangle(0, destY, drawWidth, bottom - destY), 0, 0, width, part.Height,
                            GraphicsUnit.Pixel);
            y = next;
        }
    }
    public Bitmap Preview(Size area, bool horizontal, bool showViewport = true)
    {
        float scale = Math.Min(1f, Math.Min((horizontal ? area.Height : area.Width) / (float)width,
                                            (horizontal ? area.Width : area.Height) / (float)TotalHeight));
        var b = new Bitmap(Math.Max(1, (int)(width * scale)), Math.Max(1, (int)(TotalHeight * scale)));
        using (var g = Graphics.FromImage(b))
        {
            Draw(g, b.Width, b.Height);
            using (var outline = new Pen(Color.DodgerBlue, 3)) g.DrawRectangle(outline, 0, 0, b.Width - 1, b.Height - 1);
            if (showViewport)
            {
                int top = (int)((long)ViewStart * b.Height / TotalHeight);
                int bottom = (int)((long)(ViewStart + height) * b.Height / TotalHeight);
                using (var pen = new Pen(Color.FromArgb(65, 213, 127), 3)) g.DrawRectangle(pen, 0, top, b.Width - 1, Math.Max(1, bottom - top - 1));
            }
        }
        if (horizontal)
            b.RotateFlip(RotateFlipType.Rotate270FlipNone);

        return b;
    }
    bool pointerHorizontal;
    CursorStamp.State pointer;
    IntPtr sourceCursor;
    [DllImport("user32")] static extern IntPtr CopyIcon(IntPtr icon);
    [DllImport("user32")] static extern bool DestroyIcon(IntPtr icon);

    internal void RememberPointer(CursorStamp.State state, Rectangle viewport, bool horizontal)
    {
        if (state.Handle != sourceCursor)
        {
            var owned = CopyIcon(state.Handle);
            if (owned == IntPtr.Zero) return;
            if (pointer.Handle != IntPtr.Zero) DestroyIcon(pointer.Handle);
            sourceCursor = state.Handle;
            pointer.Handle = owned;
        }
        pointerHorizontal = horizontal;
        int scroll = ViewStart;
        pointer.Position = new Point(state.Position.X - viewport.X + (horizontal ? scroll : 0),
                                     state.Position.Y - viewport.Y + (horizontal ? 0 : scroll));
    }
    internal void DrawPointer(Bitmap output)
    {
        if (pointer.Handle == IntPtr.Zero || !new Rectangle(Point.Empty, output.Size).Contains(pointer.Position)) return;
        var state = pointer;

        using (var stamp = CursorStamp.Sample(output, new Rectangle(Point.Empty, output.Size), state, true))
            if (stamp != null) stamp.Draw(output);
    }
    public Bitmap Finish()
    {
        var b = new Bitmap(width, TotalHeight, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(b))
        {
            g.CompositingMode = CompositingMode.SourceCopy;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            Draw(g, width, TotalHeight);
        }
        return b;
    }
    public void Dispose()
    {
        foreach (var p in pieces)
            p.Dispose();
        pieces.Clear();
        if (pointer.Handle != IntPtr.Zero) { DestroyIcon(pointer.Handle); pointer.Handle = IntPtr.Zero; }

    }
}
