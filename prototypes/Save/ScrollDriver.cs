using Avalonia;

namespace FlyPin.Desktop;

internal interface IScrollWheel : IDisposable
{
    void Step(bool horizontal, int direction);
}

// One driver per explicit activation. A late portal reply must never restart a
// stopped session or be counted as a step in the next one.
internal sealed class ScrollDriver : IDisposable
{
    private readonly PixelRect area, region;
    private readonly PixelSize frame;
    private readonly WindowCast? cast;
    private readonly bool horizontal;
    private readonly int direction;
    private readonly CancellationTokenSource stop;
    private IScrollWheel? wheel;
    internal PixelRect? X11StartButton { get; init; }
    private int steady;
    private bool sent;
    private bool disposed;

    internal ScrollDriver(PixelRect area, PixelSize frame, PixelRect region, WindowCast? cast,
        bool horizontal, int direction, CancellationToken cancel, IScrollWheel? wheel = null)
    {
        if (direction is not (1 or -1)) throw new ArgumentOutOfRangeException(nameof(direction));
        this.area = area;
        this.frame = frame;
        this.region = region;
        this.cast = cast;
        this.horizontal = horizontal;
        this.direction = direction;
        this.wheel = wheel;
        stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
    }

    internal static PixelPoint Center(PixelRect area, PixelSize frame, PixelRect region)
    {
        if (frame.Width < 1 || frame.Height < 1 || area.Width < 1 || area.Height < 1 ||
            region.X < 0 || region.Y < 0 || region.Width < 2 || region.Height < 2 ||
            (long)region.X + region.Width > frame.Width || (long)region.Y + region.Height > frame.Height)
            throw new IOException("无法确定滚动目标，请重新选择区域。");
        static int Axis(int origin, int length, int pixels, int start, int count) =>
            checked((int)(origin + ((long)start * 2 + count) * length / (2L * pixels)));
        return new(Axis(area.X, area.Width, frame.Width, region.X, region.Width),
            Axis(area.Y, area.Height, frame.Height, region.Y, region.Height));
    }

    internal async Task Step()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var token = stop.Token;
        token.ThrowIfCancellationRequested();
        if (cast != null)
        {
            await cast.ScrollStep(frame, region, horizontal, direction, token);
            sent = true;
            return;
        }
        if (wheel == null)
        {
            var point = Center(area, frame, region);
            wheel = OperatingSystem.IsWindows() ? new WindowsScrollWheel(point)
                : OperatingSystem.IsMacOS() ? new MacScrollWheel(point)
                : OperatingSystem.IsLinux() && !DesktopCapture.UsesPortal ? new X11ScrollWheel(point)
                : throw new IOException("当前桌面不支持主动滚动，请手动滚动。");
            if (wheel is X11ScrollWheel x11 && X11StartButton is PixelRect button)
            {
                x11.LeaveStartButton(button);
                await Task.Delay(80,token);
            }
        }
        if (wheel is WindowsScrollWheel windows)
        {
            // LongWindow.ScrollOnce runs off the UI thread. A target that has
            // stopped pumping messages must not stall the pause/close controls.
            await Task.Run(() => windows.Step(horizontal,direction),token);
            token.ThrowIfCancellationRequested();
        }
        else wheel.Step(horizontal, direction);
        sent = true;
    }

    // Count only frames observed after a wheel event. Never guess the next
    // direction when a page changes independently or alignment fails.
    internal string? Observe(int? shift)
    {
        if (shift == null) return "画面重叠不足，请慢慢回滚到上一处，再继续。";
        // After re-enabling auto during a mismatch, the first successful
        // recovery read may have no corresponding wheel event.
        if (!sent) return null;
        sent = false;
        if (shift == 0)
            return ++steady >= 3 ? "画面连续未变，已停止自动滚动。" : null;
        // 1.0.1 keeps its direction when the user moves inside an already
        // captured span. The toolbar separately stops after a real trim.
        steady = 0;
        return null;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        stop.Cancel();
        wheel?.Dispose();
        stop.Dispose();
    }
}
