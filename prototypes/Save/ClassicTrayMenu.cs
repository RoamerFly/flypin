using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private void ToggleTrayPin(PinWindow pin, bool show)
    {
        int index = pins.IndexOf(pin);
        if (index < 0 || pin.IsVisible == show) return;
        if (!show && !pin.CanHideForSolo) { TrayMessage("请先结束实时贴图、标注或裁剪。"); return; }
        pin.GroupVisible(show, index);
    }

    private void TrayMessage(string text)
    {
        Report(text);
        if (tray is not { } icon) return;
        string hint = "FlyPin · " + text;
        icon.ToolTipText = hint;
        DispatcherTimer.RunOnce(() =>
        {
            if (tray == icon && icon.ToolTipText == hint) icon.ToolTipText = "FlyPin · 截图与贴图";
        }, TimeSpan.FromSeconds(6));
    }

    private NativeMenu BuildClassicTrayMenu()
    {
        var menu = new NativeMenu();
        NativeMenuItem Item(NativeMenu where, string name, Action action, bool capture = false, bool exit = false)
        {
            var item = new NativeMenuItem(name);
            item.Click += (_, _) => DispatchTray(action, capture, exit);
            where.Items.Add(item);
            return item;
        }
        NativeMenuItem Add(string name, Action action, bool capture = false, bool exit = false)
            => Item(menu, name, action, capture, exit);
        void Split() => menu.Items.Add(new NativeMenuItemSeparator());
        var keys = new Dictionary<int, (string Name, NativeMenuItem Item)>();
        void KeyItem(int index, string name, Action action) =>
            keys.Add(index, (name, Add(name, action, index is 0 or 2 or 5)));
        KeyItem(0, "截图", () => ActivateDesktop(DesktopAction.Capture));
        KeyItem(2, "自定义 / 延时截图", () => ActivateDesktop(DesktopAction.Custom));
        KeyItem(5, "截图并复制", () => ActivateDesktop(DesktopAction.Copy));
        Add("打开图片 / 多图拼接…", () => { ActivateEditor(false); JoinImages(this, new RoutedEventArgs()); });
        Add("网页录课…", () => OpenLessonRecorder(this, new RoutedEventArgs()));
        Add("截图历史…", ShowReviewHistory);
        KeyItem(1, "贴出剪贴板内容", () => InvokeShortcut(1));
        Add("打开图片为贴图…", () => OpenImagePins(this, new RoutedEventArgs()));
        KeyItem(3, "恢复上次关闭的贴图", RestoreLastPin);
        KeyItem(4, "关闭全部贴图", CloseAllPins);
        var toggle = Add("隐藏全部贴图", () =>
        {
            EndPinSolo();
            bool show = !pins.Any(p => p.IsVisible);
            foreach (var p in pins.ToArray()) ToggleTrayPin(p, show);
        });
        Split();
        var disable = Add("禁用全局快捷键", () => GlobalF1.IsChecked = GlobalF1.IsChecked != true);
        var pause = Add("全屏时暂停快捷键", () => PauseFullscreen.IsChecked = PauseFullscreen.IsChecked != true);
        disable.ToggleType = pause.ToggleType = MenuItemToggleType.CheckBox;
        var retry = Add(RetryShortcutLabel, () => TrayMessage(RetryShortcuts()));
        var interact = Add("退出全部贴图的鼠标穿透", () =>
        {
            foreach (var pin in pins.ToArray()) pin.ExitPassThrough();
        });
        Split();
        var list = new NativeMenuItem("当前贴图（0）") { Menu = new NativeMenu() };
        menu.Items.Add(list);
        var groups = new NativeMenuItem("贴图组") { Menu = new NativeMenu() };
        menu.Items.Add(groups);
        Add("清除本地记录…", ClearLocalHistory);
        Add("打开工作台", () => ActivateEditor(false));
        Add("配置…", ShowPreferences);
        Split();
        if (PortableLaunch.Managed) Add("检查更新…", () => CheckPortableUpdate());
        Add("使用说明", OpenClassicHelp);
        Add("退出 FlyPin", Close, exit: true);
        void Refresh()
        {
            foreach (var (id, entry) in keys)
            {
                var chord = bindings.Where(x => x.Value == id).Select(x => x.Key.ToString()).FirstOrDefault();
                entry.Item.Header = chord == null ? entry.Name : entry.Name + "    " + chord;
            }
            keys[3].Item.IsEnabled = closedPins.Count != 0;
            keys[4].Item.IsEnabled = toggle.IsEnabled = list.IsEnabled = pins.Count != 0;
            toggle.Header = pins.Any(p => p.IsVisible) ? "隐藏全部贴图" : "显示全部贴图";
            disable.IsChecked = GlobalF1.IsChecked != true;
            pause.IsChecked = PauseFullscreen.IsChecked == true;
            disable.IsEnabled = pause.IsEnabled = retry.IsEnabled = GlobalF1.IsVisible;
            interact.IsVisible = pins.Any(p => !p.IsHitTestVisible);
            list.Header = $"当前贴图（{pins.Count}）";
            list.Menu!.Items.Clear();
            foreach (var pin in pins)
            {
                var sub = Item(list.Menu, pin.DisplayTitle, () =>
                {
                    bool show = !pin.IsVisible;
                    EndPinSolo();
                    ToggleTrayPin(pin, show);
                    if (show && pin.IsVisible) pin.Activate();
                });
                sub.ToggleType = MenuItemToggleType.CheckBox;
                sub.IsChecked = pin.IsVisible;
            }
            groups.Menu!.Items.Clear();
            Item(groups.Menu, "将可见贴图存为一组…", ShowGroups);
            foreach (var name in PinGroupNames())
                Item(groups.Menu, name, () =>
                {
                    EndPinSolo();
                    foreach (var pin in pins.ToArray()) ToggleTrayPin(pin, pin.Groups.Contains(name));
                });
            Item(groups.Menu, "管理贴图组…", ShowGroups);
        }
        Refresh();
        menu.NeedsUpdate += (_, _) => Refresh();
        return menu;
    }
}
