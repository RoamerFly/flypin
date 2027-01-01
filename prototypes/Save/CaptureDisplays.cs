using Avalonia;
using Avalonia.Controls;
using System.Runtime.InteropServices;

namespace FlyPin.Desktop;

internal static partial class DesktopCapture
{
    [StructLayout(LayoutKind.Sequential)]
    private struct CursorLocation { public int X, Y; }

    [DllImport("user32")] private static extern bool GetCursorPos(out CursorLocation point);
    [DllImport(Xlib)] private static extern int XQueryPointer(nint display, nint window, out nint root, out nint child,
        out int rootX, out int rootY, out int windowX, out int windowY, out uint mask);

    [StructLayout(LayoutKind.Sequential)]
    private struct Monitor
    {
        public nuint Name;
        public int Primary, Automatic, Count, X, Y, Width, Height, MmWidth, MmHeight;
        public nint Outputs;
    }
    // X11 sends synthetic motion on ConfigureNotify. During an anchored
    // drag its window-relative coordinates can refer to an earlier position.
    internal sealed class X11GripPointer : IDisposable
    {
        private nint display = XOpenDisplay(0);
        internal PixelPoint? Read() => display != 0 &&
            XQueryPointer(display,XDefaultRootWindow(display),out _,out _,out int x,out int y,out _,out _,out _) != 0
                ? new PixelPoint(x,y) : null;
        public void Dispose()
        {
            if (display == 0) return;
            XCloseDisplay(display);
            display = 0;
        }
    }

    private const string RandR = "libXrandr.so.2";
    [DllImport(RandR)] private static extern int XRRQueryVersion(nint display, out int major, out int minor);
    [DllImport(RandR)] private static extern nint XRRGetMonitors(nint display, nint root, int active, out int count);
    [DllImport(RandR)] private static extern void XRRFreeMonitors(nint monitors);

    // Query monitor rectangles rather than output modes. An X11 desktop can
    // split one framebuffer into several independent RandR monitors.
    private static PixelRect[] XMonitors(nint display, nint root)
    {
        if (XRRQueryVersion(display, out var major, out var minor)==0 || major==1 && minor<5) return [];
        nint list = XRRGetMonitors(display, root, 1, out var count);
        if (list == 0) return [];
        try
        {
            var areas = new List<PixelRect>();
            for (int i=0; i<count; i++)
            {
                var m = Marshal.PtrToStructure<Monitor>(list+i*Marshal.SizeOf<Monitor>());
                if (m.Width>0 && m.Height>0) areas.Add(new PixelRect(m.X,m.Y,m.Width,m.Height));
            }
            return areas.ToArray();
        }
        finally { XRRFreeMonitors(list); }
    }

    // RandR 1.5 can change logical monitors without changing any output
    // modes or the framebuffer. Keep a single connection for this recording.
    internal sealed class X11RecordingLayout : IDisposable
    {
        private nint display;
        private readonly PixelRect[] original;
        internal X11RecordingLayout()
        {
            display = XOpenDisplay(0);
            if (display == 0) throw new IOException("无法连接 X11 桌面。");
            try { original = Read(); }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
            {
                original = [];
                Dispose();
            }
            catch { Dispose(); throw; }
        }

        private PixelRect[] Read() => XMonitors(display,XDefaultRootWindow(display))
            .OrderBy(r=>r.X).ThenBy(r=>r.Y).ThenBy(r=>r.Width).ThenBy(r=>r.Height).ToArray();
        internal bool Supported => original.Length > 0;
        private bool unchanged = true;
        internal bool Matches()
        {
            if (display == 0 || !Supported) return true;
            // A transient empty monitor list neither proves removal nor
            // authorizes resuming after a confirmed layout change.
            var current = Read();
            if (current.Length > 0) unchanged = original.SequenceEqual(current);
            return unchanged;
        }
        public void Dispose()
        {
            if (display == 0) return;
            XCloseDisplay(display);
            display = 0;
        }
    }

    internal static (PixelRect[] Areas, int Current) Displays(Screens screens, bool queryPointer = true) =>
        Displays(screens,out _,queryPointer);

    internal static (PixelRect[] Areas, int Current) Displays(Screens screens, out PixelPoint? pointer, bool queryPointer = true)
    {
        var primary = screens.Primary ?? screens.All.First();
        pointer = null;
        if (UsesPortal) return ([primary.Bounds],0);
        PixelPoint? cursor = null;
        var areas = screens.All.Select(s => s.Bounds).ToArray();
        if (OperatingSystem.IsWindows())
        {
            if (queryPointer && GetCursorPos(out var p)) cursor = new PixelPoint(p.X,p.Y);
        }
        else if (OperatingSystem.IsMacOS())
        {
            var native = queryPointer ? MacPointer.Displays(out cursor) : MacPointer.ActiveDisplays();
            if (native.Length>0) areas = native;
        }
        else if (OperatingSystem.IsLinux())
        {
            nint d = XOpenDisplay(0);
            if (d == 0) throw new IOException("无法连接 X11 桌面。");
            try
            {
                nint root = XDefaultRootWindow(d);
                if (queryPointer && XQueryPointer(d,root,out _,out _,out int x,out int y,out _,out _,out _)!=0)
                    cursor = new PixelPoint(x,y);
                var native = XMonitors(d,root);
                if (native.Length>0) areas = native;
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
            finally { XCloseDisplay(d); }
        }
        areas = areas.Distinct().OrderBy(s=>s.X).ThenBy(s=>s.Y).ToArray();
        pointer = cursor;
        int current = Array.FindIndex(areas, a => HasPixel(a,cursor ?? primary.Bounds.Position));
        return (areas, Math.Max(0,current));
    }

    // PixelRect.Contains includes the bottom and right edges, but those pixels
    // belong to the next monitor or to a gap outside this display.
    internal static bool HasPixel(PixelRect bounds, PixelPoint point) =>
        point.X >= bounds.X && point.X < bounds.Right && point.Y >= bounds.Y && point.Y < bounds.Bottom;

    internal static PixelRect Combined(PixelRect[] displays)
    {
        return FlyPin.Core.PixelBox.Bounds(displays.Select(d => d.Box()).ToArray()).Rect();
    }
}
