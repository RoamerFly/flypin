using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace FlyPin.Desktop;

internal static class PinInput
{
    [DllImport("user32", EntryPoint="GetWindowLongPtrW")] private static extern nint GetStyle(nint hwnd, int index);
    [DllImport("user32", EntryPoint="SetWindowLongPtrW", SetLastError=true)]
    private static extern nint SetStyle(nint hwnd, int index, nint value);
    [DllImport("/usr/lib/libobjc.A.dylib")] private static extern nint sel_registerName(string name);
    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint="objc_msgSend")] private static extern nint Send(nint receiver, nint selector);
    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint="objc_msgSend")] private static extern void Set(nint receiver, nint selector, byte flag);
    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint="objc_msgSend")] private static extern byte Get(nint receiver, nint selector);
    [DllImport("libX11.so.6")] private static extern nint XOpenDisplay(nint display);
    [DllImport("libX11.so.6")] private static extern int XCloseDisplay(nint display);
    [DllImport("libXext.so.6")] private static extern int XShapeQueryExtension(nint display, out int evt, out int error);
    [DllImport("libXext.so.6")] private static extern void XShapeCombineRectangles(nint d, nint w,
        int kind, int x, int y, nint rectangles, int count, int operation, int ordering);
    [DllImport("libXext.so.6")] private static extern void XShapeCombineMask(nint d, nint w,
        int kind, int x, int y, nint mask, int operation);

    internal static bool IsGnomeWayland(Window window) =>
        OperatingSystem.IsLinux() &&
        window.PlatformImpl?.GetType().Assembly.GetName().Name == "Avalonia.Wayland" &&
        (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "")
            .Split(':').Contains("GNOME", StringComparer.OrdinalIgnoreCase);

    [StructLayout(LayoutKind.Sequential)]
    private struct XRectangle
    {
        internal short X,Y;
        internal ushort Width,Height;
    }
    [DllImport("libXext.so.6",EntryPoint="XShapeCombineRectangles")]
    private static extern void SubtractRectangle(nint display,nint window,int kind,int x,int y,
        ref XRectangle rectangle,int count,int operation,int ordering);

    // Some X11 window managers raise a screen-sized drawing surface above
    // every other topmost window. Cut both the visible and hit-test area
    // of the controls out of that surface. Restore the full area on resume.
    internal static void SetPassThrough(Window pin, bool enabled, Avalonia.PixelRect? cutout = null)
    {
        var native = pin.TryGetPlatformHandle();
        var handle = native?.Handle ?? 0;
        string kind = native?.HandleDescriptor ?? "";
        if (OperatingSystem.IsWindows() && kind == "HWND" && handle != 0)
        {
            const int exStyle = -20, transparent = 0x20, layered = 0x80000;
            var style = GetStyle(handle, exStyle);
            var next = enabled ? style | transparent | layered : style & ~transparent;
            if (SetStyle(handle, exStyle, next) == 0 && Marshal.GetLastPInvokeError() != 0)
                throw new IOException("无法更新贴图窗口。");
            if (((GetStyle(handle, exStyle) & transparent) != 0) != enabled)
                throw new IOException("系统未应用鼠标穿透。");
            return;
        }
        if (OperatingSystem.IsMacOS() && handle != 0 && kind is "NSWindow" or "NSView")
        {
            var window = kind == "NSView" ? Send(handle, sel_registerName("window")) : handle;
            if (window == 0) throw new IOException("贴图窗口尚未就绪。");
            Set(window, sel_registerName("setIgnoresMouseEvents:"), enabled ? (byte)1 : (byte)0);
            if ((Get(window, sel_registerName("ignoresMouseEvents")) != 0) != enabled)
                throw new IOException("系统未应用鼠标穿透。");
            return;
        }
        if (OperatingSystem.IsLinux() && kind == "XID" && handle != 0)
        {
            var display = XOpenDisplay(0);
            if (display == 0) throw new IOException("无法连接 X11。");
            try
            {
                if (XShapeQueryExtension(display, out _, out _) == 0)
                    throw new IOException("当前 X11 不支持 Shape。");
                if (cutout is { } box)
                {
                    const int bounding=0, subtract=3;
                    XShapeCombineMask(display,handle,bounding,0,0,0,0);
                    if (box.Width>0 && box.Height>0)
                    {
                        var rect=new XRectangle { Width=checked((ushort)box.Width),Height=checked((ushort)box.Height) };
                        SubtractRectangle(display,handle,bounding,box.X,box.Y,ref rect,1,subtract,0);
                    }
                }
                if (enabled) XShapeCombineRectangles(display, handle, 2, 0, 0, 0, 0, 0, 0);
                else XShapeCombineMask(display, handle, 2, 0, 0, 0, 0);
            }
            finally { XCloseDisplay(display); }
            return;
        }
        // M1 only. Avalonia 12.2.2 exposes this operation publicly for popups
        // but not for independent Wayland windows. Use the managed proxy so
        // the owning event thread applies the input region.
        var implementation = pin.PlatformImpl;
        if (implementation?.GetType().Assembly.GetName().Name == "Avalonia.Wayland")
        {
            var property = implementation.GetType().GetProperty("SurfaceProxy",
                BindingFlags.NonPublic | BindingFlags.Instance);
            var proxy = property?.GetValue(implementation);
            var method = proxy?.GetType().GetMethod("SetHitTestVisible", [typeof(bool)]);
            if (method != null) { method.Invoke(proxy, [!enabled]); return; }
        }
        throw new NotSupportedException($"当前窗口不支持鼠标穿透。{kind}");
    }
}
