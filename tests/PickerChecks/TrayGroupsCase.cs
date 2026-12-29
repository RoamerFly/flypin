#if CLASSIC_NATIVE
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Evidence = FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckTrayGroups(IClassicDesktopStyleApplicationLifetime app)
    {
        if (app.MainWindow != this || !workbench || IsVisible || canReactivate || tray != null || registered.Count != 0 ||
            shortcutProfileRead || portalKeys != null || bindings.Count != 0 || pins.Count != 0 || closedPins.Count != 0 ||
            Portable.Data != Path.Combine(Path.GetFullPath(Evidence.Root),"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Requires a detached workbench without shortcuts or saved data");
        string[] all = ["layout","active"];
        var cases = Environment.GetEnvironmentVariable("FLYPIN_TRAY_GROUPS")?.Split(',') ?? all;
        if (cases.Except(all).Any() || cases.Distinct().Count() != cases.Length)
            throw new ArgumentException("Unknown or repeated tray case");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(22));
        Task Wait(Func<bool> ready,string step) => InkUndoCase.Until(ready,step,deadline.Token);
        static string[] Rows(NativeMenu menu)
        {
            var labels = new List<string>();
            foreach (var row in menu.Items)
                if (row is NativeMenuItemSeparator) labels.Add("|");
                else if (row is NativeMenuItem item && item.IsVisible) labels.Add(item.Header ?? "");
            return labels.ToArray();
        }
        // NativeMenuItemSeparator derives from NativeMenuItem. It participates in
        // row order, but has no command whose enabled state can be compared.
        static IEnumerable<NativeMenuItem> Commands(NativeMenu menu) =>
            menu.Items.OfType<NativeMenuItem>().Where(i => i is not NativeMenuItemSeparator && i.IsVisible);
        static NativeMenuItem Item(NativeMenu menu,string name) =>
            Commands(menu).Single(i => i.Header?.Split("    ")[0] == name);
        static void Invoke(NativeMenuItem item)
        {
            if (!item.IsEnabled || !item.IsVisible) throw new IOException("Unavailable menu command "+item.Header);
            typeof(NativeMenuItem).GetMethods(BindingFlags.NonPublic|BindingFlags.Instance)
                .Single(m => m.Name.EndsWith(".RaiseClicked",StringComparison.Ordinal)).Invoke(item,null);
        }
        // SetupShortcut is deliberately absent. Exercise only display state and
        // the NativeMenu model, without a desktop icon or any registrations.
        bool portal = DesktopCapture.UsesPortal;
        GlobalF1.IsVisible = !portal;
        PauseFullscreen.IsVisible = !portal;
        pinSession = new PinSessionSettings(false,false);
        foreach (string part in cases)
        {
            bindings = ShortcutProfile.Parse(ShortcutProfile.Defaults);
            shortcutError = null;
            grantedKeys = null;
            GlobalF1.IsChecked = !portal;
            PauseFullscreen.IsChecked = false;
            var menu = BuildClassicTrayMenu();
            var groups = Item(menu,"贴图组").Menu!;
            var disable = Item(menu,"禁用全局快捷键");
            var pause = Item(menu,"全屏时暂停快捷键");
            var retry = Item(menu,"重新注册快捷键");
            if (part == "layout")
            {
                string WithHint(string text,string key) => portal ? text : text+"    "+key;
                string[] order = [
                    WithHint("截图","F1"),WithHint("自定义 / 延时截图","Alt+1"),"截图并复制","打开图片 / 多图拼接…",
                    "网页录课…","截图历史…",WithHint("贴出剪贴板内容","Ctrl+2"),"打开图片为贴图…",
                    WithHint("恢复上次关闭的贴图","Ctrl+3"),WithHint("关闭全部贴图","Alt+2"),"显示全部贴图","|",
                    "禁用全局快捷键","全屏时暂停快捷键","重新注册快捷键","|",
                    "当前贴图（0）","贴图组","清除本地记录…","打开工作台","配置…","|","检查更新…","使用说明","退出 FlyPin"];
                var actual = Rows(menu);
                File.WriteAllLines(Path.Combine(Evidence.Root,"tray-layout.txt"),actual);
                Evidence.Check(actual.SequenceEqual(order),"F10-06 default commands, all separators and shortcut hints: "+
                    string.Join(" / ",actual));
                string[] unavailable = ["恢复上次关闭的贴图","关闭全部贴图","显示全部贴图","当前贴图（0）"];
                Evidence.Check(Commands(menu).Where(i => !i.IsEnabled)
                    .Select(i => i.Header!.Split("    ")[0]).Order().SequenceEqual(unavailable.Concat(portal
                    ? new[] { "禁用全局快捷键","全屏时暂停快捷键","重新注册快捷键" } : Array.Empty<string>()).Order()) &&
                    Item(menu,"当前贴图（0）").Menu!.Items.Count == 0 && disable.IsChecked == portal && !pause.IsChecked &&
                    disable.ToggleType == MenuItemToggleType.CheckBox && pause.ToggleType == MenuItemToggleType.CheckBox,
                    "F10-06 empty pins and recovery, checked state, unavailable commands and platform restrictions");
                Evidence.Check(Rows(groups).SequenceEqual(["将可见贴图存为一组…","|","重命名贴图组","移除贴图组"]) &&
                    Commands(groups).Count() == 3 && Commands(groups).All(i => !i.IsEnabled) &&
                    Item(groups,"重命名贴图组").Menu!.Items.Count == 0 && Item(groups,"移除贴图组").Menu!.Items.Count == 0,
                    "F10-06 empty groups preserve separator and disabled editing commands: "+
                    string.Join(" / ",Commands(groups).Select(i => i.Header+" enabled="+i.IsEnabled)));
                Evidence.Check(TrayPrimaryAction == DesktopAction.Capture &&
                    ClassicHelp.Equals("https://github.com/RoamerFly/flypin#readme",StringComparison.OrdinalIgnoreCase),
                    "F10-25 default capture and README destination retained");
                await new PreferenceEditor(this,new ClassicPreferences()).VerifyTrayMaintenance(deadline.Token);
                continue;
            }

            if (portal)
            {
                grantedKeys = new Dictionary<string,string> { ["capture"]="Super+Print", ["capture-copy"]="Ctrl+F9" };
                PortalKeysChanged?.Invoke();
                Evidence.Check(Item(menu,"截图").Header == "截图    Super+Print" &&
                    Item(menu,"截图并复制").Header == "截图并复制    Ctrl+F9" &&
                    Item(menu,"贴出剪贴板内容").Header == "贴出剪贴板内容" &&
                    !disable.IsChecked && !disable.IsEnabled && !pause.IsEnabled && !retry.IsEnabled,
                    "F10-06 simulated portal grants show only assigned hints on the same menu");
            }
            else
            {
                bindings = ShortcutProfile.Parse(["F9","","Alt+1","Ctrl+3","Alt+2","Ctrl+Shift+9"]);
                PauseFullscreen.IsChecked = true;
                RefreshTrayShortcuts();
                Evidence.Check(Item(menu,"截图").Header == "截图    F9" &&
                    Item(menu,"截图并复制").Header == "截图并复制    Ctrl+Shift+9" &&
                    Item(menu,"贴出剪贴板内容").Header == "贴出剪贴板内容" &&
                    !disable.IsChecked && pause.IsChecked && pause.IsEnabled && retry.IsEnabled,
                    "F10-06 remap and clear shortcut hints and refresh pause check on the same menu");
            }
            shortcutError = "F9 已被占用，将自动重试。";
            RefreshTrayShortcuts();
            const string summary = "F9 已被占用，可从托盘操作";
            Evidence.Check(Rows(menu)[0] == summary && !Item(menu,summary).IsEnabled,
                "F10-06 simulated conflict first and disabled, with original tray fallback message");

            var bar = new Window { Width=320,Height=60,Title="FlyPin 滚动截图" };
            var before = Rows(menu);
            int configured = 0;
            bar.Show();
            try
            {
                using var session = AttachScrollController(bar,() => throw new IOException("Unexpected finish"),
                    configure: () => configured++);
                scrollController!.AttachMenu(menu);
                var withScroll = before.ToList();
                withScroll.InsertRange(2,["结束长截图","找回长截图控制窗","完成长截图"]);
                Evidence.Check(Rows(menu).SequenceEqual(withScroll),"F10-06 stop immediately after capture despite conflict row");
                Invoke(Item(menu,"配置…"));
                await Wait(() => configured == 1,"scroll settings dispatch");
                shortcutError = null;
                RefreshTrayShortcuts();
                Evidence.Check(Rows(menu).SequenceEqual(withScroll.Skip(1)) && app.Windows.All(w => !w.IsVisible || w == bar),
                    "F10-25 active scroll receives configuration, only conflict row removed on recovery");
            }
            finally { bar.Close(); }
            Evidence.Check(Rows(menu).SequenceEqual(before.Skip(1)),"F10-25 transient scroll commands removed on detach");

            var pin = new PinWindow("分组示例",Report);
            AddPin(pin);
            try
            {
                await Wait(() => Rows(menu).Contains("当前贴图（1）"),"cached pin count");
                pin.ChangeGroups(["测试组"]);
                await Wait(() => Rows(groups).Contains("测试组"),"cached group name");
                CommitClosedPins([new(null,false,"可恢复",null,[],null)],[]);
                await Wait(() => Item(menu,"恢复上次关闭的贴图").IsEnabled,"cached closed list");
                Evidence.Check(Item(menu,"隐藏全部贴图").IsEnabled && Item(menu,"关闭全部贴图").IsEnabled &&
                    Item(menu,"当前贴图（1）").Menu!.Items.OfType<NativeMenuItem>().Single().IsChecked &&
                    Rows(groups).SequenceEqual(["将可见贴图存为一组…","测试组","|","重命名贴图组","移除贴图组"]) &&
                    Commands(groups).Count() == 4 && Commands(groups).All(i => i.IsEnabled) &&
                    Rows(Item(groups,"重命名贴图组").Menu!).SequenceEqual(["测试组"]) &&
                    Rows(Item(groups,"移除贴图组").Menu!).SequenceEqual(["测试组"]),
                    "F10-06 cached menus follow named membership, submenus, visibility and available recovery");
                pin.GroupVisible(false,0);
                CommitClosedPins([],[]);
                await Wait(() => !Item(groups,"将可见贴图存为一组…").IsEnabled &&
                    !Item(menu,"恢复上次关闭的贴图").IsEnabled,"hidden pin and cleared recovery");
                Evidence.Check(Item(menu,"显示全部贴图").IsEnabled && Item(groups,"移除贴图组").IsEnabled &&
                    !Item(menu,"当前贴图（1）").Menu!.Items.OfType<NativeMenuItem>().Single().IsChecked,
                    "F10-06 hiding last visible member disables save-group only and clears pin checkmark");
            }
            finally { pin.ExitSession(false); }
            await Wait(() => Rows(menu).Contains("当前贴图（0）") && !Rows(groups).Contains("测试组"),"empty cached menu");
        }
        Evidence.Check(registered.Count == 0 && tray == null && portalKeys == null,"F10-06 isolated menu, no native registrations");
    }

    private sealed partial class PreferenceEditor
    {
        internal async Task VerifyTrayMaintenance(CancellationToken token)
        {
            // Open only a synthetic draft. No reads of credentials or login settings.
            unavailable["privacy"]=unavailable["login"]=unavailable["menu"]=unavailable["documents"]=null;
            OpenDraft(new PreferenceDraft { Quick=QuickOptions.Defaults with { Folder=Evidence.Root } },"关于");
            var modal = host.ShowSettingsDialog(view,host);
            try
            {
                bool Has(string label) => view.Rows.GetVisualDescendants().OfType<Button>().Any(b =>
                    b.Content as string == label && b.IsVisible && b.IsEnabled);
                await InkUndoCase.Until(() => view.IsVisible && Has("检查与修复"),"about maintenance",token);
                Evidence.Check(Has("检查更新…") && Has("离线更新") && Has("回退到旧版…") == PortableLaunch.Managed,
                    "F10-25 repair and offline maintenance under About; rollback available only to managed bundles");
                view.Navigation.Children.OfType<Button>().Single(b => b.Content as string == "导入与导出")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await InkUndoCase.Until(() => Has("管理导入"),"migration tools",token);
                Evidence.Check(Has("导出配置…") && Has("导入配置…"),"F10-25 migration tools remain under Import and Export");
            }
            finally { view.Close(false); await modal.WaitAsync(token); }
        }
    }
}
#endif
