using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;

namespace FlyPin.Desktop;

internal sealed class MacScrollWheel : IScrollWheel
{
    private readonly PixelPoint center;
    private readonly (int Pid, uint Window, PixelRect Frame) initial;
    private readonly object gate = new();
    private bool stopped;

    internal MacScrollWheel(PixelPoint center)
    {
        this.center = center;
        initial = MacPointer.ScrollTarget(center);
        try
        {
            using var process = Process.GetProcessById(initial.Pid);
            string name = process.ProcessName;
            if (name.Equals("FlyPin", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("FlyPin.", StringComparison.OrdinalIgnoreCase))
                throw new IOException("不能自动滚动 FlyPin 自身的窗口。");
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            throw new IOException("无法确认滚动目标，请改用手动滚动。", error);
        }
    }

    public void Step(bool horizontal, int direction)
    {
        if (direction is not (1 or -1)) throw new ArgumentOutOfRangeException(nameof(direction));
        lock (gate)
        {
            if (stopped) throw new IOException("自动滚动已停止，请重新开启。");
            stopped = true;
            if (MacPointer.ScrollTarget(center) != initial)
                throw new IOException("选区中心的窗口已移动、变更或被遮挡，自动滚动已停止。");
            MacPointer.PostScroll(initial.Pid, center, horizontal, direction);
            stopped = false;
        }
    }

    public void Dispose()
    {
        lock (gate) stopped = true;
    }
}

internal static partial class MacPointer
{
    [DllImport(CG)] private static extern byte CGPreflightPostEventAccess();
    [DllImport(CG)] private static extern nint CGEventCreateScrollWheelEvent2(nint source, uint unit,
        uint count, int vertical, int horizontal, int third);
    [DllImport(CG)] private static extern void CGEventSetLocation(nint evt, Pair location);
    [DllImport(CG)] private static extern void CGEventSetFlags(nint evt, ulong flags);
    [DllImport(CG)] private static extern void CGEventPostToPid(int pid, nint evt);

    internal static (int Pid, uint Window, PixelRect Frame) ScrollTarget(PixelPoint center)
    {
        if (!CanReadControls() || CGPreflightPostEventAccess() == 0)
            throw new IOException("自动滚动需要辅助功能权限。请在系统设置 → 隐私与安全性 → 辅助功能中允许 FlyPin，或手动滚动。");

        const string missing = "无法确认选区中心的应用窗口，请移开遮挡物或手动滚动。";
        if (WindowKeys.Owner == 0 || WindowKeys.Number == 0 || WindowKeys.Layer == 0 || WindowKeys.Frame == 0)
            throw new IOException(missing);

        // The caller supplies global Quartz points, including negative monitor
        // offsets. Only AppKit's hit test uses a bottom-left origin.
        var appKitPoint = new Pair { X = center.X, Y = CGDisplayBounds(CGMainDisplayID()).Size.Y - center.Y };
        nint hit = AtPoint(objc_getClass("NSWindow"),
            sel_registerName("windowNumberAtPoint:belowWindowWithWindowNumber:"), appKitPoint, 0);
        if (hit <= 0) throw new IOException(missing);

        var list = CGWindowListCopyWindowInfo(1 | 16, 0);
        if (list == 0) throw new IOException(missing);
        try
        {
            var integer = sel_registerName("intValue");
            nint count = CFArrayGetCount(list);
            for (nint i = 0; i < count; i++)
            {
                var item = CFArrayGetValueAtIndex(list, i);
                var frame = CFDictionaryGetValue(item, WindowKeys.Frame);
                if (frame == 0 || CGRectMakeWithDictionaryRepresentation(frame, out var r) == 0)
                    throw new IOException(missing);
                if (center.X < r.Origin.X || center.X >= r.Origin.X + r.Size.X ||
                    center.Y < r.Origin.Y || center.Y >= r.Origin.Y + r.Size.Y) continue;

                // Use the first covering window in front-to-back order. Do not
                // skip a floating panel, menu, or click-through overlay.
                int pid = GetInteger(CFDictionaryGetValue(item, WindowKeys.Owner), integer);
                uint id = (uint)GetInteger(CFDictionaryGetValue(item, WindowKeys.Number), integer);
                var layer = CFDictionaryGetValue(item, WindowKeys.Layer);
                if (pid == Environment.ProcessId) throw new IOException("选区中心被 FlyPin 遮挡，自动滚动已停止。");
                if (pid <= 0 || id != (uint)hit || layer == 0 || GetInteger(layer, integer) != 0 ||
                    ScreenRect(r.Origin.X, r.Origin.Y, r.Size.X, r.Size.Y) is not PixelRect box)
                    throw new IOException(missing);
                return (pid, id, box);
            }
            throw new IOException(missing);
        }
        finally { CFRelease(list); }
    }

    internal static void PostScroll(int pid, PixelPoint center, bool horizontal, int direction)
    {
        // Fixed-arity API works on both arm64 and x64. One line per event,
        // with negative Quartz deltas moving down or right.
        var evt = CGEventCreateScrollWheelEvent2(0, 1, 2,
            horizontal ? 0 : -direction, horizontal ? -direction : 0, 0);
        if (evt == 0) throw new IOException("无法创建滚轮事件，请改用手动滚动。");
        try
        {
            CGEventSetFlags(evt, 0);
            CGEventSetLocation(evt, new Pair { X = center.X, Y = center.Y });
            CGEventPostToPid(pid, evt);
        }
        finally { CFRelease(evt); }
    }
}
