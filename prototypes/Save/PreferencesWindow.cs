using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private void OpenPreferences(object? sender, RoutedEventArgs args) => ShowPreferences();

    private async void ShowPreferences()
    {
        if (closed || pinExport || capturing || savingImage || quickBusy || CaptureDialog != null ||
            !IsEnabled || OwnedWindows.Any(w => w.IsVisible)) return;
        try
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            if (!IsVisible) Show();
            Activate();
            var dialog = new Window
            {
                Title = "FlyPin 设置", WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Width = 570, Height = 480, MinWidth = 440, MinHeight = 360
            };
            var status = Note("");
            var close = new Button { Content = "完成", IsCancel = true, MinWidth = 76,
                HorizontalContentAlignment = HorizontalAlignment.Center };
            close.Classes.Add("accent");
            close.Click += (_, _) => dialog.Close(true);

            static TextBlock Note(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center, FontSize = 13 };
            static Grid Row(Control label, Control action)
            {
                var row = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 16 };
                Grid.SetColumn(action, 1);
                row.Children.Add(label);
                row.Children.Add(action);
                return row;
            }
            static TabItem Page(string name, params Control[] controls)
            {
                var panel = new StackPanel { Spacing = 18, Margin = new Thickness(2,16,12,8) };
                foreach (var item in controls) panel.Children.Add(item);
                return new TabItem { Header = name, Content = new ScrollViewer { Content = panel } };
            }
            Button ActionButton(string text, Func<Task> action)
            {
                var button = new Button { Content = text, MinWidth = 96, HorizontalContentAlignment = HorizontalAlignment.Center };
                button.Click += async (_, _) =>
                {
                    status.Text = "";
                    button.IsEnabled = false;
                    try { await action(); }
                    catch (Exception error) { status.Text = error.Message; }
                    finally { button.IsEnabled = true; }
                };
                return button;
            }

            var theme = new ComboBox { ItemsSource = new[] { "跟随系统", "浅色", "深色" },
                SelectedIndex = DesktopTheme.Index, MinWidth = 135 };
            AutomationProperties.SetName(theme, "界面主题");
            theme.SelectionChanged += (_, _) =>
            {
                if (theme.SelectedIndex < 0 || theme.SelectedIndex == DesktopTheme.Index) return;
                try { DesktopTheme.Save(theme.SelectedIndex); status.Text = "界面主题已保存"; }
                catch (Exception error) { theme.SelectedIndex = DesktopTheme.Index; status.Text = error.Message; }
            };

            Control Switch(string title, Func<(bool Enabled, string? Unavailable)> read, Action<bool> change,
                string description = "")
            {
                var check = new CheckBox { Content = title };
                var hint = Note("");
                void Refresh()
                {
                    try
                    {
                        var (enabled, reason) = read();
                        check.IsChecked = enabled;
                        check.IsEnabled = reason == null;
                        hint.Text = reason ?? description;
                    }
                    catch (Exception error) { check.IsEnabled = false; hint.Text = error.Message; }
                    hint.IsVisible = hint.Text?.Length > 0;
                }
                Refresh();
                check.Click += (_, _) =>
                {
                    try { change(check.IsChecked == true); status.Text = "设置已保存"; }
                    catch (Exception error) { status.Text = error.Message; }
                    Refresh();
                };
                return new StackPanel { Children = { check, hint } };
            }
            var closeToTray = Switch("关闭主窗口时收至托盘",
                () => (CloseToTrayPreference.Read(Portable.Data), null),
                enabled => CloseToTrayPreference.Write(Portable.Data, enabled));
            ToolTip.SetTip(closeToTray, "系统托盘可用时，关闭主窗口后 FlyPin 会继续运行。要完全退出，请在托盘菜单中选择“退出 FlyPin”。");
            Control documents = OperatingSystem.IsWindows()
                ? Switch("在截图记录和视频的“打开方式”中显示 FlyPin",
                    () => (FileManagerIntegration.Documents(null), null),
                    enabled => FileManagerIntegration.Documents(enabled),
                    "适用于 .flypin、MP4 和 WebM。保留当前默认应用。")
                : new Border { IsVisible = false };
            var shortcuts = Row(Note("全局快捷键"), ActionButton("更改快捷键", () => ConfigureBindings(dialog)));
            shortcuts.IsVisible = GlobalF1.IsVisible;
            var commands = Row(Note("在系统中绑定截图、贴图等操作"),
                ActionButton(DesktopCapture.UsesPortal && canReactivate ? "系统快捷键" : "快捷键命令",
                    () => ShowShortcutCommands(dialog)));
            var updates = Row(Note("启动时检查本地更新"), ActionButton("更新设置", () => ConfigureUpdates(dialog)));
            updates.IsVisible = PortableLaunch.Managed;

            var quick = Note("");
            var archive = Note("");
            var historyInfo = Note("");
            var regions = Note("");
            void RefreshSaving()
            {
                static string Count(bool region)
                {
                    try
                    {
                        int value = HistorySettings.Read(Portable.Data, region);
                        return value == 0 ? "已关闭" : $"保留最近 {value} 条";
                    }
                    catch { return "请重新设置"; }
                }
                try { quick.Text = "快速保存\n" + QuickOptions.Read().DirectoryPath(); }
                catch { quick.Text = "快速保存目录不可用"; }
                try
                {
                    var options = CaptureArchiveOptions.Read();
                    archive.Text = options.Enabled ? "自动留存成品图\n" + options.Output().DirectoryPath() : "自动留存成品图 · 已关闭";
                }
                catch { archive.Text = "自动留存设置不可用，请重新设置"; }
                historyInfo.Text = "截图历史 · 原图 · " + Count(false);
                regions.Text = "选区记忆 · " + Count(true);
            }
            RefreshSaving();
            var folder = Note(Portable.Data);
            var data = Row(folder, ActionButton("打开数据目录", async () =>
            {
                Directory.CreateDirectory(Portable.Data);
                using var item = await dialog.StorageProvider.TryGetFolderFromPathAsync(new Uri(Path.GetFullPath(Portable.Data)));
                if (item == null || !await dialog.Launcher.LaunchFileAsync(item))
                    throw new IOException("无法打开数据目录，请检查访问权限。");
            }));

            Button Link(string text, string uri) => ActionButton(text, async () =>
            {
                if (!await dialog.Launcher.LaunchUriAsync(new Uri(uri)))
                    throw new IOException("无法打开浏览器，请检查默认浏览器设置。");
            });
            var version = typeof(SaveWindow).Assembly.GetName().Version?.ToString(3);
            string mod = OperatingSystem.IsMacOS() ? "Cmd" : "Ctrl";
            var tabs = new TabControl { ItemsSource = new[] {
                Page("常规", Row(Note("界面主题"), theme),
                    closeToTray,
                    Switch("录制隐形", DesktopWindowPrivacy.State,
                        enabled => DesktopWindowPrivacy.Set(dialog, enabled),
                        "默认关闭。开启后，支持此设置的录屏和截图工具会排除 FlyPin 窗口，包括贴图、问答和弹窗。截取本程序时请先关闭。"),
                    Switch("登录后启动 FlyPin", LoginStartup.Read, LoginStartup.Set),
                    Switch(OperatingSystem.IsWindows() ? "图片右键菜单显示「使用 FlyPin 打开」" : "图片打开方式中显示 FlyPin",
                        FileManagerIntegration.Read, FileManagerIntegration.Set),
                    documents,
                    Switch("从文件管理器打开图片时直接贴图",
                        () => (OpenAsPins.Read(Portable.Data), null),
                        enabled => OpenAsPins.Write(Portable.Data, enabled),
                        "默认在编辑器打开。开启后，从系统或命令行传入的图片会置顶显示。编辑器内的“打开”不受影响。"),
                    shortcuts, commands, updates),
                Page("截图",
                    Switch("松开鼠标后显示选区工具栏",
                        () => (RegionReleasePreference.ShowToolbar(), null),
                        enabled => RegionReleasePreference.Write(Portable.Data, enabled),
                        "默认松开鼠标即确认截图。开启后可先微调选区。按住 Shift 松开鼠标，可临时反转本次操作。"),
                    Row(Note("辅助线、放大镜、吸附和多层截图光标"), ActionButton("选区辅助", () => ConfigureGuides(dialog))),
                    Row(Note("按钮顺序、显示位置和图标模式"), ActionButton("选区工具栏", () => ConfigureRegionToolbar(dialog))),
                    Row(Note("微调选区内的双击和中键操作"), ActionButton("鼠标操作", () => ConfigureSelectionMouse(dialog))),
                    Note("按住 Alt 对齐画面。F2 临时切换控件或整窗吸附。F1 可再次截图。"),
                    Note($"微调时按 {mod}+C 复制、{mod}+T 贴图、{mod}+S 打开保存编辑器，按 Shift+C 识字、T 翻译、Q 加入问答。"),
                    Note("单屏矩形选区可按 L 开始长截图，Shift+L 横向拼接，G 打开录屏选项。"),
                    Row(Note("默认方向、回滚裁切和自动滚动"), ActionButton("长截图", () => ConfigureLongCapture(dialog))),
                    OcrCopySwitch(status)),
                Page("保存与历史",
                    Row(quick, ActionButton("快速保存设置", async () => { await ConfigureQuick(dialog); RefreshSaving(); })),
                    Row(archive, ActionButton("自动留存设置", async () => { await ConfigureArchive(dialog); RefreshSaving(); })),
                    Row(historyInfo, ActionButton("原图历史", async () => { await HistorySettings.Show(this, dialog); RefreshSaving(); })),
                    Row(regions, ActionButton("选区记忆", async () => { await HistorySettings.Show(this, dialog, true); RefreshSaving(); })),
                    data,
                    Row(Note("从其他 FlyPin 目录导入或撤销    Ctrl+Alt+I"), ActionButton("迁移资料", () => ImportProfile(dialog)))),
                Page("贴图", PinSessionPreferences(dialog, status)),
                Page("配置",
                    Note("常用设置包括主题、关闭时收至托盘、选区操作与工具栏、辅助线、长截图、识字复制、快捷键、历史上限、自定义截图和快速保存。XML 包含快速保存路径，分享前请检查目录名。密钥、历史内容和贴图不会写入文件。"),
                    Row(Note("将当前常用设置保存到 XML"), ActionButton("导出设置", async () => status.Text = await ExportSettings(dialog))),
                    Row(Note("打开设置文件，预览更改后再应用"), ActionButton("导入设置", async () => status.Text = await ImportSettings(dialog, false))),
                    Row(Note("仅恢复以上常用设置"), ActionButton("恢复默认", async () => status.Text = await ImportSettings(dialog, true))),
                    Row(Note("取消待办，或撤销最近一次资料或设置导入"), ActionButton("管理导入", () => ImportProfile(dialog)))),
                Page("关于", new TextBlock { Text = $"FlyPin   {version}", FontSize = 23, FontWeight = FontWeight.SemiBold },
                    Row(Note("核对签名清单和本机所需的完整包"), ActionButton("离线更新", () => ShowOfflinePackage(dialog))),
                    Row(Note("手动检查签名清单并下载更新，不会自动联网。"), ActionButton("从链接更新", () => ShowPackageLink(dialog))),
                    Row(Note("检查录屏、音频与文字识别组件"), ActionButton("检查与修复", () => ShowRuntimeRepair(dialog))),
                    Note("F1 截图    Ctrl+H 截图历史    Ctrl+Shift+S 快速保存"),
                    Row(Note("截图、标注、贴图与录屏操作说明"), Link("使用手册", "https://github.com/RoamerFly/flypin/blob/main/manual/usage.md")),
                    Row(Note("在 GitHub 查看或反馈问题，提交前请移除私人信息。"), Link("反馈问题", "https://github.com/RoamerFly/flypin/issues")))
            }};
            tabs.SelectionChanged += (sender, e) => { if (e.Source == tabs) status.Text = ""; };
            var footer = Row(status, close);
            Grid.SetRow(footer, 1);
            dialog.Content = new Grid { RowDefinitions = new("*,Auto"), RowSpacing = 14,
                Margin = new Thickness(22,12,22,18), Children = { tabs, footer } };
            dialog.Opened += (_, _) => theme.Focus();
            await ShowSettingsDialog(dialog, this);
        }
        catch (Exception error) { if (!closed) Report(error.Message); }
    }

    private Control PinSessionPreferences(Window owner, TextBlock status)
    {
        var restore = new CheckBox { Content = "下次启动时恢复贴图与分组" };
        var ask = new CheckBox { Content = "关闭贴图前询问" };
        var summary = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13 };
        var retry = new Button { Content = "重新读取贴图设置" };
        var panel = new StackPanel { Spacing = 12, Children = { restore, summary, ask, retry } };
        PinSessionSettings? current = null;
        bool saving = false;
        void Display()
        {
            restore.IsChecked = current?.RestoreSession;
            ask.IsChecked = current?.ConfirmPinClose;
            restore.IsEnabled = ask.IsEnabled = current != null;
            retry.IsVisible = current == null;
            if (current != null)
                summary.Text = current.RestoreSession
                    ? "下次启动时恢复普通贴图、分组和最近关闭的贴图记录。实时窗口绑定只在本次运行中有效。"
                    : "已停止自动保存贴图会话。仍可逐张选择“重启后保留”。实时窗口绑定不会保存。";
        }
        void Read()
        {
            try { current = PinSessionSettings.Load(Portable.Data); }
            catch (Exception error)
            {
                current = null;
                summary.Text = "无法读取贴图设置，已保留原文件。" + error.Message;
            }
            Display();
        }
        async Task Change()
        {
            if (saving || current == null) return;
            var next = new PinSessionSettings(restore.IsChecked == true, ask.IsChecked == true);
            if (next == current) return;
            saving = true;
            panel.IsEnabled = false;
            status.Text = "";
            try
            {
                if (current.RestoreSession && !next.RestoreSession && !await ConfirmStopPinRecovery(owner)) return;
                if (closed || !owner.IsVisible) return;
                await Task.Run(() => next.Store(Portable.Data));
                current = next;
                ApplyPinSessionSettings(next);
                status.Text = "贴图设置已保存";
            }
            catch (Exception error)
            {
                status.Text = (current == next ? "设置已保存，应用时遇到问题。" : "未能保存贴图设置。") + error.Message;
            }
            finally
            {
                saving = false;
                panel.IsEnabled = true;
                Display();
            }
        }
        Read();
        owner.Closing += (_, e) => { if (saving) e.Cancel = true; };
        retry.Click += (_, _) => Read();
        restore.Click += async (_, _) => await Change();
        ask.Click += async (_, _) => await Change();
        return panel;
    }

    private async Task<bool> ConfirmStopPinRecovery(Window owner)
    {
        var cancel = new Button { Content = "取消", IsCancel = true, IsDefault = true };
        var stop = new Button { Content = "关闭并移除自动副本" };
        var confirm = new Window
        {
            Title = "关闭贴图会话恢复", WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 460, SizeToContent = SizeToContent.Height, CanResize = false,
            Content = new StackPanel { Margin = new Thickness(22), Spacing = 14, Children = {
                new TextBlock { Text = "停止自动保存贴图会话？", FontSize = 18, FontWeight = FontWeight.SemiBold },
                new TextBlock { TextWrapping = TextWrapping.Wrap,
                    Text = "FlyPin 将移除自动建立的贴图、分组和最近关闭记录的恢复副本。下次启动时无法再从这些副本恢复。" },
                new TextBlock { TextWrapping = TextWrapping.Wrap,
                    Text = "已导出的图片、截图历史，以及逐张选择“重启后保留”的贴图会保留。" },
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 10, Children = { cancel, stop } }
            } }
        };
        cancel.Click += (_, _) => confirm.Close(false);
        stop.Click += (_, _) => confirm.Close(true);
        confirm.Opened += (_, _) => cancel.Focus();
        return await ShowSettingsDialog(confirm, owner);
    }
}
