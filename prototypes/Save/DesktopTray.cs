using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private TrayIcon? tray;

    internal void InstallTray()
    {
        if (tray != null || closed) return;
        try
        {
            using var stream = typeof(SaveWindow).Assembly.GetManifestResourceStream("FlyPin.Tray.png")
                ?? throw new IOException("缺少托盘图标。");
            using var bitmap = Bitmap.DecodeToWidth(stream, 32);
            Icon = new WindowIcon(bitmap);
            var menu = new NativeMenu();
            void AddItem(string name, Action action, bool capture = false, bool exit = false)
            {
                var item = new NativeMenuItem(name);
                item.Click += (_, _) => DispatchTray(action, capture, exit);
                menu.Items.Add(item);
            }

            AddItem("截图", () => ActivateDesktop(DesktopAction.Capture), true);
            AddItem("自定义 / 延时截图", () => ActivateDesktop(DesktopAction.Custom), true);
            AddItem("截图并复制", () => ActivateDesktop(DesktopAction.Copy), true);
            AddItem("打开 FlyPin", () => ActivateEditor(false));
            AddItem("截图问答", () => AskImage(this, new RoutedEventArgs()));
            menu.Items.Add(new NativeMenuItemSeparator());
            AddItem("贴出剪贴板内容", () =>
            {
                if (HasWaylandWindow && !IsVisible) Show();
                if (HasWaylandWindow) RestoreWaylandWindow(this, paste: true);
                else PastePins(this, new RoutedEventArgs());
            });
            AddItem("打开图片为贴图…", () => { ActivateEditor(false); OpenImagePins(this, new RoutedEventArgs()); });
            if (LocalWindowCast.Supported) AddItem("实时窗口贴图",StartLive);
            AddItem("多图拼接…  Ctrl+J", () => { ActivateEditor(false); JoinImages(this, new RoutedEventArgs()); });
            AddItem("网页录课…", () => { ActivateEditor(false); OpenLessonRecorder(this, new RoutedEventArgs()); });
            AddItem("剪辑录屏…  Ctrl+Shift+J", () => { ActivateEditor(false); OpenVideoEditor(null); });
            AddItem("打印图片…  Ctrl+P", () => { ActivateEditor(false); PrintImage(this, new RoutedEventArgs()); });
            AddItem("截图历史",ShowReviewHistory);
            AddItem("贴图组",ShowGroups);
            AddItem("恢复上次关闭的贴图", RestoreLastPin);
            AddItem("关闭全部贴图", CloseAllPins);
            AddItem("找回贴图", () => RestoreInteraction(this, new RoutedEventArgs()));
            menu.Items.Add(new NativeMenuItemSeparator());
            if (GlobalF1.IsVisible) AddItem(RetryShortcutLabel, () =>
            {
                string result = RetryShortcuts();
                Report(result);
                if (tray is not { } icon) return;
                string hint = "FlyPin · " + result;
                icon.ToolTipText = hint;
                DispatcherTimer.RunOnce(() =>
                {
                    if (tray == icon && icon.ToolTipText == hint) icon.ToolTipText = "FlyPin · 截图与贴图";
                }, TimeSpan.FromSeconds(6));
            });
            AddItem("设置与关于…  Alt+S", ShowPreferences);
            if (PortableLaunch.Managed)
            {
                AddItem(PortableLaunch.ManagedBundle ? "检查更新…" : "检查便携更新…", () => CheckPortableUpdate());
                AddItem("更新设置…  Ctrl+Alt+U",ShowUpdateSettings);
                AddItem("回退到旧版…  Ctrl+Shift+B", () => CheckPortableUpdate(true));
            }
            AddItem("退出 FlyPin", Close, exit: true);

            scrollController?.AttachMenu(menu);
            tray = new TrayIcon { IsVisible = false, Icon = Icon, ToolTipText = "FlyPin · 截图与贴图", Menu = menu };
            tray.Clicked += (_, _) => DispatchTray(() => ActivateEditor(true), true);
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
        scrollController?.DetachMenu();
        if (tray == null) return;
        var app = Avalonia.Application.Current;
        if (app != null && TrayIcon.GetIcons(app)?.Contains(tray) == true)
            TrayIcon.SetIcons(app, new TrayIcons());
        tray.Dispose();
        tray = null;
    }
}
