using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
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
            if (tray == icon && icon.ToolTipText == hint) icon.ToolTipText = "FlyPin · 截图与复拍";
        }, TimeSpan.FromSeconds(6));
    }

    private void ShowPinSet(string? group)
    {
        EndPinSolo();
        bool hideAll = group == null && pins.Any(p=>p.IsVisible);
        foreach (var pin in pins.ToArray()) ToggleTrayPin(pin,!hideAll && (group == null || pin.Groups.Contains(group)));
    }

    private void ChangePinSet(string? oldName, string? next)
    {
        var changes = new List<(PinWindow Pin, string[] Groups)>();
        foreach (var pin in pins)
        {
            if (oldName != null && !pin.Groups.Contains(oldName)) continue;
            var retained = pin.Groups.Where(n=>n!=(oldName ?? next)).ToList();
            if (next != null && (oldName != null || pin.IsVisible)) retained.Add(next);
            if (retained.Count>12) throw new IOException("每张贴图最多加入 12 个组。");
            changes.Add((pin,retained.ToArray()));
        }
        foreach (var (pin,names) in changes)
            if (!names.SequenceEqual(pin.Groups)) pin.ChangeGroups(names);
        refreshGroups?.Invoke();
    }

    private async void EditTrayGroup(string? oldName, bool remove = false)
    {
        if (closed || CaptureDialog != null) return;
        try
        {
            if (remove && oldName!=null)
            {
                if (await ConfirmPreference(this,"移除贴图组",$"移除分组「{oldName}」？组内贴图将保留。","确定") && !closed)
                    ChangePinSet(oldName,null);
                return;
            }
            var field = new TextBox { MaxLength=40, PlaceholderText=oldName==null?"输入贴图组名称":"新组名",
                Text=oldName??"" };
            ConfigureEditor(field);
            var dialog=new Window { Title=oldName==null?"保存本次会话的贴图组":"重命名贴图组",Width=350,
                SizeToContent=SizeToContent.Height,CanResize=false,WindowStartupLocation=WindowStartupLocation.CenterOwner };
            DesktopTheme.StyleDialog(dialog);
            var row=new StackPanel { Orientation=Orientation.Horizontal, Spacing=10,
                HorizontalAlignment=HorizontalAlignment.Right };
            var cancel=ClassicButton("取消",()=>dialog.Close(false));
            cancel.IsCancel=true;
            var ok=ClassicButton("确定",()=>dialog.Close(true),true);
            ok.IsDefault=true;
            row.Children.Add(cancel);
            row.Children.Add(ok);
            dialog.Content=new StackPanel { Spacing=14, Margin=new(18), Children={field,row} };
            dialog.Opened+=(_,_)=>{ field.Focus(); field.SelectAll(); };
            if (!await ShowSettingsDialog(dialog,this) || closed) return;
            string name=field.Text?.Trim()??"";
            if (name.Length==0 || oldName==name) return;
            if (!PinWindow.GroupName(name)) throw new IOException("请输入 1–40 个字符的组名。");
            if (PinGroupNames().Contains(name))
            {
                if (oldName!=null) throw new IOException("这个组名已经存在。");
                if (!await ConfirmPreference(this,"保存贴图组","使用当前可见贴图替换此分组？","确定") || closed) return;
            }
            if (oldName==null && !pins.Any(p=>p.IsVisible)) return;
            ChangePinSet(oldName,name);
        }
        catch(Exception error) { if(!closed) await ShowDesktopNotice(error.Message,"贴图组"); }
    }

    // These two choices take effect at once. If Preferences is open, only
    // its corresponding switch should be rebased; keep every other draft.
    private Action<bool>? editTrayShortcut;

    private void ToggleTrayShortcuts(bool pause)
    {
        if (!GlobalF1.IsVisible && !(pause && CanPausePortal)) return;
        var target = pause ? PauseFullscreen : GlobalF1;
        target.IsChecked = target.IsChecked != true;
        RefreshTrayShortcuts();
    }

    private Action? refreshTrayShortcuts;
    private void RefreshTrayShortcuts() => refreshTrayShortcuts?.Invoke();
    private string? TrayShortcutConflict => shortcutError?.Replace(" 已被占用，将自动重试。",
        " 已被占用，可从托盘操作",StringComparison.Ordinal);

    private int pinNumber;
    private Action? refreshTrayPins;
    private bool pinListRefreshQueued;

    private void WatchPinList(PinWindow pin)
    {
        pin.AssignTrayTitle(++pinNumber);
        pin.PropertyChanged += (_,change) =>
        {
            if (change.Property == IsVisibleProperty ||
                change.Property == IsHitTestVisibleProperty && !DesktopCapture.UsesPortal) QueuePinList();
        };
        pin.Closed += (_,_) => QueuePinList();
        QueuePinList();
    }

    internal void PinTitleChanged()
    {
        QueuePinList();
        refreshGroups?.Invoke();
    }

    // Native hosts may cache submenus across openings. Coalesce changes after
    // the current action so a click never removes its own item mid-dispatch.
    internal void QueuePinList()
    {
        if (closed || pinListRefreshQueued || refreshTrayPins == null) return;
        pinListRefreshQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            pinListRefreshQueued = false;
            if (!closed) refreshTrayPins?.Invoke();
        });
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
        var conflict = Add("", () => { });
        conflict.IsEnabled = false;
        KeyItem(0, "截图", () => ActivateDesktop(DesktopAction.Capture));
        KeyItem(2, "自定义 / 延时截图", () => ActivateDesktop(DesktopAction.Custom));
        KeyItem(5, "截图并复制", () => ActivateDesktop(DesktopAction.Copy));
        Add("打开图片 / 多图拼接…", () => JoinImages(this, new RoutedEventArgs()));
        Add("网页录课…", () => OpenLessonRecorder(this, new RoutedEventArgs()));
        Add("截图历史…", ShowReviewHistory);
        KeyItem(1, "贴出剪贴板内容", () => InvokeShortcut(1));
        Add("打开图片为贴图…", () => OpenImagePins(this, new RoutedEventArgs()));
        KeyItem(3, "恢复上次关闭的贴图", RestoreLastPin);
        KeyItem(4, "关闭全部贴图", CloseAllPins);
        var toggle = Add("隐藏全部贴图", () => ShowPinSet(null));
        Split();
        NativeMenuItem ShortcutSwitch(string caption, bool fullscreen)
        {
            var item = new NativeMenuItem(caption) { ToggleType = MenuItemToggleType.CheckBox };
            item.Click += (_, _) =>
            {
                if (waylandShortcutsReady && !fullscreen && editTrayShortcut == null)
                    DispatchTray(() => _ = ChangeTrayPortalKeys(false));
                else if (editTrayShortcut == null)
                    DispatchTray(() => ToggleTrayShortcuts(fullscreen));
                else
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (!closed && !trayExitPending && !capturing &&
                            (GlobalF1.IsVisible || waylandShortcutsReady && (!fullscreen || CanPausePortal)))
                            editTrayShortcut?.Invoke(fullscreen);
                        RefreshTrayShortcuts();
                    });
            };
            menu.Items.Add(item);
            return item;
        }
        var disable = ShortcutSwitch("禁用全局快捷键", false);
        var pause = ShortcutSwitch("全屏时暂停快捷键", true);
        var retry = Add(RetryShortcutLabel, () =>
        {
            if (waylandShortcutsReady) _ = ChangeTrayPortalKeys(true);
            else TrayMessage(RetryShortcuts());
        });
        var interact = Add("退出全部贴图的鼠标穿透", () =>
        {
            foreach (var pin in pins.ToArray()) pin.ExitPassThrough();
        });
        NativeMenuItem? single = null;
        if (DesktopCapture.UsesPortal)
        {
            single = new NativeMenuItem("退出单张贴图的鼠标穿透") { Menu = new NativeMenu() };
            menu.Items.Add(single);
            refreshTrayPassThrough = RefreshInteraction;
        }
        void RefreshInteraction()
        {
            interact.IsVisible = pins.Any(p => !p.IsHitTestVisible);
            if (single == null) return;
            single.Menu!.Items.Clear();
            for (int i = 0; i < pins.Count; i++)
            {
                var pin = pins[i];
                if (!pin.IsHitTestVisible)
                    Item(single.Menu,$"{i+1} · {pin.DisplayTitle}",() => RestoreSinglePin(pin));
            }
            single.IsVisible = single.IsEnabled = single.Menu.Items.Count != 0;
        }
        Split();
        var list = new NativeMenuItem("当前贴图（0）") { Menu = new NativeMenu() };
        menu.Items.Add(list);
        var groups = new NativeMenuItem("贴图组") { Menu = new NativeMenu() };
        menu.Items.Add(groups);
        Add("清除本地记录…", ClearLocalHistory);
        Add("打开工作台", () => ActivateEditor(false));
        Add("配置…", ShowPreferences);
        Split();
        Add("检查更新…", CheckClassicUpdate);
        Add("使用说明", OpenClassicHelp);
        Add("退出 FlyPin", Close, exit: true);
        void RefreshKeys()
        {
            conflict.Header = TrayShortcutConflict ?? PortalGrantHint ?? "";
            conflict.IsVisible = !string.IsNullOrEmpty(conflict.Header);
            foreach (var (id, entry) in keys)
            {
                // A portal grant describes the actual shortcut, which can differ
                // from the local editor binding or omit a requested action.
                var chord = grantedKeys != null || DesktopCapture.UsesPortal && !GlobalF1.IsVisible
                    ? grantedKeys?.GetValueOrDefault(WaylandShortcutIds[id])
                    : bindings.Where(x => x.Value == id).Select(x => x.Key.ToString()).FirstOrDefault();
                entry.Item.Header = string.IsNullOrWhiteSpace(chord) ? entry.Name : entry.Name + "    " + chord;
            }
            disable.IsChecked = grantedKeys == null ? GlobalF1.IsChecked != true : grantedKeys.Count == 0;
            pause.IsChecked = PauseFullscreen.IsChecked == true;
            disable.IsEnabled = pause.IsEnabled = retry.IsEnabled = GlobalF1.IsVisible;
            if (waylandShortcutsReady)
            {
                disable.IsChecked = !PortalKeysActive;
                pause.IsEnabled = CanPausePortal;
                disable.IsEnabled = !changingPortalKeys || bindingKeys != null;
                retry.IsEnabled = !changingPortalKeys && bindingKeys == null;
            }
        }
        // Some native menu exporters cache the menu until a property changes.
        // Refresh on successful edits too, not just the next NeedsUpdate event.
        refreshTrayShortcuts = RefreshKeys;
        PortalKeysChanged -= RefreshTrayShortcuts;
        PortalKeysChanged += RefreshTrayShortcuts;
        void RefreshPins()
        {
            keys[3].Item.IsEnabled = closedPins.Count != 0;
            keys[4].Item.IsEnabled = toggle.IsEnabled = list.IsEnabled = pins.Count != 0;
            toggle.Header = pins.Any(p => p.IsVisible) ? "隐藏全部贴图" : "显示全部贴图";
            RefreshInteraction();
            list.Header = $"当前贴图（{pins.Count}）";
            list.Menu!.Items.Clear();
            foreach (var pin in pins)
            {
                var sub = Item(list.Menu, pin.TrayTitle, () =>
                {
                    if (!pins.Contains(pin)) return;
                    bool show = !pin.IsVisible;
                    EndPinSolo();
                    ToggleTrayPin(pin, show);
                    if (show && pin.IsVisible) pin.Activate();
                });
                sub.ToggleType = MenuItemToggleType.CheckBox;
                sub.IsChecked = pin.IsVisible;
            }
            groups.Menu!.Items.Clear();
            Item(groups.Menu, "将可见贴图存为一组…", () => EditTrayGroup(null)).IsEnabled = pins.Any(p=>p.IsVisible);
            var names = PinGroupNames().ToArray();
            var rename = new NativeMenuItem("重命名贴图组") { Menu = new NativeMenu(), IsEnabled = names.Length != 0 };
            var remove = new NativeMenuItem("移除贴图组") { Menu = new NativeMenu(), IsEnabled = names.Length != 0 };
            foreach (var name in names)
            {
                Item(groups.Menu,name,()=>{ if (PinGroupNames().Contains(name)) ShowPinSet(name); });
                Item(rename.Menu!,name,()=>EditTrayGroup(name));
                Item(remove.Menu!,name,()=>EditTrayGroup(name,true));
            }
            groups.Menu.Items.Add(new NativeMenuItemSeparator());
            groups.Menu.Items.Add(rename);
            groups.Menu.Items.Add(remove);
        }
        refreshTrayPins = RefreshPins;
        RefreshKeys();
        RefreshPins();
        menu.NeedsUpdate += (_, _) => { RefreshKeys(); RefreshPins(); };
        return menu;
    }
}
