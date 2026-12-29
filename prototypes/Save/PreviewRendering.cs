using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private byte[]? encoded;
    private CancellationTokenSource? rendering;
    private Task pendingPreview = Task.CompletedTask;
    private readonly SemaphoreSlim renderSlot = new(1, 1);
    private sealed record PreviewSpec(int Width, int Height, int Rotation, string Extension,
        int Quality, bool Across, bool Unscaled, bool FlipX = false, bool FlipY = false)
    {
        internal bool Classic { get; init; }
        internal bool SinglePage { get; init; }
    }
    private PreviewSpec? comparisonSpec;
    private Bitmap? uncompressed;
    private CancellationTokenSource? comparing;

    private void ClearEncodingViews()
    {
        ShowAfterEncoding();
        EncodingViews.IsVisible = false;
        comparisonSpec = null;
        uncompressed?.Dispose();
        uncompressed = null;
    }

    private void ShowAfterEncoding()
    {
        comparing?.Cancel();
        comparing = null;
        BeforeEncoding.IsEnabled = true;
        BeforeEncoding.IsChecked = false;
        AfterEncoding.IsChecked = true;
        Preview.Source = preview;
    }

    // Only the displayed image changes. Saving, copying and pinning still use the encoded output.
    private async Task ShowBeforeEncoding()
    {
        if (comparisonSpec is not { } spec || source == null || closed || CropLayer.IsVisible) return;
        if (uncompressed == null)
        {
            if (comparing != null) return;
            using var request = new CancellationTokenSource();
            comparing = request;
            BeforeEncoding.IsChecked = false;
            BeforeEncoding.IsEnabled = false;
            var token = request.Token;
            try
            {
                await renderSlot.WaitAsync(token);
                try
                {
                    token.ThrowIfCancellationRequested();
                    using var held = new SKBitmap();
                    if (!source.ExtractSubset(held, new SKRectI(0, 0, source.Width, source.Height)))
                        throw new IOException("无法读取图片像素。");
                    var image = await Task.Run(() => BeforeCompression(held, spec), token);
                    if (token.IsCancellationRequested || CropLayer.IsVisible)
                    {
                        image.Dispose();
                        if (!token.IsCancellationRequested) ShowAfterEncoding();
                        return;
                    }
                    uncompressed = image;
                }
                finally { renderSlot.Release(); }
            }
            catch (Exception error)
            {
                if (!token.IsCancellationRequested)
                {
                    ShowAfterEncoding();
                    Report("无法预览编码前的图片。" + error.Message);
                }
                return;
            }
            finally
            {
                if (comparing == request)
                {
                    comparing = null;
                    BeforeEncoding.IsEnabled = true;
                }
            }
        }
        Preview.Source = uncompressed;
        BeforeEncoding.IsChecked = true;
        AfterEncoding.IsChecked = false;
    }

    // Allocate the comparison buffer only on demand and draw straight into it at export resolution.
    private static Bitmap BeforeCompression(SKBitmap source, PreviewSpec spec)
    {
        var output = new WriteableBitmap(new PixelSize(spec.Width, spec.Height), new Vector(96, 96),
            PixelFormat.Bgra8888, AlphaFormat.Premul);
        try
        {
            using var buffer = output.Lock();
            var info = new SKImageInfo(spec.Width, spec.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var surface = SKSurface.Create(info, buffer.Address, buffer.RowBytes)
                ?? throw new IOException("无法创建预览画布。");
            surface.Canvas.Clear(spec.Extension == ".jpg" ? SKColors.White : SKColors.Transparent);
            DrawView(source, surface.Canvas, spec);
            return output;
        }
        catch { output.Dispose(); throw; }
    }

    private void UpdatePreview()
    {
        rendering?.Cancel();
        CancelCrop();
        ClearEncodingViews();
        Save.IsEnabled = false;
        encoded = null;
        Estimate.Text = "";
        pendingPreview = Task.CompletedTask;
        if (closed || source == null || PixelsWide.Value == null || PixelsHigh.Value == null) return;
        try
        {
            if (invalidAspect) throw new ArgumentException("等比尺寸超出范围");
            var (width, height) = OutputSize();
            if (Format.SelectedIndex < 0) return;
            string extension = Extensions[Format.SelectedIndex];
            if (classicImageSave) CheckSaveSize(width,height,extension);
            else CheckSize(width,height);
            if (extension == ".jpg" && JpegQuality.Value is not (>= 1 and <= 100))
                throw new ArgumentException("请填写 1 到 100 之间的 JPEG 质量。");
            var spec = new PreviewSpec(width, height, rotation, extension,
                extension == ".jpg" ? (int)JpegQuality.Value!.Value : 100,
                scrollAxis.HasValue ? scrollAxis.Value ^ (rotation % 2 != 0) : width > height,
                width == OriginalWidth && height == OriginalHeight,flipX,flipY)
                { Classic = classicImageSave, SinglePage = classicImageSave && !scrollAxis.HasValue };
            Report(missingPlace == null ? "" : MissingNotice);
            int limit = extension == ".gif" ? 128000 : 512000;
            if (classicImageSave || width * height > limit || source.Width * source.Height > limit)
            {
                Estimate.Text = classicImageSave ? "正在计算文件大小…" : "正在生成预览…";
                pendingPreview = RenderLater(spec);
                // The classic dialog accepts Save while the size estimate is
                // pending. Its click and keyboard routes both await these bytes.
                if (classicImageSave && !loadingImage && !savingImage) Save.IsEnabled = true;
            }
            else ShowRendered(spec, RenderImage(source, spec, CancellationToken.None));
        }
        catch (Exception ex) { Report(ex.Message); }
    }

    private async Task RenderLater(PreviewSpec spec, Action? afterEncode = null)
    {
        using var request = new CancellationTokenSource();
        rendering = request;
        var token = request.Token;
        try
        {
            await Task.Delay(spec.Classic ? 350 : 80, token);
            await renderSlot.WaitAsync(token);
            try
            {
                token.ThrowIfCancellationRequested();
                // Hold the immutable pixel buffer while the editor can replace or dispose its own view.
                using var held = new SKBitmap();
                if (source == null || !source.ExtractSubset(held, new SKRectI(0, 0, source.Width, source.Height)))
                    throw new IOException("无法读取图片像素。");
                var result = await Task.Run(() =>
                {
                    var rendered = RenderImage(held, spec, token);
                    afterEncode?.Invoke();
                    return rendered;
                }, token);
                if (closed || token.IsCancellationRequested) result.Preview.Dispose();
                else ShowRendered(spec, result);
            }
            finally { renderSlot.Release(); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!closed && !token.IsCancellationRequested)
            {
                if (spec.Classic) Save.IsEnabled = false;
                Estimate.Text = "";
                Report(ex.Message);
            }
        }
        finally { if (rendering == request) rendering = null; }
    }

    private void ShowRendered(PreviewSpec spec, (Bitmap Preview, byte[] Bytes) result)
    {
        Preview.Source = result.Preview;
        preview?.Dispose();
        preview = result.Preview;
        if (!spec.Classic && editableBytes == null && spec.Extension is ".jpg" or ".gif")
        {
            comparisonSpec = spec;
            EncodingViews.IsVisible = true;
        }
        ZoomBar.IsVisible = true;
        LayoutPreview();
        encoded = result.Bytes;
        int pages = ((spec.Across ? spec.Width : spec.Height) + ImagePages.Span - 1) / ImagePages.Span;
        string label = spec.Extension == ".pdf" ? $"PDF · {pages} 页" : "输出";
        Estimate.Text = $"{label}   {spec.Width} × {spec.Height} px     {encoded.Length / 1024.0:F1} KB";
        if (spec.Classic)
        {
            UpdateSaveInfo();
            var bytes = encoded.Length >= 1048576 ? $"{encoded.Length/1048576d:0.00} MB" : $"{encoded.Length/1024d:0.00} KB";
            Estimate.Text = spec.Extension == ".pdf" ? (spec.SinglePage ? $"PDF · {spec.Width} × {spec.Height}" :
                $"PDF · {pages} 页 · {spec.Width} × {spec.Height}") : $"预计大小 {bytes}  ·  {spec.Width} × {spec.Height}";
        }
        if (editableBytes != null) Estimate.Text = $"可编辑副本   {editableBytes.Length / 1024.0:F1} KB";
        if (Message.Text == PendingPinNotice) Report("");
        Save.IsEnabled = !loadingImage && (!spec.Classic || !savingImage && !CropLayer.IsVisible);
    }

    private static (Bitmap Preview, byte[] Bytes) RenderImage(SKBitmap source, PreviewSpec size, CancellationToken token)
    {
        var (width, height, rotation, extension, _, across, _, mirrorX, mirrorY) = size;
        bool jpeg = extension == ".jpg", pdf = extension == ".pdf";
        token.ThrowIfCancellationRequested();
        // A full-size TIFF can read the same packed pixels as the preview.
        if (extension == ".tif" && rotation == 0 && !mirrorX && !mirrorY && size.Unscaled &&
            source.ColorType == SKColorType.Bgra8888 && source.RowBytes == width * 4 &&
            source.AlphaType is SKAlphaType.Premul or SKAlphaType.Opaque && source.ColorSpace is null or { IsSrgb: true })
        {
            var tiff = RasterExport.Tiff(source, token);
            token.ThrowIfCancellationRequested();
            return (size.Classic ? SavePreview(source,size) : CopyPreview(source), tiff);
        }
        using var bitmap = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(jpeg || pdf || extension == ".bmp" ? SKColors.White : SKColors.Transparent);
        DrawView(source,canvas,size);
        token.ThrowIfCancellationRequested();
        byte[] bytes;
        if (pdf) bytes = size.SinglePage ? SingleImagePdf(bitmap) : ImagePages.Encode(bitmap, across, token);
        else if (extension == ".bmp") bytes = RasterExport.Bmp(bitmap, token);
        else if (extension == ".tif") bytes = RasterExport.Tiff(bitmap, token);
        else if (extension == ".gif") bytes = StillGif.Encode(bitmap, token);
        else
        {
            // DrawView flushed the final pixels. Sharing this buffer with Skia
            // avoids an extra full raster (160 MB at 8000 x 5000) during encoding.
            bitmap.SetImmutable();
            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(jpeg ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Png,
                size.Quality);
            bytes = data?.ToArray() ?? throw new IOException("当前格式无法编码该尺寸，请缩小图片或切换格式。");
        }
        token.ThrowIfCancellationRequested();
        if (size.Classic) return (SavePreview(source,size),bytes);
        using var stream = new MemoryStream(bytes, writable: false);
        var next = jpeg || extension == ".gif" ? new Bitmap(stream) : CopyPreview(bitmap);
        return (next, bytes);
    }

    private static void DrawView(SKBitmap source,SKCanvas canvas,PreviewSpec size)
    {
        var (width,height,rotation,_,_,_,_,mirrorX,mirrorY) = size;
        canvas.Translate(width/2f, height/2f);
        canvas.Scale(mirrorX ? -1 : 1,mirrorY ? -1 : 1);
        canvas.RotateDegrees(rotation * 90);
        float w = (rotation % 2 == 0 ? width : height) / 2f;
        float h = (rotation % 2 == 0 ? height : width) / 2f;
        using var original = SKImage.FromBitmap(source);
        var sampling = size.Unscaled
            ? new SKSamplingOptions(SKFilterMode.Nearest)
            : new SKSamplingOptions(SKCubicResampler.Mitchell);
        canvas.DrawImage(original, new SKRect(-w, -h, w, h), sampling);
        canvas.Flush();
    }

    // OCR, codes and attachments use the selected view at source resolution.
    internal SKBitmap? CurrentPixels()
    {
        if (source == null) return null;
        if (!flipX && !flipY && rotation == 0)
        {
            var held = new SKBitmap();
            if (source.ExtractSubset(held,new SKRectI(0,0,source.Width,source.Height))) return held;
            held.Dispose();
            throw new IOException("无法读取当前图片。");
        }
        var result = new SKBitmap(OriginalWidth,OriginalHeight,SKColorType.Bgra8888,SKAlphaType.Premul);
        try
        {
            using (var canvas = new SKCanvas(result))
            {
                canvas.Clear(SKColors.Transparent);
                DrawView(source,canvas,new(OriginalWidth,OriginalHeight,rotation,"",100,false,true,flipX,flipY));
            }
            result.SetImmutable();
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    private static Bitmap CopyPreview(SKBitmap bitmap)
    {
        static Bitmap FromPremultipliedBgra(SKBitmap pixels) =>
            new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, pixels.GetPixels(),
                new PixelSize(pixels.Width, pixels.Height), new Vector(96, 96), pixels.RowBytes);

        if (bitmap.ColorType == SKColorType.Bgra8888 && bitmap.AlphaType == SKAlphaType.Premul)
            return FromPremultipliedBgra(bitmap);

        // The native decoder can return RGBA or straight alpha. Convert using
        // Skia's source format and stride before passing BGRA pixels to Avalonia.
        using var source = bitmap.PeekPixels() ?? throw new IOException("无法读取图片像素。");
        using var converted = new SKBitmap(bitmap.Width, bitmap.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        if (!source.ReadPixels(converted.Info, converted.GetPixels(), converted.RowBytes, 0, 0))
            throw new IOException("无法转换图片像素格式。");
        return FromPremultipliedBgra(converted);
    }
}
