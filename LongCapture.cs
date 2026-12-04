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
    Bitmap lastFrame;
    int lastStart;
    public int TotalHeight { get; private set; }
    const int Columns = 40;
    const int RowBytes = Columns * 3;
    public LongCapture(Bitmap first)
    {
        width = first.Width;
        height = first.Height;
        if (width < 32 || height < 40)
            throw new ArgumentException("长截图选区至少需要 32 × 40 像素。");
        CheckLimit(height);
        previous = Signature(first);
        lastFrame = new Bitmap(first);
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
        int top, end;
        int best = Register(previous, next, out top, out end);
        if (best == 0)
        {
            if (!trimReverse || TotalHeight == height)
                return -1;
            int back = Register(next, previous, out top, out end);
            if (back == 0 || back > TotalHeight - height)
                return -1;
            int newStart = top + back + (end - top - back) / 2;
            int keep = TotalHeight - height - back + newStart;
            var replacement = new Bitmap(frame);
            try
            {
                SetPrefixLength(keep);
            }
            catch
            {
                replacement.Dispose();
                throw;
            }
            lastFrame.Dispose();
            lastFrame = replacement;
            previous = next;
            lastStart = newStart;
            TotalHeight -= back;
            shortened = true;
            return back;
        }
        CheckLimit(TotalHeight + best);
        // Commit only up to a seam inside the moving overlap. The final viewport
        // supplies the trailing fixed bar, and the first viewport supplies the leading one.
        // Prefer pixels already captured if the overlap repaints between frames.
        int seam = end;
        if (lastStart > seam)
            return -1;
        var nextFrame = new Bitmap(frame);
        try
        {
            if (seam > lastStart)
                pieces.Add(
                    lastFrame.Clone(new Rectangle(0, lastStart, width, seam - lastStart), PixelFormat.Format32bppArgb));
        }
        catch
        {
            nextFrame.Dispose();
            throw;
        }
        lastFrame.Dispose();
        lastFrame = nextFrame;
        lastStart = seam - best;
        TotalHeight += best;
        previous = next;
        return best;
    }
    // Committed pieces form the prefix before the pending viewport. A backwards
    // scroll may cut through a piece or move the seam into the pending viewport.
    void SetPrefixLength(int keep)
    {
        int committed = TotalHeight - height + lastStart;
        if (keep > committed)
        {
            pieces.Add(
                lastFrame.Clone(new Rectangle(0, lastStart, width, keep - committed), PixelFormat.Format32bppArgb));
            return;
        }
        int top = 0, index = 0;
        while (index < pieces.Count && top + pieces[index].Height <= keep)
        {
            top += pieces[index].Height;
            index++;
        }
        Bitmap partial = top < keep
                             ? pieces[index].Clone(new Rectangle(0, 0, width, keep - top), PixelFormat.Format32bppArgb)
                             : null;
        for (int i = index; i < pieces.Count; i++)
            pieces[i].Dispose();
        pieces.RemoveRange(index, pieces.Count - index);
        if (partial != null)
            pieces.Add(partial);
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
        int tail = (int)((long)y * drawHeight / TotalHeight);
        if (tail < drawHeight)
            g.DrawImage(lastFrame, new Rectangle(0, tail, drawWidth, drawHeight - tail), 0, lastStart, width,
                        height - lastStart, GraphicsUnit.Pixel);
    }
    public Bitmap Preview(Size area, bool horizontal)
    {
        float scale = Math.Min(1f, Math.Min((horizontal ? area.Height : area.Width) / (float)width,
                                            (horizontal ? area.Width : area.Height) / (float)TotalHeight));
        var b = new Bitmap(Math.Max(1, (int)(width * scale)), Math.Max(1, (int)(TotalHeight * scale)));
        using (var g = Graphics.FromImage(b))
        {
            Draw(g, b.Width, b.Height);
            int top = (int)((long)(TotalHeight - height) * b.Height / TotalHeight);
            using (var pen = new Pen(Aurora.Mint)) g.DrawRectangle(pen, 0, top, b.Width - 1, b.Height - top - 1);
        }
        if (horizontal)
            b.RotateFlip(RotateFlipType.Rotate270FlipNone);
        return b;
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
        lastFrame.Dispose();
    }
}
