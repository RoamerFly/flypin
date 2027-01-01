using Avalonia;
using SkiaSharp;

namespace FlyPin.Desktop;

internal static class MediaRegionConfirmation
{
    private static bool Fits(PixelRect box, PixelSize frame) =>
        box.X >= 0 && box.Y >= 0 && box.Width >= 2 && box.Height >= 2 &&
        (long)box.X + box.Width <= frame.Width && (long)box.Y + box.Height <= frame.Height;

    internal static PixelRect Map(PixelSize previousFrame, PixelRect selected, PixelSize authorizedFrame)
    {
        if (!Fits(selected, previousFrame))
            throw new IOException("原选区超出截图范围，请重新框选。");
        if (authorizedFrame.Width < 2 || authorizedFrame.Height < 2)
            throw new IOException("本次授权的画面尺寸无效，请重新选择共享来源。");

        // Both rectangles use image pixels. The preview display's desktop
        // origin, DPI and letterboxing do not enter the frame-to-frame map.
        var original = new PixelRect(0, 0, previousFrame.Width, previousFrame.Height);
        var bounds = original.TransformTo(authorizedFrame)
            .Drag(selected.X, selected.Y, selected.Right, selected.Bottom);

        // Downscaling may round a narrow excluded edge away. Preserve at
        // least one pixel of each such margin instead of selecting the full frame.
        int left = selected.X == 0 ? 0 : Math.Max(1, bounds.X);
        int top = selected.Y == 0 ? 0 : Math.Max(1, bounds.Y);
        int right = selected.Right == previousFrame.Width ? authorizedFrame.Width
            : Math.Min(authorizedFrame.Width - 1, bounds.Right);
        int bottom = selected.Bottom == previousFrame.Height ? authorizedFrame.Height
            : Math.Min(authorizedFrame.Height - 1, bounds.Bottom);
        if (right - left < 2 || bottom - top < 2)
            throw new IOException("选区在授权画面中太小，请重新框选更大的区域。");
        return new PixelRect(left, top, right - left, bottom - top);
    }

    internal static async Task<PixelRect?> Confirm(SKBitmap authorized, PixelSize previousFrame,
        PixelRect selected, PixelRect display, CancellationToken token, bool scrollMonitor=false)
    {
        if (token.IsCancellationRequested) return null;
        if (display.Width <= 0 || display.Height <= 0 || authorized.GetPixels() == IntPtr.Zero)
            throw new IOException("无法预览本次授权的画面，请重新选择共享来源。");
        var actual = new PixelSize(authorized.Width, authorized.Height);
        var initial = Map(previousFrame, selected, actual);
        string prompt = $"请核对本次授权的实际画面和选区   ·   {actual.Width} × {actual.Height} px";
        try
        {
            // Even identical frame sizes can represent different windows.
            // Use the editable rectangle, without history or quick actions.
            var result = await RegionPicker.Select(authorized, display, revoked: token,
                initial: initial, mediaPrompt: prompt, scrollMonitor:scrollMonitor);
            if (token.IsCancellationRequested || result == null) return null;
            if (!Fits(result.Value, actual))
                throw new IOException("调整后的选区超出授权画面，请重新框选。");
            return result;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return null; }
    }
}
