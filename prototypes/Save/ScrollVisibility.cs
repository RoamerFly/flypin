using Avalonia;

namespace FlyPin.Desktop;

// Lock the visible surface only when centre and all four inset points agree.
// This is an occlusion check on an existing screen selection, never a grant
// to read the contents of a covered window or a separate capture source.
internal sealed class ScrollVisibility
{
    private readonly PixelPoint[] probes;
    private readonly Func<PixelPoint,nint> top;
    private readonly nint initial;

    internal ScrollVisibility(PixelRect area, Func<PixelPoint,nint> top)
    {
        this.top = top;
        int dx = Math.Min(16,area.Width/3), dy = Math.Min(16,area.Height/3);
        int left = area.X+dx, right = area.Right-dx-1, up = area.Y+dy, down = area.Bottom-dy-1;
        probes = [new(area.X+area.Width/2,area.Y+area.Height/2),new(left,up),new(right,up),
            new(left,down),new(right,down)];
        initial = top(probes[0]);
        if (initial != 0 && !probes.All(point => top(point) == initial)) initial = 0;
    }

    internal bool Visible() => initial == 0 || probes.All(point => top(point) == initial);
}

internal static partial class DesktopCapture
{
    internal static (ScrollVisibility? Guard,Action? Release) GuardScroll(PixelRect target)
    {
        if (UsesPortal) return default;
        if (OperatingSystem.IsWindows()) return (new(target,WindowsScrollWheel.WindowAt),null);
        if (OperatingSystem.IsMacOS()) return (new(target,MacPointer.ScrollWindowAt),null);
        if (!OperatingSystem.IsLinux()) return default;
        var display = XOpenDisplay(0);
        if (display == 0) return default;
        try
        {
            nint root = XDefaultRootWindow(display);
            // Ask about the root only. The child may be destroyed at any time.
            nint Top(PixelPoint point) => XTranslateCoordinates(display,root,root,point.X,point.Y,
                out _,out _,out var window) != 0 ? window : 0;
            return (new(target,Top), () => XCloseDisplay(display));
        }
        catch { XCloseDisplay(display); throw; }
    }
}

internal static partial class MacPointer
{
    internal static nint ScrollWindowAt(PixelPoint point)
    {
        var position = new Pair { X = point.X, Y = CGDisplayBounds(CGMainDisplayID()).Size.Y - point.Y };
        return AtPoint(objc_getClass("NSWindow"),sel_registerName("windowNumberAtPoint:belowWindowWithWindowNumber:"),position,0);
    }
}
