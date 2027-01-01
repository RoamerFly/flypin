using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using System.Runtime.InteropServices;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    private Point? virtualFrom;
    private PixelRect[] expandedOutputs=[];
    private PixelRect? physicalBounds;

    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x,int y);
    [DllImport("libX11.so.6")] private static extern nint XOpenDisplay(nint name);
    [DllImport("libX11.so.6")] private static extern nint XDefaultRootWindow(nint display);
    [DllImport("libX11.so.6")] private static extern int XCloseDisplay(nint display);
    [DllImport("libX11.so.6")] private static extern int XWarpPointer(nint display,nint src,nint dest,
        int x,int y,uint width,uint height,int dx,int dy);
    [StructLayout(LayoutKind.Sequential)]
    private struct QuartzPoint { public double X, Y; }
    [DllImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")]
    private static extern int CGWarpMouseCursorPosition(QuartzPoint point);

    private static bool MovePointer(PixelPoint position)
    {
        try
        {
            if (OperatingSystem.IsWindows()) return SetCursorPos(position.X,position.Y);
            if (OperatingSystem.IsMacOS())
                return CGWarpMouseCursorPosition(new QuartzPoint { X = position.X, Y = position.Y }) == 0;
            if (!OperatingSystem.IsLinux() || DesktopCapture.UsesPortal) return false;
            nint connection = XOpenDisplay(0);
            if (connection == 0) return false;
            try { return XWarpPointer(connection,0,XDefaultRootWindow(connection),0,0,0,0,position.X,position.Y) != 0; }
            finally { XCloseDisplay(connection); }
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException) { return false; }
    }

    private static PixelPoint NudgePoint(PixelPoint p, PixelSize bounds, Key key, PixelRect[]? monitors = null)
    {
        var next = new PixelPoint(Math.Clamp(p.X+(key == Key.A ? -1 : key == Key.D ? 1 : 0),0,bounds.Width-1),
            Math.Clamp(p.Y+(key == Key.W ? -1 : key == Key.S ? 1 : 0),0,bounds.Height-1));
        // A combined frame can contain gaps between staggered monitors. Do
        // not sample a black filler pixel if the OS clamps the real pointer.
        if (monitors is { Length: > 0 } && !monitors.Any(m => DesktopCapture.HasPixel(m,next))) return p;
        return next;
    }

    private void NudgeCursor(Key key)
    {
        var area = ContentRect();
        if (area.Width <= 0 || area.Height <= 0 || !hasPointer || !area.Contains(cursor)) return;
        // Portal captures do not authorize desktop pointer movement. Keep an
        // exact source-pixel cursor until the next physical mouse movement.
        var physical = physicalBounds;
        // A single Retina point may contain several source pixels. Quartz
        // cannot represent the pixel step with an integer desktop warp.
        bool local = physical == null || DesktopCapture.UsesPortal ||
            OperatingSystem.IsMacOS() && physical.Value.Size != selectionSize;
        var size = local ? selectionSize : physical!.Value.Size;
        var point = SamplePoint(area, size);
        var monitors=combinedDisplay && size==selectionSize ? monitorAreas : null;
        var next=NudgePoint(point,size,key,monitors);
        if (expandedOutputs.Any(screen=>DesktopCapture.HasPixel(screen,point) &&
            DesktopCapture.HasPixel(screen,next) && point.X/2==next.X/2 && point.Y/2==next.Y/2))
            next=NudgePoint(next,size,key,monitors);
        if (combinedDisplay && !local && next==point) return;
        bool warped = !local && MovePointer(physical!.Value.Position + next);
        if (!warped) virtualFrom ??= cursor;
        else virtualFrom = null;
        cursor = new Point(area.X+(next.X+0.5)*area.Width/size.Width,area.Y+(next.Y+0.5)*area.Height/size.Height);
        if (moving != null) MoveCustom(cursor);
        else if (anchor == null && recalled == null && CanSnap) Hover(cursor);
        else if (ink is { Active: true } && recalled is PixelRect box)
        {
            if (ink.DrawingPath) ink.PreviewNode(InkPoint(box));
            else ink.Move(InkPoint(box));
        }
        InvalidateVisual();
    }

    private void DrawVirtualCursor(DrawingContext dc)
    {
        if (virtualFrom == null || !hasPointer) return;
        void Draw(Pen pen)
        {
            dc.DrawLine(pen,new Point(cursor.X-8,cursor.Y),new Point(cursor.X+8,cursor.Y));
            dc.DrawLine(pen,new Point(cursor.X,cursor.Y-8),new Point(cursor.X,cursor.Y+8));
        }
        Draw(new Pen(Brushes.White,3));
        Draw(new Pen(Brushes.Black,1));
    }
}
