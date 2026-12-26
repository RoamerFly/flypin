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
        var sample = new byte[height * ScrollAlignment.RowBytes];
        var bits = b.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var row = new byte[width * 4];
            for (int y = 0; y < height; y++)
            {
                Marshal.Copy(IntPtr.Add(bits.Scan0, y * bits.Stride), row, 0, row.Length);
                ScrollAlignment.SampleRow(row, width, sample, y);
            }
        }
        finally
        {
            b.UnlockBits(bits);
        }
        return sample;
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
        int delta, top, end;
        if (!new ScrollAlignment(height, previous).TryMatch(next, out delta, out top, out end))
            return -1;
        if (delta == 0) return 0;
        int inset = ScrollAlignment.SeamInset(top, end, delta);
        top += inset;
        end -= inset;
        int start = ViewStart + delta;
        int bottom = start + height;
        int added = Math.Max(0, -start) + Math.Max(0, bottom - TotalHeight);
        CheckLimit(TotalHeight + added);

        if (trimReverse && delta < 0 && start >= 0)
        {
            ReplaceEdge(frame, false, TotalHeight - bottom + height - end, height - end);
            shortened = true;
        }
        else if (start < 0)
        {
            // Retain the leading fixed header once, from the new top viewport.
            ReplaceEdge(frame, true, top, top - start);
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
        MovingBack = delta < 0;
        previous = next;
        return Math.Abs(delta);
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
