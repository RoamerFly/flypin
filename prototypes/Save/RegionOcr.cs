using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using SkiaSharp;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    private bool reviewingText;
    private CancellationToken selectionToken;

    private SKBitmap ReadSelection(PixelRect bounds)
    {
        using var crop = new SKBitmap();
        using var snapshot = snapPixels == null ? new SKBitmap(image.PixelSize.Width, image.PixelSize.Height,
            SKColorType.Bgra8888, SKAlphaType.Premul) : null;
        if (snapshot != null)
        {
            using var buffer = new LockedFramebuffer(snapshot.GetPixels(), image.PixelSize, snapshot.RowBytes,
                new Vector(96,96), PixelFormat.Bgra8888, AlphaFormat.Premul, () => {});
            image.CopyPixels(buffer);
        }
        if (!(snapPixels ?? snapshot!).ExtractSubset(crop, SKRectI.Create(bounds.X,bounds.Y,bounds.Width,bounds.Height)))
            throw new IOException("无法读取选区。");
        using var masked = shape?.Apply(crop);
        var output = RenderSelection(masked ?? crop, ink?.InRegion(bounds) ?? []);
        if (shape == null) return output;
        using (output) return shape.Apply(output);
    }

    private async void ReviewText(Window owner, PixelRect selected)
    {
        if (reviewingText || selectionToken.IsCancellationRequested) return;
        reviewingText = true;
        try
        {
            using var snapshot = ReadSelection(selected);
            var result = await SaveWindow.PreviewSelectionText(owner,snapshot,selectionToken);
            if (selectionToken.IsCancellationRequested || !owner.IsVisible || owner.Content != surface) return;
            if (result == true) owner.Close();
            else if (result == null)
            {
                regionAction!(RegionAction.Ocr);
                confirm(selected);
            }
            else if (!passive) Focus();
        }
        catch (OperationCanceledException) when (selectionToken.IsCancellationRequested) { }
        catch (Exception error)
        {
            layerWarning = "无法识别选区。" + error.Message;
            InvalidateVisual();
        }
        finally { reviewingText = false; }
    }
}
