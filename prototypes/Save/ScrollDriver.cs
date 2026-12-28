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
    private int steady;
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
            return;
        }
        if (wheel == null)
        {
            var point = Center(area, frame, region);
            wheel = OperatingSystem.IsWindows() ? new WindowsScrollWheel(point)
                : OperatingSystem.IsMacOS() ? new MacScrollWheel(point)
                : OperatingSystem.IsLinux() && !DesktopCapture.UsesPortal ? new X11ScrollWheel(point)
                : throw new IOException("当前桌面不支持主动滚动，请手动滚动。");
        }
        wheel.Step(horizontal, direction);
    }

    // Count only frames observed after a wheel event. Never guess the next
    // direction when a page changes independently or alignment fails.
    internal string? Observe(int? shift)
    {
        if (shift == null) return "未能对齐，自动滚动已停止。请回滚后重试。";
        if (shift == 0)
            return ++steady >= 3 ? "画面连续三次未变，自动滚动已停止。" : null;
        steady = 0;
        return Math.Sign(shift.Value) == direction ? null : "滚动方向改变，已停下。可手动滚动后再开启。";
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
