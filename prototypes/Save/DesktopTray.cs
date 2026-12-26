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
            void AddItem(string name, Action action, bool capture = false)
            {
                var item = new NativeMenuItem(name);
                item.Click += (_, _) => DispatchTray(action, capture);
                menu.Items.Add(item);
            }

            AddItem("截图", () => ActivateEditor(true), true);
            AddItem("打开 FlyPin", () => ActivateEditor(false));
            AddItem("截图问答", () => AskImage(this, new RoutedEventArgs()));
            menu.Items.Add(new NativeMenuItemSeparator());
            AddItem("贴出剪贴板内容", () => PastePins(this, new RoutedEventArgs()));
            AddItem("找回贴图", () => RestoreInteraction(this, new RoutedEventArgs()));
            menu.Items.Add(new NativeMenuItemSeparator());
            AddItem("退出 FlyPin", Close);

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

    private void DispatchTray(Action action, bool capture = false)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (closed) return;
            if (capture && CaptureDialog != null)
            {
                ActivateEditor(true);
                return;
            }
            if (capturing || CaptureDialog != null || !IsEnabled ||
                OwnedWindows.Any(w => w.IsVisible) || questions?.OwnedWindows.Any(w => w.IsVisible) == true)
                return;
            action();
        });
    }

    private void RemoveTray()
    {
        if (tray == null) return;
        var app = Avalonia.Application.Current;
        if (app != null && TrayIcon.GetIcons(app)?.Contains(tray) == true)
            TrayIcon.SetIcons(app, new TrayIcons());
        tray.Dispose();
        tray = null;
    }
}
