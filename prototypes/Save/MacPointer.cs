using Avalonia;
using SkiaSharp;
using System.Runtime.InteropServices;

namespace FlyPin.Desktop;

internal static class MacPointer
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

    // AppKit reports the native target under the cursor independently of the
    // Avalonia input handlers. Query only the synthetic test window on CI.
    internal static void CheckTarget(nint window)
    {
        var point = GetPair(objc_getClass("NSEvent"), sel_registerName("mouseLocation"));
        var target = AtPoint(objc_getClass("NSWindow"),
            sel_registerName("windowNumberAtPoint:belowWindowWithWindowNumber:"), point, 0);
        var number = Send(window, sel_registerName("windowNumber"));
        Console.WriteLine($"AppKit pointer {point.X},{point.Y} top={target} expected={number}");
    }

    internal static (PixelPoint, SKBitmap)? Read(PixelRect target, int desktopWidth)
    {
        // CGEvent positions and AppKit hotspots are points. The screencapture
        // bitmap is in primary-display pixels, including the Retina scale.
        var evt = CGEventCreate(0);
        if (evt == 0) return null;
        var point = CGEventGetLocation(evt);
        CFRelease(evt);
        double scale = desktopWidth / CGDisplayBounds(CGMainDisplayID()).Size.X;
        int Px(double value) => (int)Math.Round(value * scale);
        if (!target.Contains(new PixelPoint(Px(point.X), Px(point.Y)))) return null;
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
        return (new PixelPoint(Px(point.X - hotspot.X) - target.X, Px(point.Y - hotspot.Y) - target.Y), bitmap);
    }
}
