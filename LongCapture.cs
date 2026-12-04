using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

// Match overlapping scanlines in the content area. Ambiguous matches leave the last good frame intact.
internal sealed class LongCapture : IDisposable
{
    readonly List<Bitmap> pieces = new List<Bitmap>();
    readonly int width, height;
    byte[] previous;
    public int TotalHeight { get; private set; }
    const int Columns = 40;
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
        var sample = new byte[height * Columns];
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
                    sample[y * Columns + c] = (byte)((row[i] * 3 + row[i + 1] * 6 + row[i + 2] * 7) / 16);
                }
            }
        }
        finally
        {
            b.UnlockBits(bits);
        }
        return sample;
    }
    double Error(byte[] next, int shift, int samples)
    {
        int n = 0;
        long sum = 0;
        int overlap = height - shift, step = Math.Max(1, overlap / samples);
        for (int y = 0; y < overlap; y += step)
        {
            int a = (shift + y) * Columns, b = y * Columns;
            for (int c = 0; c < Columns; c++)
                sum += Math.Abs(previous[a + c] - next[b + c]);
            n += Columns;
        }
        return (double)sum / n;
    }
    // 0 = same screen, -1 = no reliable overlap, positive = new pixels.
    public int Append(Bitmap frame)
    {
        if (frame.Width != width || frame.Height != height)
            throw new ArgumentException("滚动区域尺寸已变化。");
        var next = Signature(frame);
        if (Error(next, 0, height) < .35)
            return 0;
        int minOverlap = Math.Max(24, height / 5), best = 0;
        double low = double.MaxValue, second = double.MaxValue;
        for (int shift = 1; shift <= height - minOverlap; shift++)
        {
            double e = Error(next, shift, 60);
            if (e < low)
            {
                second = low;
                low = e;
                best = shift;
            }
            else if (e < second)
                second = e;
        }
        if (best == 0 || low > 3 || second - low < .12 || Error(next, best, height) > 3)
            return -1;
        CheckLimit(TotalHeight + best);
        pieces.Add(frame.Clone(new Rectangle(0, height - best, width, best), PixelFormat.Format32bppArgb));
        TotalHeight += best;
        previous = next;
        return best;
    }
    public Bitmap Finish()
    {
        var b = new Bitmap(width, TotalHeight, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(b))
        {
            int y = 0;
            foreach (var part in pieces)
            {
                g.DrawImageUnscaled(part, 0, y);
                y += part.Height;
            }
        }
        return b;
    }
    public void Dispose()
    {
        foreach (var p in pieces)
            p.Dispose();
        pieces.Clear();
    }
}
