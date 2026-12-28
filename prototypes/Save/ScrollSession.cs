using SkiaSharp;

namespace FlyPin.Desktop;

// Retain only newly uncovered rows. An unrelated frame must never replace
// the previous good signature: scrolling back into that overlap recovers.
internal sealed class ScrollSession
{
    private readonly bool horizontal;
    private readonly int width, height;
    private readonly LinkedList<byte[]> rows = new();
    private byte[] signature = [];
    private int origin;

    internal int Length => rows.Count;
    internal int Position => origin;
    internal bool HasScrolled => Length > height;
    internal int Span => height;
    internal int Cross => width;
    internal bool Horizontal => horizontal;

    internal ScrollSession(SKBitmap first, bool horizontal)
    {
        this.horizontal = horizontal;
        width = horizontal ? first.Height : first.Width;
        height = horizontal ? first.Width : first.Height;
        CheckSize(width,height);
        using var image = Orient(first, false);
        signature = Sample(image);
        Replace(image, false, 0, height);
    }

    internal static void CheckSize(int width,int length)
    {
        if (width < 32 || length < 40)
            throw new ArgumentException("选区太小，请按 F1 重新框选。垂直长截图至少 32 × 40 像素，水平至少 40 × 32 像素。");
        if (length > 32000 || (long)width * length > 32000000)
            throw new ScrollLimitException();
    }

    private SKBitmap Orient(SKBitmap image, bool reverse)
    {
        if (!horizontal) return image.Copy(SKColorType.Bgra8888);
        var result = new SKBitmap(image.Height, image.Width, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(result);
        canvas.Translate(reverse ? 0 : image.Height, reverse ? image.Width : 0);
        canvas.RotateDegrees(reverse ? -90 : 90);
        canvas.DrawBitmap(image, 0, 0);
        return result;
    }

    private byte[] Sample(SKBitmap image)
    {
        var samples = new byte[height * ScrollAlignment.RowBytes];
        var row = new byte[width * 4];
        var bytes = image.GetPixelSpan();
        for (int y = 0; y < height; y++)
        {
            bytes.Slice(y * image.RowBytes, row.Length).CopyTo(row);
            ScrollAlignment.SampleRow(row, width, samples, y);
        }
        return samples;
    }

    private void Replace(SKBitmap image, bool front, int remove, int insert)
    {
        var bytes = image.GetPixelSpan();
        var incoming = new byte[insert][];
        for (int i = 0; i < insert; i++)
        {
            int y = front ? insert - i - 1 : height - insert + i;
            incoming[i] = bytes.Slice(y * image.RowBytes, width * 4).ToArray();
        }
        for (int i = 0; i < remove; i++)
            if (front) rows.RemoveFirst(); else rows.RemoveLast();
        foreach (var row in incoming)
            if (front) rows.AddFirst(row); else rows.AddLast(row);
    }

    internal int? Append(SKBitmap frame, bool trim = false)
    {
        if (frame.Width != (horizontal ? height : width) || frame.Height != (horizontal ? width : height))
            throw new IOException("截图区域大小已改变，请重新选择。");
        using var image = Orient(frame, false);
        var next = Sample(image);
        if (!new ScrollAlignment(height, signature).TryMatch(next, out int delta, out int top, out int end))
            return null;
        if (delta == 0) return 0;
        int inset = ScrollAlignment.SeamInset(top, end, delta);
        int header = top + inset, footer = height - end + inset;
        int start = origin + delta;
        int beyond = start + height - Length;
        CheckSize(width,Length + Math.Max(0, -start) + Math.Max(0, beyond));
        if (trim && delta < 0 && start >= 0)
            Replace(image, false, footer - beyond, footer);
        else if (start < 0)
            Replace(image, true, header, header - start);
        else if (beyond > 0)
            Replace(image, false, footer, footer + beyond);
        origin = Math.Max(0, start);
        signature = next;
        return delta;
    }

    // Live preview samples the stitch directly. Never allocate a full-size
    // 32-megapixel export for each movement of the document.
    internal SKBitmap Thumbnail(int maxWidth,int maxHeight)
    {
        int w = horizontal ? Length : width, h = horizontal ? width : Length;
        double scale = Math.Min(1,Math.Min(maxWidth/(double)w, maxHeight/(double)h));
        int xCount = Math.Max(1,(int)Math.Round(w*scale));
        int yCount = Math.Max(1,(int)Math.Round(h*scale));
        var result = new SKBitmap(xCount,yCount,SKColorType.Bgra8888,SKAlphaType.Premul);
        var output = System.Runtime.InteropServices.MemoryMarshal.Cast<byte,uint>(result.GetPixelSpan());
        var row = rows.First!;
        int current = 0, along = horizontal ? xCount : yCount, across = horizontal ? yCount : xCount;
        for (int i = 0; i < along; i++)
        {
            int sample = (int)((i+.5)*Length/along);
            while (current < sample) { row = row.Next!; current++; }
            var pixels = System.Runtime.InteropServices.MemoryMarshal.Cast<byte,uint>(row.Value.AsSpan());
            for (int j = 0; j < across; j++)
            {
                int p = (int)((j+.5)*width/across);
                output[horizontal ? j*xCount+i : i*xCount+j] = pixels[horizontal ? width-1-p : p];
            }
        }
        result.NotifyPixelsChanged();
        return result;
    }

    internal SKBitmap Finish()
    {
        using var image = new SKBitmap(width, Length, SKColorType.Bgra8888, SKAlphaType.Premul);
        var pixels = image.GetPixelSpan();
        int y = 0;
        foreach (var row in rows) row.CopyTo(pixels.Slice(y++ * image.RowBytes));
        return Orient(image, true);
    }
}

internal sealed class ScrollLimitException() : IOException("长图达到大小上限，请先完成并保存。") { }

internal static class ImagePages
{
    internal const int Span = 1600;
    internal static byte[] Encode(SKBitmap image, bool horizontal, CancellationToken token = default)
    {
        using var stream = new MemoryStream();
        using var document = SKDocument.CreatePdf(stream) ?? throw new IOException("无法创建 PDF。");
        int length = horizontal ? image.Width : image.Height;
        for (int start = 0; start < length; start += Span)
        {
            token.ThrowIfCancellationRequested();
            int size = Math.Min(Span, length - start);
            var rect = horizontal ? SKRectI.Create(start, 0, size, image.Height)
                                  : SKRectI.Create(0, start, image.Width, size);
            using var slice = new SKBitmap();
            if (!image.ExtractSubset(slice, rect)) throw new IOException("无法生成 PDF 分片。");
            using var page = document.BeginPage(rect.Width, rect.Height);
            page.Clear(SKColors.White);
            page.DrawBitmap(slice, 0, 0);
            document.EndPage();
        }
        document.Close();
        return stream.ToArray();
    }
}
