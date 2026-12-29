#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.VisualTree;
using FlyPin.Core;

namespace FlyPin.Desktop;

// Compiled only into the isolated desktop harness. No tray installation,
// OS registrations, real shortcuts, clipboard operations or network requests.
public partial class SaveWindow
{
    private sealed class DummyKey : GlobalShortcut
    {
        internal int Releases;
        public override void Dispose() => Releases++;
    }

    internal async Task VerifySettingsInteraction(string output)
    {
        static void Check(bool ok, string message) => ClassicDesktopCheck.Check(ok, message);
        if (Path.GetFullPath(Portable.Data) != Path.GetFullPath(Path.Combine(output, "env", "data")) ||
            tray != null || canReactivate || registered.Count > 0) throw new IOException("Non-isolated session");
        string phase = Environment.GetEnvironmentVariable("FLYPIN_SETTINGS_PART") ?? "all";
        if (phase is not ("all" or "tray" or "text" or "text-state" or "settings" or "login" or "detail" or "layout" or "about-style"))
            throw new ArgumentException("Unknown settings increment");
        Show();
        await Task.Delay(110);
        GlobalF1.IsVisible = true;
        GlobalF1.IsChecked = true;
        PauseFullscreen.IsChecked = false;
        if (phase is "all" or "tray")
        {
            canReactivate = true;
            bool Hide(bool programmatic, bool trayVisible = true) =>
                ShouldHideWorkbench(programmatic, WindowCloseReason.WindowClosing, trayVisible);
            Check(Hide(false) && !Hide(true) && !Hide(false, false), "F10-04 close vs explicit tray exit and no host");
            CloseToTrayPreference.Write(Portable.Data, false);
            Check(!Hide(false), "F10-04 disabled close-to-tray");
            CloseToTrayPreference.Write(Portable.Data, true);
            pinExport = true;
            Check(!Hide(false), "F10-04 child save editor never hides the host");
            pinExport = false;
            canReactivate = false;
            Check(TrayPrimaryAction == DesktopAction.Capture && RegionReleasePreference.ShowToolbar(),
                "F10-05 tray primary opens ordinary capture with toolbar on release");

            bindings = ShortcutProfile.Parse(["F1", "Ctrl+2", "", "", "", ""]);
            var menu = BuildClassicTrayMenu();
            NativeMenuItem Item(string header) => menu.Items.OfType<NativeMenuItem>().Single(i => i.Header == header);
            var disabled = Item("禁用全局快捷键");
            var pause = Item("全屏时暂停快捷键");
            ToggleTrayShortcuts(false);
            ToggleTrayShortcuts(true);
            Check(disabled.IsChecked && pause.IsChecked && GlobalF1.IsChecked == false &&
                PauseFullscreen.IsChecked == true && disabled.IsEnabled && pause.IsEnabled,
                "F10-08 native menu toggles and checkmarks update together");
            ToggleTrayShortcuts(false);
            ToggleTrayShortcuts(true);
            Check(!disabled.IsChecked && !pause.IsChecked && Item(RetryShortcutLabel).IsEnabled,
                "F10-08 enabled after restoring switches");
            var primary = new ShortcutBinding("F1", 0);
            bool conflict = true;
            int made = 0;
            GlobalShortcut Register(ShortcutBinding binding)
            {
                if (conflict && binding == primary) throw new IOException("mock conflict");
                made++;
                return new DummyKey();
            }
            Check(SyncBindings(true, false, true, Register) && made == 1 && registered.Count == 1,
                "F10-09 conflicting binding leaves unrelated shortcut live");
            var retained = (DummyKey)registered.Single().Value;
            conflict = false;
            Check(!SyncBindings(true, false, true, Register) && made == 2 && registered.Count == 2 &&
                !SyncBindings(true, false, true, Register) && made == 2 && retained.Releases == 0,
                "F10-09 retry fills just the missing shortcut, repeated retry does not duplicate it");
            SyncBindings(true, true, true, Register);
            Check(registered.Count == 0 && retained.Releases == 1 && !SyncBindings(true, false, false, Register) &&
                made == 4 && registered.Count == 2, "F10-08 fullscreen pause releases, resuming restores both keys");
            var active = registered.Values.Cast<DummyKey>().ToArray();
            ReleaseBindings();
            Check(registered.Count == 0 && active.All(k => k.Releases == 1), "F10-04 exit releases every active shortcut once");
            bindings.Clear();
            refreshTrayShortcuts = null;
        }
        if (phase is "all" or "text" or "text-state") await CheckTextCommands(phase != "text-state");
        if (phase is "all" or "detail")
        {
            var question = new QuestionWindow(this);
            try
            {
                var draftInput = question.FindControl<TextBox>("Draft")!;
                var names = draftInput.ContextMenu!.Items.OfType<MenuItem>().Select(m => m.Header as string).ToArray();
                Check(names.SequenceEqual(["撤销","剪切","复制","粘贴","删除","全选","添加原图","粘贴图片"]),
                    "F10-26 question draft keeps plain-text editing and image actions");
            }
            finally { question.Close(); }
        }
        if (phase is "all" or "detail" or "layout" or "about-style")
        {
            var view = new ClassicPreferences();
            await new PreferenceEditor(this, view).CheckStartupRetry(phase);
        }
        if (phase is "all" or "settings" or "login")
        {
            var preferences = new ClassicPreferences();
            var editor = new PreferenceEditor(this, preferences);
            await editor.CheckDraftInteraction(phase != "login", phase != "settings");
        }
    }

    private async Task CheckTextCommands(bool inspectHeaders)
    {
        static void Check(bool ok, string message) => ClassicDesktopCheck.Check(ok, message);
        static string[] Headers(TextBox field) => field.ContextMenu!.Items.OfType<MenuItem>()
            .Select(i => i.Header?.ToString() ?? "").ToArray();
        var readOnly = new TextBox { Text = "结果", IsReadOnly = true, AcceptsReturn = true };
        var hidden = new TextBox { Text = "sample", PasswordChar = '●' };
        ConfigureEditor(readOnly);
        ConfigureEditor(hidden);
        var window = new Window { Width = 320, Height = 200, Content = new StackPanel { Children = { readOnly, hidden } } };
        try
        {
            window.Show();
            await Task.Delay(100);
            string[] shortMenu = ["撤销", "剪切", "复制", "粘贴", "删除", "全选"];
            if (inspectHeaders) Check(Headers(Stem).SequenceEqual(shortMenu) && Headers(Folder).SequenceEqual(shortMenu) &&
                Headers(readOnly).SequenceEqual(shortMenu) && workbenchNote?.ContextMenu != null &&
                Headers(workbenchNote).SequenceEqual(shortMenu),
                "F10-26 filename, path, workbench note and multiline menu roles");
            async Task<Dictionary<string, MenuItem>> Open(TextBox input)
            {
                input.Focus();
                input.SelectAll();
                input.ContextMenu!.Open(input);
                await Task.Delay(70);
                return input.ContextMenu.Items.OfType<MenuItem>().ToDictionary(i => (string)i.Header!);
            }
            var output = await Open(readOnly);
            Check(output["复制"].IsEnabled && output["全选"].IsEnabled &&
                new[] { "剪切", "删除", "撤销", "粘贴" }.All(s => !output[s].IsEnabled),
                "F10-26 read-only result enables only copy and select all: " + string.Join("/",output.Where(p => p.Value.IsEnabled).Select(p => p.Key)));
            readOnly.ContextMenu!.Close();
            var masked = await Open(hidden);
            Check(!masked["复制"].IsEnabled && !masked["剪切"].IsEnabled && masked["删除"].IsEnabled,
                "F10-26 password selection allows deletion but cannot copy or cut");
            hidden.IsReadOnly = true;
            masked["删除"].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check(hidden.Text == "sample", "F10-26 late read-only change stops pending delete");
        }
        finally { window.Close(); }
    }

    private sealed partial class PreferenceEditor
    {
        internal async Task CheckStartupRetry(string phase)
        {
            static void Check(bool ok, string message) => ClassicDesktopCheck.Check(ok, message);
            unavailable["privacy"] = unavailable["menu"] = unavailable["documents"] = "模拟的不可用操作";
            unavailable["login"] = "现有启动项属于其他程序";
            OpenDraft(new PreferenceDraft { Login = false, Tray = false }, "系统");
            var closed = host.ShowSettingsDialog(view, host);
            await Task.Delay(100);
            bool Retry() => view.Rows.GetVisualDescendants().OfType<Button>().Any(b => b.Content as string == "重新检查");
            if (phase is "all" or "detail")
            {
                Check(Retry(), "F10-20 unavailable startup exposes recheck");
                RefreshStartup(() => (true, null));
                await Task.Delay(80);
                Check(!Retry() && draft.Login && original.Login && !draft.Tray,
                    "F10-20 after startup conflict resolves reread only login, no activation or lost draft");
            }
            if (phase != "about-style")
            {
                await CheckMouseLayout();
            }
            Display("关于");
            await ClassicDesktopCheck.Snap(view, "settings-about");
            var buttons = view.Rows.GetVisualDescendants().OfType<Button>().Where(b => b.Content is string).ToArray();
            Check(buttons.Length == 7 && buttons[0].Classes.Contains("primary") &&
                buttons.All(b => b.Width == 188 && b.Bounds.Height >= 37),
                "F10-16 About actions use classic widths, heights and primary appearance");
            view.Close(false);
            await closed;
        }

        private async Task CheckMouseLayout()
        {
            static void Check(bool ok, string message) => ClassicDesktopCheck.Check(ok, message);
            Display("鼠标");
            await ClassicDesktopCheck.Snap(view,"settings-mouse");
            var boxes = view.Rows.GetVisualDescendants().OfType<ComboBox>().ToArray();
            var nav = view.Navigation.Children[0];
            var apply = view.ApplyButton;
            static bool Fits(Control c, int w, int h) => c.Width == w && c.Height == h &&
                Math.Abs(c.Bounds.Width - w) < 1 && Math.Abs(c.Bounds.Height - h) < 1;
            Check(Fits(nav,150,34) && Fits(apply,105,37) &&
                boxes.Length == 2 && boxes.All(b => b.Width == 188),
                $"F10-16 legacy 150x34 navigation, 105x37 footer, 188 selection inputs ({nav.Bounds.Size}, {apply.Bounds.Size}, {boxes.Length} boxes)");
            var actions = boxes[0].ItemsSource!.Cast<string>().ToArray();
            Check(actions.SequenceEqual(["无动作", "复制截图", "置顶贴图", "另存为…", "识字", "快速保存", "取消截图"]),
                "F10-19 mouse selector follows original seven actions");
        }

        internal async Task CheckDraftInteraction(bool controls, bool login)
        {
            static void Check(bool ok, string message) => ClassicDesktopCheck.Check(ok, message);
            static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            unavailable["privacy"] = unavailable["menu"] = unavailable["documents"] = "模拟的不可用操作";
            unavailable["login"] = null;
            var sample = new PreferenceDraft
            {
                Login = true, Pause = true, Tray = false,
                Translation = new LanguageService(false, 2, "sample", "mock")
            };
            if (controls)
            {
                OpenDraft(sample, "快捷键与动作");
                var closed = host.ShowSettingsDialog(view, host);
                await Task.Delay(130);
                var inputs = view.Rows.GetVisualDescendants().OfType<TextBox>().Where(t => t.Classes.Contains("shortcut")).ToArray();
                Check(inputs.Length == 6 && inputs.Select(AutomationProperties.GetName).SequenceEqual(
                    ["截图", "自定义 / 延时截图", "截图并复制", "贴出剪贴板内容", "恢复上次贴图", "关闭全部贴图"]),
                    "F10-19 original six editable shortcut fields and order");
                int snapshots = 0;
                host.copyDialog = (_, _) => { snapshots++; return Task.FromResult(false); };
                inputs[0].Focus();
                inputs[0].RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F1 });
                host.CaptureDialog!.Invoke();
                Check(host.EditingShortcut && snapshots == 0, "F10-19 focused shortcut suppresses F1 local and capture callback");
                inputs[0].Text = "Ctrl+2";
                await Apply();
                Check(view.IsVisible && view.Feedback.Text?.Contains("同时用于") == true &&
                    !File.Exists(Path.Combine(Data, ShortcutProfile.FileName)), "F10-19 duplicate rejected with no persistence");
                inputs[0].Text = "Ctrl+";
                await Apply();
                Check(view.IsVisible && !string.IsNullOrEmpty(view.Feedback.Text) &&
                    !File.Exists(Path.Combine(Data, ShortcutProfile.FileName)), "F10-19 invalid chord rejected with no persistence");

                view.RequestedThemeVariant = ThemeVariant.Light;
                await ClassicDesktopCheck.Snap(view, "settings-keys-light");
                var card = view.Rows.Children.OfType<Border>().First();
                Check(card.CornerRadius.TopLeft == 13 && card.Bounds.Height >= 58 && view.Heading.Text == "快捷键与动作",
                    "F10-16 classic row height and rounded corners");
                view.RequestedThemeVariant = ThemeVariant.Dark;
                Display("系统");
                await ClassicDesktopCheck.Snap(view, "settings-system-dark");
                var toggles = view.Rows.GetVisualDescendants().OfType<ToggleButton>().Where(t => t.Classes.Contains("switch")).ToArray();
                Check(toggles.Any(t => !t.IsEnabled) && toggles.Any(t => t.IsEnabled) &&
                    toggles[0].GetVisualDescendants().OfType<Border>().Any(b => b.Name == "Rail" && b.Width == 54 && b.Height == 27),
                    "F10-16 enabled and disabled classic switch rails in dark variant");

                Display("内置快捷键");
                string Help() => string.Join("\n",view.Rows.Children.OfType<TextBlock>().Select(t => t.Text));
                Check(Help().Contains("Shift+Z") && Help().Contains("Shift+P"), "F10-19 built-in clear ink and preview documented");
                Display("鼠标");
                Check(Help().Contains("中键") && Help().Contains("Shift"), "F10-19 pin mouse instructions");
                Display("关于");
                string[] Links() => view.Rows.Children.OfType<Border>().Select(b => (Grid)b.Child!)
                    .Select(g => ((TextBlock)g.Children[0]).Text ?? "").ToArray();
                Check(Help().Contains("RoamerFly") && Help().Contains(typeof(SaveWindow).Assembly.GetName().Version!.ToString(3)) &&
                    Help().Contains(System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()) &&
                    ClassicHelp == ProjectHome + "#readme" && DeveloperHome == "https://github.com/RoamerFly",
                    "F10-24 version, architecture, developer and README route");
                Check(Links().Take(4).SequenceEqual(["版本更新", "开发者", "项目主页", "问题反馈"]) &&
                    Help().Contains("帮助与维护") && Links().Last() == "录屏、音频与文字识别组件",
                    "F10-25 original About rows precede added maintenance actions");

                async Task Answer(bool answer)
                {
                    Click(view.ResetButton);
                    await Task.Delay(70);
                    var prompt = view.OwnedWindows.Single(w => w.Title == "恢复默认");
                    prompt.Close(answer);
                    await Task.Delay(100);
                }
                await Answer(false);
                Check(draft.Login && draft.Pause && !draft.Tray, "F10-13 declining reset preserves draft");
                await Answer(true);
                Check(!draft.Login && draft.Tray && !draft.Pause && draft.Global && draft.ToolbarOnRelease &&
                    draft.Translation.YoudaoKey == "mock" && draft.Translation.Language == 0 &&
                    draft.Keys.SequenceEqual(ShortcutProfile.Defaults) && original.Login && !original.Tray,
                    "F10-13 reset replaces only draft defaults, preserving account and original");
                Click(view.DismissButton);
                Check(!await closed && !File.Exists(Path.Combine(Data, ShortcutProfile.FileName)) &&
                    !File.Exists(Path.Combine(Data, LanguageService.ChoicesFile)), "F10-13 cancel after reset leaves files unchanged");
            }
            if (!login) return;
            var changes = new List<bool>();
            original = new PreferenceDraft { Login = false };
            draft = original.Copy();
            draft.Login = true;
            Check(!original.Login && changes.Count == 0, "F10-20 startup draft is inert");
            await CommitPreferences(changes.Add);
            draft.Login = false;
            await CommitPreferences(changes.Add);
            Check(changes.SequenceEqual([true,false]) && !original.Login, "F10-20 simulated enable and disable only at commit");
            draft.Login = true;
            bool conflict = false;
            try { await CommitPreferences(_ => throw new IOException("mock conflict")); }
            catch (IOException) { conflict = true; }
            Check(conflict && !original.Login && draft.Login, "F10-20 simulated conflict leaves prior choice and retry draft");
            unavailable["login"] = "mock unavailable";
            await CommitPreferences(changes.Add);
            Check(changes.Count == 2, "F10-20 disabled integration never invokes registration");
        }
    }
}
#endif
