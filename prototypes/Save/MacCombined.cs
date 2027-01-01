using Avalonia;
using Avalonia.Threading;
using SkiaSharp;
using System.Runtime.InteropServices;

namespace FlyPin.Desktop;

internal static partial class MacPointer
{
    [DllImport(CG)] private static extern nint CGDisplayCopyDisplayMode(uint display);
    [DllImport(CG)] private static extern nuint CGDisplayModeGetPixelWidth(nint mode);
    [DllImport(CG)] private static extern nuint CGDisplayModeGetPixelHeight(nint mode);
    [DllImport(Obj, EntryPoint = "objc_msgSend")]
    private static extern byte SeparateSpaces(nint instance, nint selector);

    internal static bool IndependentSpaces =>
        SeparateSpaces(objc_getClass("NSScreen"),sel_registerName("screensHaveSeparateSpaces"))!=0;

    // Use the finest backing raster as the common coordinate space. Pixels
    // from lower-density screens occupy exact 2x2 blocks, without blending.
    internal static PixelSize? CombinedFrame(PixelRect[] displays) => CombinedFrame(displays,out _);

    internal static PixelSize? CombinedFrame(PixelRect[] displays,out PixelRect[] expanded)
    {
        expanded=[];
        if (!OperatingSystem.IsMacOS() || displays.Length < 2 || !Dispatcher.UIThread.CheckAccess()) return null;
        try
        {
            var screens = objc_getClass("NSScreen");
            var selector = sel_registerName("screensHaveSeparateSpaces");
            if (screens == 0 || Responds(screens, sel_registerName("respondsToSelector:"), selector) == 0) return null;
            var ids = new uint[64];
            if (CGGetActiveDisplayList((uint)ids.Length, ids, out var count) != 0 || count != displays.Length) return null;
            int scale = 0;
            var seen = new List<PixelRect>();
            var standard = new List<PixelRect>();
            foreach (var id in ids.Take((int)count))
            {
                var b = CGDisplayBounds(id);
                var rect = new PixelRect((int)b.Origin.X,(int)b.Origin.Y,(int)b.Size.X,(int)b.Size.Y);
                if (!displays.Contains(rect) || rect.Width < 1 || rect.Height < 1 ||
                    seen.Any(d => d.X < rect.Right && rect.X < d.Right && d.Y < rect.Bottom && rect.Y < d.Bottom))
                    return null;
                seen.Add(rect);
                var mode = CGDisplayCopyDisplayMode(id);
                if (mode == 0) return null;
                try
                {
                    int width = checked((int)CGDisplayModeGetPixelWidth(mode));
                    int height = checked((int)CGDisplayModeGetPixelHeight(mode));
                    int ratio = width / rect.Width;
                    if (ratio is not (1 or 2) || width != rect.Width * ratio || height != rect.Height * ratio)
                        return null;
                    if (ratio==1) standard.Add(rect);
                    scale=Math.Max(scale,ratio);
                }
                finally { CFRelease(mode); }
            }
            var area = DesktopCapture.Combined(displays);
            var frame = new PixelSize(checked(area.Width * scale),checked(area.Height * scale));
            DesktopCapture.CheckImageSize(frame.Width,frame.Height);
            if (scale==2) expanded=standard.OrderBy(r=>r.X).ThenBy(r=>r.Y).ToArray();
            return frame;
        }
        catch (Exception e) when (e is IOException or OverflowException or ArgumentException or
            DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    // Round outwards, including partially visible windows with a negative
    // local origin. Apply exactly the same transform at record confirmation.
    internal static PixelRect NativeBox(PixelRect box)
    {
        int x=box.X>>1, y=box.Y>>1;
        return new PixelRect(x,y,checked((int)(((long)box.X+box.Width+1)>>1)-x),
            checked((int)(((long)box.Y+box.Height+1)>>1)-y));
    }

    // Deliver a rectangle wholly on a 1x output at its native resolution.
    // Cross-display and annotated selections retain the common raster.
    internal static SKBitmap? NativeSelection(SKBitmap source,PixelRect desktop,PixelRect[] displays,
        PixelRect selection,out PixelRect screen,out PixelRect local)
    {
        screen=default;
        local=default;
        var size=new PixelSize(source.Width,source.Height);
        if (size.Width!=2*desktop.Width || size.Height!=2*desktop.Height) return null;
        if (CombinedFrame(displays,out var expanded)!=size)
            throw new IOException("屏幕布局或缩放已变化，请重新截图。");
        foreach (var display in expanded)
        {
            var box=DisplayPixels(desktop,size,display);
            if (box.Intersect(selection)!=selection) continue;
            screen=display;
            local=NativeBox(new PixelRect(selection.X-box.X,selection.Y-box.Y,selection.Width,selection.Height));
            using var tile=new SKBitmap();
            if (!source.ExtractSubset(tile,SKRectI.Create(box.X,box.Y,box.Width,box.Height)))
                throw new IOException("无法读取选区所在屏幕。");
            return tile.Resize(new SKImageInfo(display.Width,display.Height,tile.ColorType,tile.AlphaType),
                new SKSamplingOptions(SKFilterMode.Nearest)) ?? throw new IOException("无法恢复屏幕原始尺寸。");
        }
        return null;
    }

    // The same transform drives the bitmap copy, monitor-local toolbar,
    // original-window review and the media handoff, including negative origins.
    internal static PixelRect DisplayPixels(PixelRect area, PixelSize frame, PixelRect monitor) =>
        area.TransformTo(frame).Drag(monitor.X,monitor.Y,monitor.Right,monitor.Bottom).Rect();
}

internal static partial class DesktopCapture
{
    private static async Task<SKBitmap?> Mac(PixelRect region, bool fixture, CancellationToken token)
    {
        if (fixture) return await MacDisplay(region,true,token);
        var displays = MacPointer.ActiveDisplays();
        if (displays.Length < 2 || displays.Contains(region) || region != Combined(displays))
            return await MacDisplay(region,false,token);

        const string changed = "屏幕布局或缩放已变化，请切回单屏重新截图。";
        var size = MacPointer.CombinedFrame(displays,out var expanded) ?? throw new IOException(changed);
        var output = new SKBitmap(size.Width,size.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
        try
        {
            using var canvas = new SKCanvas(output);
            canvas.Clear(SKColors.Transparent);
            foreach (var display in displays)
            {
                token.ThrowIfCancellationRequested();
                // A single -m command returns only the main screen. Request
                // each original, then place it at an integer pixel offset.
                using var image = await MacDisplay(display,false,token);
                var dest = MacPointer.DisplayPixels(region,size,display);
                int factor=expanded.Contains(display) ? 2 : 1;
                if (image==null || image.Width*factor!=dest.Width || image.Height*factor!=dest.Height)
                    throw new IOException(changed);
                if (factor==1) canvas.DrawBitmap(image,dest.X,dest.Y);
                else
                {
                    using var tile=SKImage.FromBitmap(image);
                    canvas.DrawImage(tile,SKRect.Create(dest.X,dest.Y,dest.Width,dest.Height),
                        new SKSamplingOptions(SKFilterMode.Nearest));
                }
            }
            token.ThrowIfCancellationRequested();
            if (MacPointer.CombinedFrame(displays,out var current)!=size || !current.SequenceEqual(expanded))
                throw new IOException(changed);
            return output;
        }
        catch { output.Dispose(); throw; }
    }
}
