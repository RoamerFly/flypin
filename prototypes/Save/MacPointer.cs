using Avalonia;
using SkiaSharp;
using System.Runtime.InteropServices;

namespace FlyPin.Desktop;

internal static partial class MacPointer
{
    private const string CG = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private const string Obj = "/usr/lib/libobjc.A.dylib";
    [StructLayout(LayoutKind.Sequential)] private struct Pair { public double X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Bounds { public Pair Origin, Size; }
    [DllImport(Obj)] private static extern nint objc_getClass(string name);
    [DllImport(Obj)] private static extern nint sel_registerName(string name);
    [DllImport(Obj, EntryPoint = "objc_msgSend")] private static extern nint Send(nint instance, nint selector);
    [DllImport(Obj, EntryPoint = "objc_msgSend")] private static extern Pair GetPair(nint instance, nint selector);
    [DllImport(Obj, EntryPoint = "objc_msgSend")] private static extern byte Responds(nint instance, nint selector, nint query);
    [DllImport(Obj, EntryPoint = "objc_msgSend")] private static extern nint GetImage(nint image, nint selector, nint rect, nint context, nint hints);
    [DllImport(CG)] private static extern uint CGMainDisplayID();
    [DllImport(CG)] private static extern Bounds CGDisplayBounds(uint display);
    [DllImport(CG)] private static extern nint CGEventCreate(nint source);
    [DllImport(CG)] private static extern Pair CGEventGetLocation(nint evt);
    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")] private static extern void CFRelease(nint obj);
    [DllImport(CG)] private static extern nint CGColorSpaceCreateDeviceRGB();
    [DllImport(CG)] private static extern void CGColorSpaceRelease(nint space);
    [DllImport(CG)] private static extern nint CGBitmapContextCreate(nint pixels, nuint width, nuint height,
        nuint bits, nuint stride, nint space, uint alpha);
    [DllImport(CG)] private static extern void CGContextDrawImage(nint context, Bounds bounds, nint image);
    [DllImport(CG)] private static extern void CGContextRelease(nint context);

    [DllImport(Obj, EntryPoint = "objc_msgSend")]
    private static extern nint AtPoint(nint instance, nint selector, Pair point, nint below);

    [DllImport(Obj, EntryPoint = "objc_msgSend")]
    private static extern void SetFrame(nint window, nint selector, Bounds frame, byte display);

    [DllImport(CG)] private static extern int CGGetActiveDisplayList(uint max, [Out] uint[] ids, out uint count);

    internal static PixelRect[] Displays(out PixelPoint? cursor)
    {
        cursor = null;
        var evt = CGEventCreate(0);
        if (evt != 0)
        {
            var mouse = CGEventGetLocation(evt);
            CFRelease(evt);
            cursor = new PixelPoint((int)Math.Floor(mouse.X),(int)Math.Floor(mouse.Y));
        }
        return ActiveDisplays();
    }

    internal static PixelRect[] ActiveDisplays()
    {
        uint[] ids = new uint[64];
        if (CGGetActiveDisplayList((uint)ids.Length,ids,out uint count)!=0) return [];
        return ids.Take((int)count).Select(CGDisplayBounds).Select(b =>
            new PixelRect((int)b.Origin.X,(int)b.Origin.Y,(int)b.Size.X,(int)b.Size.Y)).ToArray();
    }

    internal static void CoverDisplay(Avalonia.Controls.Window host, PixelRect area)
    {
        // Avalonia constrains the initial content size to the work area. Place
        // this borderless picker in screen points after AppKit orders it in.
        var window = NativeWindow(host);
        if (window == 0) return;
        var frame = new Bounds {
            Origin = new Pair { X = area.X, Y = CGDisplayBounds(CGMainDisplayID()).Size.Y - area.Bottom },
            Size = new Pair { X = area.Width, Y = area.Height }
        };
        SetFrame(window, sel_registerName("setFrame:display:"), frame, 1);
    }

    internal static bool ReceiverAt(nint number, int x, int y)
    {
        var size = CGDisplayBounds(CGMainDisplayID()).Size;
        var point = new Pair { X = size.X * x / 10, Y = size.Y * (10 - y) / 10 };
        return AtPoint(objc_getClass("NSWindow"),
            sel_registerName("windowNumberAtPoint:belowWindowWithWindowNumber:"), point, 0) == number;
    }

    // AppKit reports the native target under the cursor independently of the
    // Avalonia input handlers. Query only the synthetic test window on CI.
    internal static async Task<PixelPoint> VisibleSample(Avalonia.Controls.Window pin)
    {
        // AppKit may have activated a window before its first compositor update.
        // Require an actual exposed sample before posting any mouse event.
        var wait = System.Diagnostics.Stopwatch.StartNew();
        do
        {
            var number = Send(pin.TryGetPlatformHandle()!.Handle, sel_registerName("windowNumber"));
            var screen = CGDisplayBounds(CGMainDisplayID());
            var windows = objc_getClass("NSWindow");
            var query = sel_registerName("windowNumberAtPoint:belowWindowWithWindowNumber:");
            // Keep all candidates inside the opaque half of the known test image.
            foreach (double y in new[] { .4, .15, .27 })
            foreach (double x in new[] { .4, .1, .9, .25, .75, .6 })
            {
                var sample = pin.PointToScreen(new Point(pin.Bounds.Width * x, pin.Bounds.Height * y));
                var point = new Pair { X = sample.X, Y = screen.Size.Y - sample.Y };
                if (number > 0 && AtPoint(windows, query, point, 0) == number) return sample;
            }
            await Task.Delay(150);
        } while (wait.Elapsed < TimeSpan.FromSeconds(5));
        Console.WriteLine($"Pin not exposed: active={pin.IsActive}, bounds={pin.Bounds}, position={pin.Position}, scale={pin.RenderScaling}");
        throw new IOException("No exposed opaque sample on the test pin");
    }

    internal static void CheckTarget(nint window, bool nativeNumber)
    {
        var point = GetPair(objc_getClass("NSEvent"), sel_registerName("mouseLocation"));
        var target = AtPoint(objc_getClass("NSWindow"),
            sel_registerName("windowNumberAtPoint:belowWindowWithWindowNumber:"), point, 0);
        var number = nativeNumber ? window : Send(window, sel_registerName("windowNumber"));
        Console.WriteLine($"AppKit pointer {point.X},{point.Y} top={target} expected={number}");
        if (target != number) throw new IOException("Unexpected window at click target");
    }

    // PixelRect.Contains includes the far edge. A viewport with width W
    // has pixel offsets 0..W-1, matching the native Windows and X11 tests.
    internal static bool ContainsHotspot(PixelRect target, PixelPoint at) =>
        at.X >= target.X && at.X < target.Right && at.Y >= target.Y && at.Y < target.Bottom;

    internal static (PixelPoint, SKBitmap)? Read(PixelRect target, int desktopWidth, PixelRect? area)
        => Read(target, desktopWidth, area, out _);

    internal static (PixelPoint, SKBitmap)? Read(PixelRect target, int desktopWidth, PixelRect? area, out PixelPoint hotspotOffset)
    {
        hotspotOffset = default;
        // CGEvent positions and AppKit hotspots are points. The screencapture
        // bitmap uses pixels local to the selected display, including Retina scaling.
        var evt = CGEventCreate(0);
        if (evt == 0) return null;
        var point = CGEventGetLocation(evt);
        CFRelease(evt);
        point.X -= area?.X ?? 0;
        point.Y -= area?.Y ?? 0;
        double scale = desktopWidth / (area is { } bounds ? (double)bounds.Width : CGDisplayBounds(CGMainDisplayID()).Size.X);
        int Px(double value) => (int)Math.Round(value * scale);
        if (!ContainsHotspot(target,new PixelPoint(Px(point.X), Px(point.Y)))) return null;
        var cursorClass = objc_getClass("NSCursor");
        var selector = sel_registerName("currentSystemCursor");
        if (Responds(cursorClass, sel_registerName("respondsToSelector:"), selector) == 0) return null;
        var cursor = Send(cursorClass, selector);
        if (cursor == 0) return null;
        var hotspot = GetPair(cursor, sel_registerName("hotSpot"));
        var nsImage = Send(cursor, sel_registerName("image"));
        if (nsImage == 0) return null;
        var size = GetPair(nsImage, sel_registerName("size"));
        int w = Px(size.X), h = Px(size.Y);
        if (w is < 1 or > 512 || h is < 1 or > 512) return null;
        var cgImage = GetImage(nsImage, sel_registerName("CGImageForProposedRect:context:hints:"), 0, 0, 0);
        if (cgImage == 0) return null;
        var bitmap = new SKBitmap(w, h, SKColorType.Rgba8888, SKAlphaType.Premul);
        bitmap.Erase(SKColors.Transparent);
        var space = CGColorSpaceCreateDeviceRGB();
        var ctx = CGBitmapContextCreate(bitmap.GetPixels(), (nuint)w, (nuint)h, 8, (nuint)bitmap.RowBytes, space, 1);
        CGColorSpaceRelease(space);
        if (ctx == 0) { bitmap.Dispose(); return null; }
        CGContextDrawImage(ctx, new Bounds { Size = new Pair { X = w, Y = h } }, cgImage);
        CGContextRelease(ctx);
        int left = Px(point.X - hotspot.X), top = Px(point.Y - hotspot.Y);
        // Keep rounding identical to the drawn origin, including fractional hotspots on Retina.
        hotspotOffset = new PixelPoint(Px(point.X) - left, Px(point.Y) - top);
        return (new PixelPoint(left - target.X, top - target.Y), bitmap);
    }
}
