using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace FlyPin.Desktop;

internal sealed partial class PinWindow
{
    private Window? exitBar;
    private DispatcherTimer? exitHover;
    private PixelPoint? dragOffset;

    internal void ExitPassThrough()
    {
        if (exiting) return;
        try
        {
            if (!IsHitTestVisible)
            {
                PinInput.SetPassThrough(this, false);
                if (IsVisible && PinInput.IsGnomeWayland(this)) { Hide(); Show(); }
            }
            IsHitTestVisible = true;
            throughPreference = false;
            StopExitBar();
            RefreshAppearance();
            SaveLayout();
        }
        catch (Exception error) { report("未能退出鼠标穿透。" + error.Message); }
    }

    private void StopExitBar()
    {
        if (portalExit != null) StopPortalExit();
        exitHover?.Stop();
        exitHover = null;
        dragOffset = null;
        var previous = exitBar;
        exitBar = null;
        previous?.Close();
    }

    private void StartExitBar()
    {
        StopExitBar();
        if (DesktopCapture.UsesPortal) { StartPortalExit(); return; }
        exitHover = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(130) };
        exitHover.Tick += (_,_) =>
        {
            try
            {
                DesktopCapture.Displays(Screens, out var cursor);
                UpdateExitBar(cursor);
            }
            catch (Exception error)
            {
                StopExitBar();
                report("无法显示穿透工具条，请从托盘退出鼠标穿透。" + error.Message);
            }
        };
        exitHover.Start();
    }

    private void UpdateExitBar(PixelPoint? cursor)
    {
        if (!IsVisible || WindowState == WindowState.Minimized || IsHitTestVisible)
        {
            exitBar?.Hide();
            return;
        }
        var scale = MacPointer.DesktopScale(RenderScaling);
        var size = PixelSize.FromSize(ClientSize,scale);
        // PinGlow in 1.0.1 is outside the pin, so moving past the picture
        // into the transparent surround must not bring up a recovery bar.
        int inset = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? InsetPixels(scale) : 0;
        bool hit = cursor is { } p && new PixelRect(Position.X+inset, Position.Y+inset,
            Math.Max(0,size.Width-2*inset), Math.Max(0,size.Height-2*inset)).Contains(p);
        // The click-through recipient can remain frontmost on macOS.
        // Its inactive recovery bar may get no Avalonia pointer-enter.
        bool overBar = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? cursor is { } at && exitBar is { IsVisible:true } bar &&
                new PixelRect(bar.Position,PixelSize.FromSize(bar.ClientSize,MacPointer.DesktopScale(bar.RenderScaling))).Contains(at)
            : exitBar?.IsPointerOver == true;
        if (!hit && dragOffset == null && !overBar) { exitBar?.Hide(); return; }
        if (exitBar == null) CreateExitBar();
        PlaceExitBar();
        if (!exitBar!.IsVisible) exitBar.Show(this);
    }

    private void PlaceExitBar()
    {
        if (exitBar == null || (Screens.ScreenFromWindow(this) ?? Screens.Primary) is not { } screen) return;
        var area = screen.WorkingArea;
        if (OperatingSystem.IsWindows())
        {
            exitBar.MinWidth = exitBar.Width = 156 / screen.Scaling;
            exitBar.MinHeight = exitBar.Height = 34 / screen.Scaling;
        }
        double scale = MacPointer.DesktopScale(screen.Scaling);
        int width = (int)Math.Round(exitBar.Width * scale);
        int height = (int)Math.Round(exitBar.Height * scale);
        double desktopScale = MacPointer.DesktopScale(RenderScaling);
        int inset = (int)Math.Round(ShadowPadding*desktopScale);
        int y = Position.Y + inset - clippedTop - height;
        if (y < area.Y) y = Position.Y + (int)Math.Round(Height * desktopScale) - inset - clippedTop;
        exitBar.Position = new PixelPoint(Math.Clamp(Position.X + inset, area.X, Math.Max(area.X,area.Right-width)),
            Math.Clamp(y, area.Y, Math.Max(area.Y,area.Bottom-height)));
    }

    private void CreateExitBar()
    {
        var grip = new TextBlock { Text = "⠿", Width = 27, VerticalAlignment = VerticalAlignment.Stretch,
            TextAlignment = TextAlignment.Center, Padding = new Thickness(0,6), Cursor = new Cursor(StandardCursorType.SizeAll),
            IsEnabled = !locked && !DesktopCapture.UsesPortal };
        Avalonia.Automation.AutomationProperties.SetName(grip,"拖动贴图");
        var done = new Button { Content = "退出鼠标穿透", Padding = new Thickness(8,4),
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
        var panel = new DockPanel { Children = { grip, done } };
        DockPanel.SetDock(grip,Dock.Left);
        exitBar = new Window { Title = "退出鼠标穿透", WindowDecorations = WindowDecorations.None,
            Width = 156, Height = 34, ShowInTaskbar = false, ShowActivated = false, CanResize = false,
            Topmost = true, WindowStartupLocation = WindowStartupLocation.Manual };
        if (OperatingSystem.IsMacOS()) MacPointer.PrepareOverlay(exitBar);
        if (OperatingSystem.IsWindows())
        {
            // Pin.RecoveryBar used a fixed 156 x 34 physical client area and
            // WS_EX_NOACTIVATE, including when the user clicked its handle.
            panel.Width = 156;
            panel.Height = 34;
            exitBar.Content = new Viewbox { Child = panel, Stretch = Stretch.Fill };
            // A captionless Avalonia Window still has WS_OVERLAPPED and
            // SetWindowPlacement can enlarge it to the system caption height.
            // Use a non-activating WS_POPUP before its first native resize.
            const uint popup = 0x80000000u, noActivate = 0x08000000u;
            Win32Properties.AddWindowStylesCallback(exitBar,static (style,extended) => (style | popup,extended | noActivate));
            exitBar.CanMinimize = exitBar.CanMaximize = false;
        }
        else exitBar.Content = panel;
        done.Click += (_,_) => ExitPassThrough();
        grip.PointerPressed += (_,e) =>
        {
            if (locked || !e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) return;
            var at = grip.PointToScreen(e.GetPosition(grip));
            dragOffset = new PixelPoint(at.X-Position.X,at.Y-Position.Y);
            e.Pointer.Capture(grip);
        };
        grip.PointerMoved += (_,e) =>
        {
            if (locked || dragOffset is not { } offset || e.Pointer.Captured != grip) return;
            var at = grip.PointToScreen(e.GetPosition(grip));
            Position = new PixelPoint(at.X-offset.X,at.Y-offset.Y);
            PlaceExitBar();
        };
        grip.PointerReleased += (_,e) => { dragOffset = null; e.Pointer.Capture(null); };
        grip.PointerCaptureLost += (_,_) => dragOffset = null;
    }

}

public partial class SaveWindow
{
    private Action? refreshTrayPassThrough;
    private bool passThroughRefreshQueued;

    // Wayland tray hosts can cache a menu without raising NeedsUpdate. Refresh
    // after the transition (including batch recovery), outside the click event.
    private void WatchPinPassThrough(PinWindow pin)
    {
        if (!DesktopCapture.UsesPortal) return;
        pin.PropertyChanged += (_,change) =>
        {
            if (change.Property == IsHitTestVisibleProperty) QueueRefresh();
        };
        pin.Closed += (_,_) => QueueRefresh();
        void QueueRefresh()
        {
            if (closed || passThroughRefreshQueued) return;
            passThroughRefreshQueued = true;
            Dispatcher.UIThread.Post(() =>
            {
                passThroughRefreshQueued = false;
                if (closed) return;
                refreshTrayPassThrough?.Invoke();
                refreshGroups?.Invoke();
            });
        }
    }

    private void RestoreSinglePin(PinWindow pin)
    {
        // An exported menu command may arrive after a pin at this ordinal
        // was closed. Never retarget it by title or position in the list.
        if (!closed && pins.Contains(pin) && !pin.IsHitTestVisible)
            pin.ExitPassThrough();
    }
}
