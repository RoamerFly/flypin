using Avalonia;
using FlyPin.Core;
using SkiaSharp;

namespace FlyPin.Desktop;

internal sealed partial record LegacyReview
{
    internal ReviewDiff Difference(CancellationToken cancel)
    {
        Verify();
        using var zip = Open(Path);
        var info = Metadata(zip);
        var first = Decode(zip, info, false);
        cancel.ThrowIfCancellationRequested();
        var second = Decode(zip, info, true);
        return new ReviewDiff(first.Png, second.Png, first.Marks, (DateTime?)info.Element("Repeated"), cancel);
    }
}

internal sealed class ReviewDiff
{
    internal readonly byte[] Before, After;
    internal readonly PinMark[] Marks;
    internal readonly PixelSize Size;
    internal readonly DateTime? Repeated;
    private readonly PixelDifference difference;

    private static SKBitmap Read(byte[] png, SKAlphaType alpha = SKAlphaType.Unpremul)
    {
        using var codec = SKCodec.Create(new MemoryStream(png)) ?? throw new IOException("图片解码失败。");
        DesktopCapture.CheckImageSize(codec.Info.Width, codec.Info.Height);
        var image = new SKBitmap(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, alpha);
        try
        {
            if (codec.GetPixels(image.Info, image.GetPixels()) != SKCodecResult.Success)
                throw new IOException("图片数据不完整。");
            return image;
        }
        catch { image.Dispose(); throw; }
    }

    internal ReviewDiff(byte[] before, byte[] after, PinMark[] marks, DateTime? repeated, CancellationToken cancel)
    {
        (Before, After, Marks, Repeated) = (before, after, marks, repeated);
        using var a = Read(before);
        using var b = Read(after);
        Size = new(a.Width, a.Height);
        if (a.Width != b.Width || a.Height != b.Height) throw new InvalidDataException("复拍图尺寸不一致。");
        var exclusions = marks.Where(m => m.Tool == PinTool.Ignore).Select(mark =>
        {
            var p = mark.Points[0];
            var q = mark.Points[^1];
            return new PixelBox((int)Math.Min(p.X,q.X), (int)Math.Min(p.Y,q.Y),
                (int)Math.Abs(q.X-p.X), (int)Math.Abs(q.Y-p.Y));
        });
        difference = new PixelDifference(a.Width, a.Height, a.GetPixelSpan(), b.GetPixelSpan(), exclusions, cancel);
    }

    internal PixelRect[] Regions(IReadOnlyList<PixelRect> masks, CancellationToken cancel)
    {
        var boxes = masks.Select(m => m.Box()).ToArray();
        return Array.ConvertAll(difference.Regions(boxes, cancel),
            b => b.Rect());
    }

    internal byte[] Highlight(PixelRect[] regions)
    {
        if (regions.Length == 0) return After;
        using var bitmap = Read(After, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);
        using var fill = new SKPaint { Color = new SKColor(255,174,0,55) };
        using var line = new SKPaint { Color = SKColors.DarkOrange, Style = SKPaintStyle.Stroke, StrokeWidth = 1 };
        foreach (var area in regions)
        {
            canvas.DrawRect(area.X, area.Y, area.Width, area.Height, fill);
            canvas.DrawRect(area.X + .5f, area.Y + .5f, area.Width - 1, area.Height - 1, line);
        }
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
