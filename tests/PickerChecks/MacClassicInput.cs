using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

// Routed keyboard and pointer events on the real picker, synthetic source
// pixels, system pasteboard. The other endpoint is a separate AppKit process.
internal sealed class MacClassicInput : Application
{
    private static string scenario = "", peer = "";

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length != 3 || !OperatingSystem.IsMacOS() ||
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted") return 2;
        scenario = args[0];
        Root = Path.GetFullPath(args[1]);
        peer = Path.GetFullPath(args[2]);
        if (Directory.Exists(Root) || !File.Exists(peer)) return 2;
        Portable.Data = Directory.CreateDirectory(Path.Combine(Root, "env", "data")).FullName;
        return AppBuilder.Configure<MacClassicInput>().UsePlatformDetect().StartWithClassicDesktopLifetime([]);
    }

    public override void Initialize() => Styles.Add(new FluentTheme());

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime app) throw new InvalidOperationException();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                DesktopTheme.Initialize(this);
                var host = new SaveWindow();
                app.MainWindow = host;
                host.ConfigureWorkbench();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(28));
                await host.MacInteraction(app, scenario, timeout.Token).WaitAsync(timeout.Token);
                Check(!app.Windows.Any(w => w.IsVisible), "All test windows closed");
                File.AppendAllText(Path.Combine(Root, "checks.txt"), "PASS\n");
                app.Shutdown(0);
            }
            catch (Exception error)
            {
                File.WriteAllText(Path.Combine(Root, "error.txt"), error.ToString());
                Console.Error.WriteLine(error);
                app.Shutdown(1);
            }
        });
        base.OnFrameworkInitializationCompleted();
    }

    internal static async Task<int> AppKit(string operation, string value, CancellationToken stop,
        Func<Task>? observe = null)
    {
        var directory = operation == "focus" ? Directory.CreateDirectory(Path.Combine(Root, value)).FullName : Root;
        using var proc = Process.Start(new ProcessStartInfo(peer) {
            WorkingDirectory = directory, UseShellExecute = false, ArgumentList = { operation, value }
        }) ?? throw new IOException("Missing AppKit peer");
        if (observe != null)
        {
            try
            {
                await InkUndoCase.Until(() => File.Exists(Path.Combine(directory, "active")) || proc.HasExited,
                    $"Independent AppKit {operation} not ready", stop);
                if (proc.HasExited) throw new IOException($"AppKit {operation} exited early with {proc.ExitCode}");
                await observe();
            }
            finally { File.WriteAllText(Path.Combine(directory, "return"), "return"); }
        }
        await proc.WaitForExitAsync(stop);
        if (operation == "check-files" && proc.ExitCode is >= 10 and <= 14) return proc.ExitCode;
        if (proc.ExitCode != 0) throw new IOException($"AppKit {operation} failed with {proc.ExitCode}");
        return 0;
    }
}

public partial class SaveWindow
{
    internal async Task MacInteraction(IClassicDesktopStyleApplicationLifetime app, string name, CancellationToken stop)
    {
        if (app.MainWindow != this || !workbench || tray != null || IsVisible || pins.Count != 0 ||
            registered.Count != 0 || testCaptureOutput != null || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Detached workbench and fresh profile required");
        pinSession = new PinSessionSettings(false, false);
        try
        {
            if (name is "hex" or "rgb" or "alt")
                await RegionPicker.MacSample(app, this, name, stop);
            else if (name is "tray-sync" or "tray-pause") await MacTraySwitches(name, stop);
            else if (name is "native-copy" or "native-enter") await MacSelectionInput(app, name, stop);
            else if (name == "translation") await MacTranslationCopy(stop);
            else await MacPaste(name, stop);
        }
        finally { foreach (var pin in pins.ToArray()) pin.ExitSession(false); }
    }

    // No event injection. Only hold private test chords in this hosted VM.
    // Refuse to run against an existing profile or an installed application.
    private async Task MacTraySwitches(string name, CancellationToken stop)
    {
        string workspace = Environment.GetEnvironmentVariable("GITHUB_WORKSPACE") ?? "";
        if (!Path.IsPathFullyQualified(workspace) ||
            Root != Path.Combine(workspace, "artifacts", "parity", System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier, "mac-" + name) ||
            Portable.Data != Path.Combine(Root, "env", "data") || bindings.Count != 0 || canReactivate ||
            capturing || portalKeys != null || shortcutProfileRead)
            throw new IOException("Fresh hosted Mac workbench required");
        string[] profile = ["Ctrl+Shift+Alt+F17", "", "Ctrl+Shift+Alt+F18", "", "", ""];
        var expected = ShortcutProfile.Parse(profile);
        string Data(string file) => Path.Combine(Portable.Data, file);
        ShortcutProfile.Write(Portable.Data, profile);
        File.WriteAllText(Data("global-f1"), "1");
        File.WriteAllText(Data("pause-fullscreen"), "0");
        bool Bound() => registered.Count == 2 && expected.All(pair =>
            registered.ContainsKey(pair.Key) && bindings[pair.Key] == pair.Value);
        int presses = 0;
        interceptShortcut = _ => { presses++; return true; };
        bindShortcut = (owner, key, callback) =>
        {
            if (!expected.ContainsKey(key) || key.Mods != 7 || key.Key is not ("F17" or "F18"))
                throw new IOException("Unexpected test chord");
            return GlobalShortcut.Bind(owner, key, callback);
        };
        try
        {
            SetupShortcut(true, false);
            var menu = BuildClassicTrayMenu();
            NativeMenuItem Item(string label) => menu.Items.OfType<NativeMenuItem>().Single(i => i.Header == label);
            var off = Item("禁用全局快捷键");
            var pause = Item("全屏时暂停快捷键");
            RefreshTrayShortcuts();
            Check(Bound() && !off.IsChecked && !pause.IsChecked && !IsVisible,
                "F10-08 Carbon registered both private chords on hidden workbench " + (shortcutError ?? ""));
            if (name == "tray-sync")
            {
                ClickMacTray(off);
                await InkUndoCase.Until(() => off.IsChecked && registered.Count == 0, "Disable via tray", stop);
                ClickMacTray(pause);
                await InkUndoCase.Until(() => pause.IsChecked, "Pause via tray", stop);
                Check(!IsVisible && File.ReadAllText(Data("global-f1")) == "0" &&
                    File.ReadAllText(Data("pause-fullscreen")) == "1", "F10-08 tray saved both switches while hidden");
                await MacTraySettings(off, pause, Bound, stop);
                Check(Bound() && File.ReadAllText(Data("global-f1")) == "1" &&
                    File.ReadAllText(Data("pause-fullscreen")) == "0", "F10-08 both settings survived Cancel and reopen");
            }
            else
            {
                string access = MacPointer.TrayTestAccess();
                Console.WriteLine($"::notice title=Mac test process preflight::{access}");
                await MacClassicInput.AppKit("tray-window", "fixture", stop, async () =>
                {
                    int pid = int.Parse(File.ReadAllText(Path.Combine(Root, "active")));
                    ClickMacTray(pause);
                    await InkUndoCase.Until(() => pause.IsChecked && fullscreenTimer.IsEnabled, "Pause timer", stop);
                    Check(Bound() && !ShouldPause, "F10-08 ordinary foreground AppKit window keeps registrations");
                    var saved = registered.Values.ToArray();
                    File.WriteAllText(Path.Combine(Root, "cover"), "cover");
                    await InkUndoCase.Until(() => MacPointer.FullscreenTarget()?.Process == pid && registered.Count == 0,
                        "External AppKit fullscreen did not release both Carbon registrations", stop);
                    using (var first = GlobalShortcut.Bind(this, expected.Keys.First(), () => { }))
                    using (var second = GlobalShortcut.Bind(this, expected.Keys.Last(), () => { }))
                        Check(ShouldPause && !off.IsChecked && GlobalF1.IsChecked == true && !IsVisible &&
                            File.ReadAllText(Data("global-f1")) == "1",
                            "F10-08 both chords can be reclaimed while only the external window covers the display");
                    File.WriteAllText(Path.Combine(Root, "restore"), "restore");
                    await InkUndoCase.Until(() => File.Exists(Path.Combine(Root, "restored")) && Bound(),
                        "Carbon registration did not resume after leaving fullscreen", stop);
                    Check(!registered.Values.Intersect(saved).Any() && !ShouldPause && pause.IsChecked && !IsVisible &&
                        File.ReadAllText(Data("pause-fullscreen")) == "1",
                        "F10-08 same frontmost client restored to ordinary size, both chords re-registered automatically");
                });
            }
            Check(!IsVisible && !capturing && presses == 0 && ShortcutProfile.Read(Portable.Data).SequenceEqual(profile),
                "F10-08 no input dispatched, workbench hidden and private profile unchanged");
            Console.WriteLine($"::notice title=Mac F10-08 {name}::Carbon={registered.Count} hidden={!IsVisible} dispatches={presses}");
        }
        finally
        {
            fullscreenTimer.Stop();
            ReleaseBindings();
            interceptShortcut = null;
            bindShortcut = GlobalShortcut.Bind;
        }
    }

    private static void ClickMacTray(NativeMenuItem item)
    {
        if (!item.IsEnabled || !item.IsVisible) throw new IOException("Unavailable tray command " + item.Header);
        typeof(NativeMenuItem).GetMethods(BindingFlags.NonPublic | BindingFlags.Instance)
            .Single(m => m.Name.EndsWith(".RaiseClicked", StringComparison.Ordinal)).Invoke(item, null);
    }

    private async Task MacTraySettings(NativeMenuItem off, NativeMenuItem pause, Func<bool> bound, CancellationToken stop)
    {
        const string global = "启用全局快捷键", full = "全屏应用前台时暂停", other = "用普通打开方式打开图片时也直接贴图";
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        foreach (bool reopen in new[] { false, true })
        {
            var view = new ClassicPreferences();
            new PreferenceEditor(this, view).OpenMacTrayDraft();
            var dialog = ShowSettingsDialog(view, this);
            try
            {
                await InkUndoCase.Until(() => editTrayShortcut != null && view.IsVisible, "System settings", stop);
                ToggleButton Read(string label) => view.Rows.GetVisualDescendants().OfType<ToggleButton>()
                    .Single(t => AutomationProperties.GetName(t) == label);
                void Page(string label) => Click(view.Navigation.Children.OfType<Button>().Single(b => Equals(b.Content, label)));
                Check(Read(global).IsChecked == reopen && Read(full).IsChecked == !reopen && Read(other).IsChecked == false,
                    "F10-08 system settings match tray without an unrelated draft, reopen=" + reopen);
                if (!reopen)
                {
                    Read(other).IsChecked = true;
                    Click(Read(other));
                    ClickMacTray(off);
                    await InkUndoCase.Until(() => bound() && !off.IsChecked && Read(global).IsChecked == true,
                        "Tray changes while on System page", stop);
                    Page("快捷键与动作");
                    ClickMacTray(pause);
                    await InkUndoCase.Until(() => !pause.IsChecked && Read(full + "快捷键").IsChecked == false,
                        "Tray changes while on Shortcuts page", stop);
                    await Snap(view, "shortcut-switch");
                    Page("系统");
                    Check(Read(global).IsChecked == true && Read(full).IsChecked == false && Read(other).IsChecked == true,
                        "F10-08 both pages reflect the tray without losing unrelated draft edits");
                }
                Click(view.DismissButton);
                Check(!await dialog.WaitAsync(stop) && editTrayShortcut == null && CaptureDialog == null,
                    "F10-08 settings dismissed without applying changes");
            }
            finally { if (view.IsVisible) view.Close(false); }
        }
    }

    private sealed partial class PreferenceEditor
    {
        internal void OpenMacTrayDraft()
        {
            // Do not inspect login items, file associations or unrelated settings.
            unavailable["privacy"] = unavailable["menu"] = unavailable["documents"] = unavailable["login"] = "isolated";
            OpenDraft(new PreferenceDraft { Global = host.GlobalF1.IsChecked == true,
                Pause = host.PauseFullscreen.IsChecked == true, Keys = ShortcutProfile.Read(Portable.Data),
                OpenPins = OpenAsPins.Read(Portable.Data), Quick = QuickOptions.Defaults with { Folder = Root } }, "系统");
        }
    }

    internal async Task MacGuideCopy(SKBitmap frame, PixelRect area, PixelRect crop, CancellationToken stop)
    {
        await UseSelection(frame, area, crop, null, false, null, copyOnly: true).WaitAsync(stop);
        string output = Path.Combine(Root, "guide-copy.png");
        await MacClassicInput.AppKit("read-image", output, stop);
        using var pixels = SKBitmap.Decode(output);
        Check(pixels != null && pixels.Width == crop.Width && pixels.Height == crop.Height &&
            pixels.Pixels.All(p => p == frame.GetPixel(0, 0)),
            $"F01-15 AppKit read {crop.Width}x{crop.Height}, every pixel free of guides");
    }

    private async Task MacPaste(string name, CancellationToken stop)
    {
        string png = Path.Combine(Root, "半透明 图片.png"), text = Path.Combine(Root, "条目.txt");
        string[]? files = name switch
        {
            "file" => [png], "multi" => [png, text],
            "folder" => [Directory.CreateDirectory(Path.Combine(Root, "多字节 目录")).FullName],
            _ => null
        };
        string kind = name switch
        {
            "alpha" or "file" => "image", "multi" or "folder" => "files",
            "text" or "color" => name, _ => throw new ArgumentException("Unknown Mac paste scenario")
        };
        string words = name == "color" ? "#147FC2" : "FlyPin 清单\n第二行";
        if (name is "alpha" or "file" or "multi")
        {
            using var image = new SKBitmap(130, 90, SKColorType.Bgra8888, SKAlphaType.Premul);
            image.Erase(SKColors.Teal);
            image.SetPixel(0, 0, SKColors.Transparent);
            image.SetPixel(70, 55, new SKColor(128, 64, 32, 128));
            File.WriteAllBytes(png, EditorInkRenderer.Png(image));
        }
        if (name == "multi") File.WriteAllText(text, "FlyPin");
        // First try the sender-exited case. If the OS no longer exposes all
        // URLs to another native reader, test them with a live sender.
        await MacClassicInput.AppKit(name is "text" or "color" ? "write-text" : name,
            files != null ? string.Join("\n", files) : name == "alpha" ? png : words, stop);
        if (files == null) await PasteFromClipboard().WaitAsync(stop);
        else await MacPasteFiles(name, files, stop);
        await InkUndoCase.Until(() => pins.Count == 1 && pins[0].IsVisible && pins[0].Bounds.Width > 0,
            "Expected one visible pin, " + Message.Text, stop);
        Check(pins[0].MatchesPinContent(kind, files, words) && !IsVisible,
            $"F04-29 native NSPasteboard {name} -> {kind}, checked content after sender exit");
        await Snap(pins[0], "pin");
    }

    private async Task MacPasteFiles(string name, string[] files, CancellationToken stop)
    {
        string payload = string.Join("\n", files);
        string Explain(int code) => code switch { 0 => "exact", 14 => "order-or-path", _ => $"count-{code - 10}" };
        int native = await MacClassicInput.AppKit("check-files", payload, stop);
        string note = $"NSURL={Explain(native)}";
        if (native != 0)
        {
            await MacClassicInput.AppKit("live-files", payload, stop, async () =>
            {
                int live = await MacClassicInput.AppKit("check-files", payload, stop);
                note += $" live={Explain(live)}";
                if (live != 0) throw new IOException("No usable native fixture: " + note);
                await VerifyFileTransfer(name, files, note, stop);
            });
            return;
        }
        await VerifyFileTransfer(name, files, note, stop);
    }

    private async Task VerifyFileTransfer(string name, string[] files, string note, CancellationToken stop)
    {
        Check(true, $"F04-29 {name} AppKit observer {note}, {files.Length} files in order");
        try
        {
            await PasteFromClipboard(Root).WaitAsync(stop);
        }
        finally
        {
            // Read again *after* the real handler, so this diagnostic cannot
            // populate any clipboard cache before the production first read.
            string observed;
            using var transfer = await Clipboard!.TryGetDataAsync();
            if (transfer == null) observed = "null-transfer";
            else
            {
                var items = (await transfer.TryGetFilesAsync())?.ToArray();
                if (items == null) observed = "null-files";
                else
                {
                    try
                    {
                        var paths = items.Select(i => i.TryGetLocalPath()).OfType<string>().ToArray();
                        bool normalized = paths.Select(Path.TrimEndingDirectorySeparator).SequenceEqual(files);
                        observed = $"items={items.Length} paths={paths.Length} exact={paths.SequenceEqual(files)} trim={normalized}";
                    }
                    finally { foreach (var item in items) item.Dispose(); }
                }
            }
            string pin = pins.Count == 0 ? "none" : pins[0].FilePaths is { } card
                ? $"card-{card.Count}" : "non-file";
            bool noTransfer = Message.Text == "请先复制图片、文字或文件。";
            string detail = $"{note} expected={files.Length} first-empty={noTransfer} pin={pin} reread={observed}";
            Check(true, detail);
            Console.WriteLine($"::notice title=Mac clipboard {name}::{detail}");
        }
    }

    private async Task MacTranslationCopy(CancellationToken stop)
    {
        var provider = new TextFixtures.Provider();
        using var offline = new HttpClient(provider);
        LanguageService.Current = new LanguageService(false, 3, "offline", "mock") { Transport = offline };
        translationFullscreen = () => false;
        using var frame = new SKBitmap(320, 120, SKColorType.Bgra8888, SKAlphaType.Premul);
        frame.Erase(SKColors.Orange);
        await TranslateSelection(frame, null, new PixelRect(80, 100, 320, 120)).WaitAsync(stop);
        await InkUndoCase.Until(() => pins.Count == 1 && pins[0].IsVisible && pins[0].Bounds.Width > 0,
            "Expected a visible translation pin", stop);
        var pin = pins.Single();
        const string expected = "Alpha ja\nBeta";
        Check(provider.Targets.SequenceEqual(["ja"]) && pin.Translation == expected, "F08-02 two-line offline translation");
        var shell = (Border)pin.Content!;
        var body = shell.Child!;
        using var input = new InkEditInput(body, p => new Point(p.X, p.Y));
        int x = (int)(body.Bounds.Width / 2), y = (int)(body.Bounds.Height / 2);
        pin.MacTranslationClick(input, x, y);
        input.Keypress(Key.C, KeyModifiers.Meta);
        await InkUndoCase.Until(() => Message.Text == "已复制文字。", "Cmd+C did not copy translation", stop);
        await MacClassicInput.AppKit("read-text", expected, stop);
        Check(true, "F08-02 Cmd+C produced exact translated text without image");
        input.Click(x, y, right: true);
        var menu = shell.ContextMenu!;
        await InkUndoCase.Until(() => menu.IsOpen, "Translation context menu", stop);
        var command = menu.Items.OfType<MenuItem>().Single(i => i.Header as string == "复制当前图像");
        await InkUndoCase.Until(() => command.IsEffectivelyVisible && command.IsEnabled, "Copy picture command", stop);
        command.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        if (menu.IsOpen) menu.Close();
        await InkUndoCase.Until(() => Message.Text == "已复制贴图。", "Translation image copy", stop);
        string output = Path.Combine(Root, "pasteboard.png");
        await MacClassicInput.AppKit("read-image", output, stop);
        using var pasted = SKBitmap.Decode(output);
        using var view = SKBitmap.Decode(pin.ExportSnapshot(PinOutput.View).Png);
        Check(pasted != null && pasted.Width == view.Width && pasted.Height == view.Height &&
            pasted.Pixels.SequenceEqual(view.Pixels) && pasted.Pixels.Distinct().Take(2).Count() == 2,
            "F08-02 right-click produced image only, identical to visible translation pixels");
    }
}

internal static partial class MacPointer
{
    internal static string TrayTestAccess() =>
        $"screen={CGPreflightScreenCaptureAccess()} post={CGPreflightPostEventAccess()} accessibility={CanReadControls()}";
}

internal sealed partial class PinWindow
{
    internal void MacTranslationClick(InkEditInput input, int x, int y)
    {
        bool clicked = false;
        TestMoveRequest = e => { clicked = e.ClickCount == 1; e.Handled = true; };
        try { input.Click(x, y); }
        finally { TestMoveRequest = null; }
        Check(clicked && IsVisible, "F08-02 single click on translation card");
    }
}

internal sealed partial class RegionPicker
{
    internal static async Task MacSample(IClassicDesktopStyleApplicationLifetime app, SaveWindow host,
        string name, CancellationToken stop)
    {
        var area = new PixelRect(0, 0, 960, 540);
        using var frame = new SKBitmap(area.Width, area.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        frame.Erase(new SKColor(15, 181, 227));
        await MacClassicInput.AppKit("write-text", "before-" + name, stop);
        RegionAction? action = null;
        var result = Select(frame, area, picked: _ => {}, action: a => action = a, revoked: stop);
        Window? Picker() => app.Windows.SingleOrDefault(w => w.IsVisible && w.Title == "选择截图区域");
        await InkUndoCase.Until(() => Picker()?.GetVisualDescendants().OfType<RegionPicker>()
            .Any(p => p.Bounds.Width > 300) == true, "Missing picker", stop);
        var selector = Picker()!;
        try
        {
            selector.UpdateLayout();
            var p = selector.GetVisualDescendants().OfType<RegionPicker>().Single();
            p.hasPointer = true;
            p.cursor = p.ContentRect().Center;
            void Press(Key key, KeyModifiers mods) => InkUndoCase.KeyPress(p, key, mods);
            if (name != "alt")
            {
                string expected = name == "hex" ? "#0FB5E3" : "rgb(15, 181, 227)";
                Press(Key.C, name == "hex" ? KeyModifiers.None : KeyModifiers.Shift);
                Check(await result.WaitAsync(stop) == null && action == null && !selector.IsVisible,
                    $"F01-13 {name} closed without an image or save");
                await MacClassicInput.AppKit("read-text", expected, stop);
                Check(true, $"F01-13 independent NSPasteboard reader confirmed {expected}");
                return;
            }

            int lost = 0;
            selector.Deactivated += (_, _) => lost++;
            var crop = new PixelRect(90, 70, 402, 201);
            foreach (bool staged in new[] { false, true })
            {
                selector.Activate();
                await InkUndoCase.Until(() => selector.IsActive, "No active picker", stop);
                if (staged) p.DragRetake(crop);
                string stage = staged ? "after" : "before";
                Key key = staged ? Key.RightAlt : Key.LeftAlt;
                Press(key, KeyModifiers.Alt);
                Check(p.GuideInSwitch(staged), $"F01-15 {stage} drag, held Alt shows guide pixels");
                p.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyUpEvent, Key = key });
                Check(!p.GuideInSwitch(staged), $"F01-15 {stage} drag, releasing Alt clears guide pixels");
                Press(key, KeyModifiers.Alt);
                Check(p.GuideInSwitch(staged), $"F01-15 {stage} drag, guides active before focus switch");
                int previous = lost;
                await MacClassicInput.AppKit("focus", stage, stop, async () =>
                {
                    await InkUndoCase.Until(() => !selector.IsActive && lost > previous, "Missing picker deactivation", stop);
                    Check(selector.IsVisible && !result.IsCompleted && !p.GuideInSwitch(staged),
                        $"F01-15 {stage} drag, separate AppKit application clears guides without key-up");
                });
                selector.Activate();
                await InkUndoCase.Until(() => selector.IsActive, "Picker not reactivated", stop);
                Check(!p.GuideInSwitch(staged), $"F01-15 {stage} drag, guides stayed clear after reactivation");
            }
            Press(Key.LeftAlt, KeyModifiers.Alt);
            Check(p.GuideInSwitch(true), "F01-15 export begins with visible guides");
            Press(Key.C, KeyModifiers.Meta);
            Check(await result.WaitAsync(stop) == crop && action == RegionAction.Copy, "F01-15 normal Cmd+C output");
            await host.MacGuideCopy(frame, area, crop, stop);
        }
        finally { if (selector.IsVisible) selector.Close(); }
    }
}
