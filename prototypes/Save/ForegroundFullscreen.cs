using System.Runtime.InteropServices;
using System.Text;

namespace FlyPin.Desktop;

internal static class ForegroundFullscreen
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { internal int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        internal int Size;
        internal Rect Bounds, Work;
        internal uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ClientOrigin { internal int X,Y; }

    [DllImport("user32")] private static extern bool GetClientRect(nint window,out Rect rect);
    [DllImport("user32")] private static extern bool ClientToScreen(nint window,ref ClientOrigin origin);
    [DllImport("user32")] private static extern nint GetForegroundWindow();
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder name, int count);
    [DllImport("user32")] private static extern bool IsIconic(nint window);
    [DllImport("user32")] private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32")] private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    [DllImport("user32")] private static extern bool GetWindowRect(nint window, out Rect bounds);
    [DllImport("dwmapi")] private static extern int DwmGetWindowAttribute(nint window, int attribute, out Rect rect, int size);

#if CLASSIC_NATIVE
    // A private, non-input Windows desktop has no OS foreground window.
    // Substitute only the test process's own source, not its client bounds.
    internal static Func<nint>? TestForegroundSource;
#endif

    // A maximized window with an auto-hidden taskbar may span the monitor.
    // Keep the original foreground only if the client (without its title bar)
    // covers that display. The pause-hotkey preference uses its own test.
    internal static bool KeepFocus()
    {
        try
        {
#if CLASSIC_NATIVE
            if (OperatingSystem.IsWindows() && TestForegroundSource is { } current)
            {
                nint source = current();
                return source != 0 && GetWindowThreadProcessId(source,out var pid) != 0 &&
                    pid == Environment.ProcessId && !IsIconic(source) && CoversMonitor(source,true);
            }
#endif
            if (OperatingSystem.IsLinux())
            {
                if (DesktopCapture.UsesPortal) return false;
                using var monitor = new X11Fullscreen();
                return monitor.IsActive();
            }
            return IsActive(requireClient:true);
        }
        catch (Exception) { return false; }
    }

    internal static bool IsActive() => IsActive(requireClient:false);

    private static bool IsActive(bool requireClient)
    {
        if (OperatingSystem.IsMacOS()) return MacPointer.ForegroundCoversDisplay();
        if (!OperatingSystem.IsWindows()) return false;
        return IsExternalFullscreen(GetForegroundWindow(),requireClient);
    }

    internal static bool IsExternalFullscreen(nint window, bool requireClient)
    {
        if (window == 0 || IsIconic(window) || GetWindowThreadProcessId(window, out var pid) == 0 ||
            pid == Environment.ProcessId) return false;
        var name = new StringBuilder(256);
        if (GetClassName(window, name, name.Capacity) == 0 ||
            name.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return false;

        return CoversMonitor(window,requireClient);
    }

    internal static bool CoversMonitor(nint window,bool requireClient)
    {
        var monitor = MonitorFromWindow(window, 0);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == 0 || !GetMonitorInfoW(monitor, ref info)) return false;
        // Exclude invisible resize borders. A maximized work area normally
        // stops at the taskbar, while a fullscreen app covers the monitor.
        if (DwmGetWindowAttribute(window, 9, out var rect, Marshal.SizeOf<Rect>()) != 0 &&
            !GetWindowRect(window, out rect)) return false;
        if (rect.Left > info.Bounds.Left || rect.Top > info.Bounds.Top ||
            rect.Right < info.Bounds.Right || rect.Bottom < info.Bounds.Bottom) return false;
        if (!requireClient) return true;
        ClientOrigin origin = default;
        return GetClientRect(window,out var client) && ClientToScreen(window,ref origin) &&
            origin.X <= info.Bounds.Left && origin.Y <= info.Bounds.Top &&
            (long)origin.X + client.Right >= info.Bounds.Right &&
            (long)origin.Y + client.Bottom >= info.Bounds.Bottom;
    }
}
