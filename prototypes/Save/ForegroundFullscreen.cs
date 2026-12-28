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

    [DllImport("user32")] private static extern nint GetForegroundWindow();
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder name, int count);
    [DllImport("user32")] private static extern bool IsIconic(nint window);
    [DllImport("user32")] private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32")] private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    [DllImport("user32")] private static extern bool GetWindowRect(nint window, out Rect bounds);
    [DllImport("dwmapi")] private static extern int DwmGetWindowAttribute(nint window, int attribute, out Rect rect, int size);

    internal static bool IsActive()
    {
        if (OperatingSystem.IsMacOS()) return MacPointer.ForegroundCoversDisplay();
        if (!OperatingSystem.IsWindows()) return false;
        var window = GetForegroundWindow();
        if (window == 0 || IsIconic(window) || GetWindowThreadProcessId(window, out var pid) == 0 ||
            pid == Environment.ProcessId) return false;
        var name = new StringBuilder(256);
        if (GetClassName(window, name, name.Capacity) == 0 ||
            name.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return false;

        var monitor = MonitorFromWindow(window, 0);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == 0 || !GetMonitorInfoW(monitor, ref info)) return false;
        // Exclude invisible resize borders. A maximized work area normally
        // stops at the taskbar, while a fullscreen app covers the monitor.
        if (DwmGetWindowAttribute(window, 9, out var rect, Marshal.SizeOf<Rect>()) != 0 &&
            !GetWindowRect(window, out rect)) return false;
        return rect.Left <= info.Bounds.Left && rect.Top <= info.Bounds.Top &&
               rect.Right >= info.Bounds.Right && rect.Bottom >= info.Bounds.Bottom;
    }
}
