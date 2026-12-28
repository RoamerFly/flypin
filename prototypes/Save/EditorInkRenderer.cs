using Avalonia;
using FlyPin.Core;
using SkiaSharp;

namespace FlyPin.Desktop;

internal static class EditorInkRenderer
{
    private static void CheckSource(SKBitmap source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Handle == IntPtr.Zero || source.GetPixels() == IntPtr.Zero)
            throw new IOException("无法读取标注原图。");
        DesktopCapture.CheckImageSize(source.Width, source.Height);
    }

    internal static SKBitmap Render(SKBitmap source, PinMark[] marks)
    {
        CheckSource(source);
        int width = source.Width, height = source.Height;
        if (!AnnotationData.ValidLayers(marks, width, height))
            throw new InvalidDataException("标注内容无效或超出原图范围。");

        // Composite edits the raster in place, including direct BGRA writes for
        // mosaic. Never share storage with the original or an editor undo entry.
        var result = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        try
        {
            using var pixels = source.PeekPixels() ?? throw new IOException("无法读取标注原图。");
            if (!pixels.ReadPixels(result.Info, result.GetPixels(), result.RowBytes, 0, 0))
            {
                // Skia restricts direct readback conversions for gray and alpha-only images.
                using var image = SKImage.FromBitmap(source) ?? throw new IOException("无法转换标注原图。");
                using var canvas = new SKCanvas(result);
                using var paint = new SKPaint { BlendMode = SKBlendMode.Src };
                canvas.DrawImage(image, 0, 0, paint);
            }
            else result.NotifyPixelsChanged();
            if (marks.Length != 0) PinMark.Composite(result, new PixelRect(0, 0, width, height), marks);
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    internal static byte[] Png(SKBitmap source)
    {
        CheckSource(source);
        using var data = source.Encode(SKEncodedImageFormat.Png, 100)
            ?? throw new IOException("无法将可编辑副本编码为 PNG。");
        if (data.Size <= 0 || data.Size > 144L * 1024 * 1024)
            throw new IOException("可编辑副本的图片大小超出范围。");
        return data.ToArray();
    }
}
