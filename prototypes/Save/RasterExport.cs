using FlyPin.Core;
using SkiaSharp;

namespace FlyPin.Desktop;

internal static class RasterExport
{
    // Skia owns the native storage behind the span throughout encoding.
    internal static byte[] Bmp(SKBitmap bitmap, CancellationToken token = default)
    {
        var bytes = RasterEncoder.Bmp(bitmap.GetPixelSpan(), bitmap.Width, bitmap.Height, bitmap.RowBytes, token);
        GC.KeepAlive(bitmap);
        return bytes;
    }

    internal static byte[] Tiff(SKBitmap bitmap, CancellationToken token = default)
    {
        var bytes = RasterEncoder.Tiff(bitmap.GetPixelSpan(), bitmap.Width, bitmap.Height, bitmap.RowBytes, token);
        GC.KeepAlive(bitmap);
        return bytes;
    }

    internal static SKBitmap ReadTiff(Stream file)
    {
        // Preserve the direct path for FlyPin's known single-strip layout.
        int w,h;
        try { (w,h) = RasterEncoder.ReadTiffHeader(file); }
        catch (IOException) { return new TiffImport(file).Decode(file); }
        DesktopCapture.CheckImageSize(w, h);
        var result = new SKBitmap(w, h, SKColorType.Rgba8888, SKAlphaType.Premul);
        try
        {
            RasterEncoder.ReadTiffPixels(file, result.GetPixelSpan(), w, h, result.RowBytes);
            return result;
        }
        catch { result.Dispose(); throw; }
    }
}
