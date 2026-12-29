using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;

namespace FlyPin.Desktop;

internal sealed class WindowsScrollWheel : IScrollWheel
{
    private const uint VerticalWheel = 0x020A, HorizontalWheel = 0x020E;
    private const uint Block = 1, AbortIfHung = 2, ErrorOnExit = 0x20;

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct ScreenPoint(int x, int y)
    {
        public readonly int X = x;
        public readonly int Y = y;
    }

    [DllImport("user32")] private static extern nint WindowFromPhysicalPoint(ScreenPoint point);
    [DllImport("user32")] private static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32")] private static extern bool IsWindowEnabled(nint window);
    [DllImport("user32")] private static extern bool IsIconic(nint window);
    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint window, StringBuilder name, int size);
    [DllImport("user32", ExactSpelling = true)]
    private static extern nint SendMessageTimeoutW(nint window, uint message, nuint wParam, nint lParam,
        uint flags, uint milliseconds, out nuint result);

    private readonly record struct Target(nint Window, uint ProcessId, uint ThreadId);
    internal static nint WindowAt(PixelPoint point) =>
        GetAncestor(WindowFromPhysicalPoint(new ScreenPoint(point.X,point.Y)),2);
    private readonly ScreenPoint point;
    private readonly (Target Root, Target Child) initial;
    private readonly object gate = new();
    private bool stopped;
    private volatile bool disposed;

    internal WindowsScrollWheel(PixelPoint center)
    {
        // Both wheel messages pack signed screen coordinates into two 16-bit words.
        if (center.X is < short.MinValue or > short.MaxValue || center.Y is < short.MinValue or > short.MaxValue)
            throw new IOException("选区中心超出 Windows 滚轮坐标范围，请改用手动滚动。");
        point = new(center.X, center.Y);
        initial = Resolve();
        var name = new StringBuilder(256);
        if (GetClassName(initial.Root.Window, name, name.Capacity) == 0 ||
            name.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
            throw new IOException("无法自动滚动桌面或任务栏，请选择应用窗口。");
        CheckApplication(initial.Root.ProcessId);
        if (initial.Child.ProcessId != initial.Root.ProcessId) CheckApplication(initial.Child.ProcessId);
    }

    private static void CheckApplication(uint pid)
    {
        try
        {
            using var process = Process.GetProcessById((int)pid);
            if (process.ProcessName.Equals("FlyPin", StringComparison.OrdinalIgnoreCase) ||
                process.ProcessName.StartsWith("FlyPin.", StringComparison.OrdinalIgnoreCase))
                throw new IOException("不能自动滚动 FlyPin 自身的窗口。");
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            throw new IOException("无法确认滚动目标，请改用手动滚动。", error);
        }
    }

    private static Target Identify(nint window)
    {
        if (window == 0 || !IsWindowVisible(window) || !IsWindowEnabled(window))
            throw new IOException("选区中心没有可滚动的窗口，自动滚动已停止。");
        uint thread = GetWindowThreadProcessId(window, out uint pid);
        if (thread == 0 || pid == 0 || pid == Environment.ProcessId)
            throw new IOException("滚动目标已失效或被 FlyPin 遮挡，自动滚动已停止。");
        return new(window, pid, thread);
    }

    private (Target Root, Target Child) Resolve()
    {
        var child = Identify(WindowFromPhysicalPoint(point));
        var root = Identify(GetAncestor(child.Window, 2)); // GA_ROOT
        if (IsIconic(root.Window)) throw new IOException("目标窗口已最小化，自动滚动已停止。");
        return (root, child);
    }

    public void Step(bool horizontal, int direction)
    {
        if (direction is not (1 or -1)) throw new ArgumentOutOfRangeException(nameof(direction));
        lock (gate)
        {
            if (disposed || stopped) throw new IOException("自动滚动已停止，请重新开启。");
            // Keep failures terminal, even if the original window becomes visible again.
            stopped = true;
            if (Resolve() != initial)
                throw new IOException("选区中心的窗口已变更或被遮挡，自动滚动已停止。");
            int delta = direction * (horizontal ? 120 : -120);
            nuint wheel = unchecked((uint)(delta << 16));
            nint position = (point.X & 0xffff) | (point.Y << 16);
            if (disposed) throw new ObjectDisposedException(nameof(WindowsScrollWheel));
            if (SendMessageTimeoutW(initial.Child.Window, horizontal ? HorizontalWheel : VerticalWheel,
                    wheel, position, Block | AbortIfHung | ErrorOnExit, 150, out _) == 0)
                throw new IOException("目标窗口未响应或不允许滚动，请改用手动滚动。");
            stopped = false;
        }
    }

    // Do not join an in-flight SendMessageTimeoutW from the UI thread.
    // The driver discards the late response when its token is cancelled.
    public void Dispose() => disposed = true;
}
