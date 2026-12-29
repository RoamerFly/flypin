using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace FlyPin.Desktop;

// X11 and macOS have no WM_WINDOWPOSCHANGING. Constrain our own drag before
// asking the compositor to move the bar. Portal windows are compositor-owned.
internal sealed class RecordingControlsDesktop
{
    private readonly Window bar;
    private readonly PixelRect original, target;
    private readonly PixelPoint home;
    private readonly bool compact;
    private readonly double scale;
    private bool displaced;
    private PixelRect work;
    private PixelPoint last;

    internal RecordingControlsDesktop(Window bar, PixelRect work, PixelRect target, PixelPoint home,
        bool compact, double scale)
    {
        this.bar = bar;
        this.work = original = work;
        this.target = target;
        this.home = last = home;
        this.compact = compact;
        this.scale = scale;
        // Keep the recording controls accessible on the chosen fullscreen
        // Space and after F8 reveals them over an app on another Space.
        if (OperatingSystem.IsMacOS()) MacPointer.PrepareOverlay(bar);
        bar.Opened += (_,_) =>
        {
            if (OperatingSystem.IsMacOS()) MacPointer.PrepareOverlay(bar);
            bar.Position = last;
        };
        bar.PositionChanged += (_,_) =>
        {
            if (!bar.IsVisible || displaced) return;
            var at = bar.Position;
            if (Allowed(at)) last = at;
            else if (at != last && Allowed(last)) bar.Position = last;
        };
    }

    private bool Allowed(PixelPoint origin)
    {
        double dpi = MacPointer.DesktopScale(bar.RenderScaling);
        var size = PixelSize.FromSize(bar.ClientSize,dpi);
        if (size.Width <= 0 || size.Height <= 0) return false;
        var box = new PixelRect(origin,size);
        return work.Intersect(box) == box && (displaced || compact || !target.Intersects(box));
    }

    internal bool Ready => !displaced && (compact ? !bar.IsVisible : bar.IsVisible && Allowed(bar.Position));

    internal void MoveBy(Control grip)
    {
        PixelPoint? start = null;
        PixelPoint initial = default;
        grip.Cursor = new Cursor(StandardCursorType.SizeAll);
        grip.PointerPressed += (_,e) =>
        {
            if (!e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) return;
            start = grip.PointToScreen(e.GetPosition(grip));
            initial = bar.Position;
            e.Pointer.Capture(grip);
            e.Handled = true;
        };
        grip.PointerMoved += (_,e) =>
        {
            if (start is not { } point || e.Pointer.Captured != grip) return;
            var now = grip.PointToScreen(e.GetPosition(grip));
            var proposed = new PixelPoint(initial.X + now.X - point.X,initial.Y + now.Y - point.Y);
            if (Allowed(proposed)) bar.Position = proposed;
            e.Handled = true;
        };
        grip.PointerReleased += (_,e) =>
        {
            if (start == null) return;
            start = null;
            if (e.Pointer.Captured == grip) e.Pointer.Capture(null);
            e.Handled = true;
        };
        grip.PointerCaptureLost += (_,_) => start = null;
    }

    internal void Recover(bool lost)
    {
        displaced = lost;
        var primary = bar.Screens.Primary ?? bar.Screens.All.FirstOrDefault();
        if (lost && primary == null) return;
        work = lost ? primary!.WorkingArea : original;
        double dpi = lost ? MacPointer.DesktopScale(primary!.Scaling) : scale;
        double fit = Math.Min(1, Math.Min(work.Width/(double)RecordingControlsWin.Width,
            work.Height/(double)RecordingControlsWin.Height));
        bar.Width = Math.Max(1,Math.Floor(RecordingControlsWin.Width * fit))/dpi;
        bar.Height = Math.Max(1,Math.Floor(RecordingControlsWin.Height * fit))/dpi;
        last = lost ? work.Position : home;
        bar.Position = last;
    }
}
