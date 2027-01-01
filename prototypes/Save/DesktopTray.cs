using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private TrayIcon? tray;
    private IDisposable? macTrayClick;
    private static DesktopAction TrayPrimaryAction => DesktopAction.Capture;

    private void PrimaryTrayClick()
    {
        if (recordingPause is { } pause)
        {
            Dispatcher.UIThread.Post(() => {
                if (!closed && !trayExitPending && recordingPause==pause) pause.Press();
            });
            return;
        }
        // A monitor grant may have no global shortcut. Use only the route
        // that was current when the tray host delivered this click.
        var shared = PauseSharedScreen ?? RecallRecordingControls;
        if (shared != null)
        {
            Dispatcher.UIThread.Post(() => {
                if (!closed && !trayExitPending && recordingPause == null &&
                    ReferenceEquals(shared, PauseSharedScreen ?? RecallRecordingControls)) shared();
            });
            return;
        }
        DispatchTray(() => ActivateDesktop(TrayPrimaryAction), true);
    }

    internal void InstallTray()
    {
        if (tray != null || closed) return;
        try
        {
            using var stream = typeof(SaveWindow).Assembly.GetManifestResourceStream("FlyPin.Tray.png")
                ?? throw new IOException("缺少托盘图标。");
            using var bitmap = Bitmap.DecodeToWidth(stream, 32);
            Icon = new WindowIcon(bitmap);
            var menu = BuildClassicTrayMenu();
            scrollController?.AttachMenu(menu);
            tray = new TrayIcon { IsVisible = false, Icon = Icon, ToolTipText = "FlyPin · 截图与复拍", Menu = menu };
            if (OperatingSystem.IsMacOS()) macTrayClick = MacPointer.StatusClick.Listen(tray, PrimaryTrayClick);
            else tray.Clicked += (_, _) => PrimaryTrayClick();
            TrayIcon.SetIcons(Avalonia.Application.Current!, new TrayIcons { tray });
            tray.IsVisible = true;
            Closed += (_, _) => RemoveTray();
        }
        catch (Exception)
        {
            RemoveTray();
            Report("无法启用系统托盘，仍可从主窗口操作。");
        }
    }

    private bool restoringWindow;

    private bool HasWaylandWindow => PlatformImpl?.GetType().Assembly.GetName().Name == "Avalonia.Wayland";

    private async void RestoreWaylandWindow(Window target, bool paste = false)
    {
        if (restoringWindow) return;
        bool Busy() => closed || capturing || CaptureDialog != null || !target.IsVisible ||
            !target.IsEnabled || target.OwnedWindows.Any(w => w.IsVisible) ||
            questions?.OwnedWindows.Any(w => w.IsVisible) == true;
        if (Busy()) return;
        restoringWindow = true;
        try
        {
            // A tray action may have no activation token. Try normal activation
            // first, then remap the existing window without losing its controls.
            if (!target.IsActive || target.WindowState == WindowState.Minimized)
            {
                if (target.WindowState == WindowState.Minimized) target.WindowState = WindowState.Normal;
                target.Activate();
                await Task.Delay(150);
                if (Busy()) return;
                if (!target.IsActive)
                {
                    target.Hide();
                    target.Show();
                    target.Activate();
                }
            }
            if (!paste) return;
            // Wayland supplies the current selection to the keyboard-focused client.
            for (int i = 0; !IsActive && i < 20 && !Busy(); i++) await Task.Delay(40);
            if (Busy()) return;
            if (!IsActive) { Report("请点击主窗口，再按 Ctrl+Shift+V 粘贴置顶。"); return; }
            PastePins(this, new RoutedEventArgs());
        }
        catch (Exception error) { if (!closed) Report(error.Message); }
        finally { restoringWindow = false; }
    }

    private bool trayExitPending;

    private void DispatchTray(Action action, bool capture = false, bool exit = false)
    {
        bool Blocked() => closed || (capturing && !(exit && pendingSelection != null)) ||
            CaptureDialog != null || !IsEnabled || OwnedWindows.Any(w => w.IsVisible) ||
            questions?.OwnedWindows.Any(w => w.IsVisible) == true;

        Dispatcher.UIThread.Post(() =>
        {
            if (closed || trayExitPending) return;
            if (scrollController is { } activeScroll && action == (Action)ShowPreferences)
            {
                activeScroll.Configure();
                return;
            }
            if (capture && (CaptureDialog != null || pushLayer != null || scrollController != null))
            {
                ActivateEditor(true);
                return;
            }
            if (Blocked()) return;
            if (exit && OperatingSystem.IsLinux())
            {
                // Linux tray hosts can send a separate D-Bus "closed" call after
                // "clicked". Leave the dispatcher available to reply before shutdown.
                // NativeMenu.Closed is not raised by every exporter.
                trayExitPending = true;
                DispatcherTimer.RunOnce(() =>
                {
                    trayExitPending = false;
                    if (!Blocked()) action();
                }, TimeSpan.FromMilliseconds(150));
                return;
            }
            action();
        });
    }

    private void RemoveTray()
    {
        ++quickNoticeSerial;
        quickBalloon?.Dispose();
        quickBalloon = null;
        scrollController?.DetachMenu();
        refreshTrayPassThrough = null;
        refreshTrayPins = null;
        macTrayClick?.Dispose();
        macTrayClick = null;
        if (tray == null) return;
        var app = Avalonia.Application.Current;
        if (app != null && TrayIcon.GetIcons(app)?.Contains(tray) == true)
            TrayIcon.SetIcons(app, new TrayIcons());
        refreshTrayShortcuts = null;
        tray.Dispose();
        tray = null;
    }
}
