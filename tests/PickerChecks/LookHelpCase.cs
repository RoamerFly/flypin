#if CLASSIC_NATIVE
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.VisualTree;
using FlyPin.Core;
using Evidence = FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

// Forward native metrics unchanged. Only the isolated test application's
// read of the platform palette is substituted on light CI desktops.
internal class LookPlatformColors : DispatchProxy
{
    internal IPlatformSettings Source = null!;
    public LookPlatformColors() { }
    protected override object? Invoke(MethodInfo? method,object?[]? args) =>
        method!.Name == nameof(IPlatformSettings.GetColorValues)
            ? Source.GetColorValues() with { ThemeVariant = PlatformThemeVariant.Dark }
            : method.Invoke(Source,args);
}

public partial class SaveWindow
{
    internal static IDisposable? LookDesktopScope(Application app)
    {
        if (Environment.GetEnvironmentVariable("FLYPIN_REQUIRE_SYSTEM_PALETTE") == "1" ||
            Environment.GetEnvironmentVariable("FLYPIN_CHECK_INCREMENT") != "look-help" ||
            Environment.GetEnvironmentVariable("FLYPIN_LOOK_HELP")?.Split(',').Contains("look") == false ||
            app.ActualThemeVariant == ThemeVariant.Dark) return null;
        var platform = app.PlatformSettings ?? throw new IOException("Missing desktop settings");
        var dark = DispatchProxy.Create<IPlatformSettings,LookPlatformColors>();
        ((LookPlatformColors)dark).Source = platform;
        // Avalonia 12.2 exposes its scoped test locator only at runtime. Do
        // not set RequestedThemeVariant: FlyPin must still resolve System.
        var locator = typeof(ThemeVariant).Assembly.GetType("Avalonia.AvaloniaLocator",true)!;
        var scope = (IDisposable)locator.GetMethod("EnterScope")!.Invoke(null,null)!;
        try
        {
            var services = locator.GetProperty("CurrentMutable")!.GetValue(null);
            var binding = locator.GetMethod("Bind")!.MakeGenericMethod(typeof(IPlatformSettings)).Invoke(services,null)!;
            binding.GetType().GetMethod("ToConstant")!.MakeGenericMethod(dark.GetType()).Invoke(binding,[dark]);
            typeof(Application).GetMethod("OnColorValuesChanged",BindingFlags.Instance|BindingFlags.NonPublic)!
                .Invoke(app,[dark,dark.GetColorValues()]);
            return scope;
        }
        catch { scope.Dispose(); throw; }
    }

    internal async Task CheckLookHelp(IClassicDesktopStyleApplicationLifetime app)
    {
        if (app.MainWindow != this || !workbench || IsVisible || canReactivate || tray != null ||
            registered.Count != 0 || portalKeys != null || settingsCaptures.Count != 0 ||
            Portable.Data != Path.Combine(Path.GetFullPath(Evidence.Root),"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Requires an isolated workbench and fresh data");
        string[] all = ["look","help"];
        var parts = Environment.GetEnvironmentVariable("FLYPIN_LOOK_HELP")?.Split(',') ?? all;
        if (parts.Except([.. all,"refusal"]).Any() || parts.Distinct().Count() != parts.Length ||
            parts.Contains("help") && parts.Contains("refusal"))
            throw new ArgumentException("Unknown or repeated look/help case");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(23));
        foreach (string part in parts)
        {
            var editor = new PreferenceEditor(this,new ClassicPreferences());
            if (part == "look") await editor.ProbePalette(limit.Token);
            else await editor.ProbeHelpLinks(limit.Token,part == "refusal");
        }
    }

    private sealed partial class PreferenceEditor
    {
        private void PrepareLookPage(string section)
        {
            unavailable["privacy"]=unavailable["login"]=unavailable["menu"]=unavailable["documents"]=null;
            OpenDraft(new PreferenceDraft { Theme=DesktopTheme.Index, Look=DesktopTheme.Appearance,
                Quick=QuickOptions.Defaults with { Folder=Evidence.Root } },section);
        }

        internal async Task ProbePalette(CancellationToken token)
        {
            var app = Application.Current!;
            string source = app.PlatformSettings is LookPlatformColors ? "injected-dark" : "native-dark";
            if (Environment.GetEnvironmentVariable("FLYPIN_REQUIRE_SYSTEM_PALETTE") == "1")
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var initial = app.PlatformSettings?.GetColorValues().ThemeVariant;
                // XDG settings are delivered asynchronously. Use the platform
                // value as published, leaving the application theme untouched.
                while ((app.PlatformSettings?.GetColorValues().ThemeVariant != PlatformThemeVariant.Dark ||
                        app.ActualThemeVariant != ThemeVariant.Dark) && clock.ElapsedMilliseconds < 4000)
                    await Task.Delay(20,token);
                Evidence.Check(app.PlatformSettings is not LookPlatformColors && app.PlatformSettings is not null,
                    $"F10-15 source={app.PlatformSettings?.GetType().Name}, initial={initial}, platform={app.PlatformSettings?.GetColorValues().ThemeVariant}, actual={app.ActualThemeVariant}, elapsed={clock.ElapsedMilliseconds}ms");
            }
            Evidence.Check(DesktopTheme.Index == ThemePreference.SystemIndex &&
                app.RequestedThemeVariant == ThemeVariant.Default && app.ActualThemeVariant == ThemeVariant.Dark &&
                app.PlatformSettings?.GetColorValues().ThemeVariant == PlatformThemeVariant.Dark &&
                !Directory.EnumerateFileSystemEntries(Data).Any(),
                "F10-15 empty first start follows System, platform=" + source);
            PrepareLookPage("外观");
            host.Show();
            view.Show();
            ContextMenu? menu = null;
            try
            {
                await InkUndoCase.Until(() => view.Rows.GetVisualDescendants().OfType<ComboBox>().Any() &&
                    host.Bounds.Width > 0,"theme page",token);
                var picker = view.Rows.GetVisualDescendants().OfType<ComboBox>().Single();
                var target = host.GetVisualDescendants().OfType<Button>().Single(b =>
                    b.Content as string == "打开图片为贴图…" && b.ContextMenu != null);
                menu = target.ContextMenu!;
                menu.Open(target);
                var item = menu.Items.OfType<MenuItem>().First();
                await InkUndoCase.Until(() => menu.IsOpen && item.Bounds.Width > 0,"live workbench menu",token);
                static string? Hex(IBrush? brush) => (brush as ISolidColorBrush)?.Color.ToString();
                void Palette(bool dark)
                {
                    var theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
                    bool Match(IBrush? brush,string day,string night) =>
                        brush is ISolidColorBrush b && b.Color == Color.Parse(dark ? night : day);
                    Evidence.Check(host.IsVisible && view.IsVisible && menu.IsOpen && item.IsEffectivelyVisible &&
                        host.ActualThemeVariant == theme && view.ActualThemeVariant == theme &&
                        menu.ActualThemeVariant == theme && item.ActualThemeVariant == theme &&
                        Match(host.Background,"#F3F8F6","#071D20") && Match(view.Background,"#F3F8F6","#071D20") &&
                        Match(host.Message.Foreground,"#152F2A","#EFFAF2") && Match(menu.Background,"#EAF4EF","#102E30") &&
                        Match(menu.BorderBrush,"#9AB9AE","#39635F") && Match(item.Foreground,"#152F2A","#EFFAF2"),
                        $"F10-15 {theme} live workbench={Hex(host.Background)}/{Hex(host.Message.Foreground)} " +
                        $"preferences={Hex(view.Background)} menu={Hex(menu.Background)}/{Hex(menu.BorderBrush)}/{Hex(item.Foreground)}");
                }
                Palette(true);
                Evidence.Check(picker.SelectedIndex == 0 &&
                    picker.Items.Cast<string>().SequenceEqual(["跟随系统","浅色","深色"]),
                    "F10-15 appearance starts with the original three theme choices in order");
                picker.SelectedIndex = 1;
                if (draft.Theme != ThemePreference.LightIndex || DesktopTheme.Index != ThemePreference.SystemIndex)
                    throw new IOException("Theme switch did not stay in draft");
                // Keep both the preferences window and the same popup alive across
                // the production commit. The Apply/Close route is covered by F10-12.
                await CommitPreferences(_ => throw new IOException("Unexpected startup change"));
                await InkUndoCase.Until(() => menu.ActualThemeVariant == ThemeVariant.Light &&
                    view.ActualThemeVariant == ThemeVariant.Light,"existing windows and menu become light",token);
                Palette(false);
                Evidence.Check(ThemePreference.Read(Data) == ThemePreference.LightIndex &&
                    app.RequestedThemeVariant == ThemeVariant.Light &&
                    app.PlatformSettings?.GetColorValues().ThemeVariant == PlatformThemeVariant.Dark,
                    "F10-15 explicit light persists while platform remains dark");
            }
            finally { menu?.Close(); view.Close(); host.Hide(); }
        }

        internal async Task ProbeHelpLinks(CancellationToken token,bool refusalOnly)
        {
            const string project = "https://github.com/RoamerFly/flypin";
            var attempts = new List<(Window,string)>();
            bool fail = false;
            host.helpLinkFixture = (owner,uri) =>
            {
                attempts.Add((owner,uri.AbsoluteUri));
                return Task.FromResult(!fail);
            };
            Task Wait(Func<bool> ready,string step) => InkUndoCase.Until(ready,step,token);
            Button Find(Control parent,string text) => parent.GetVisualDescendants().OfType<Button>().Single(
                b => b.Content as string == text && b.IsEffectivelyVisible && b.IsEffectivelyEnabled);
            void Press(Control parent,string text) => Find(parent,text).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            try
            {
                if (!refusalOnly)
                {
                    var command = host.BuildClassicTrayMenu().Items.OfType<NativeMenuItem>()
                        .Single(i => i.Header == "使用说明" && i.IsVisible && i.IsEnabled);
                    var invoke = typeof(NativeMenuItem).GetMethods(BindingFlags.Instance|BindingFlags.NonPublic)
                        .Single(m => m.Name.EndsWith(".RaiseClicked",StringComparison.Ordinal));
                    invoke.Invoke(command,null);
                    await Wait(() => attempts.Count == 1,"tray README dispatch");
                    fail = true;
                    invoke.Invoke(command,null);
                    await Wait(() => attempts.Count == 2 && host.Message.Text == "无法打开使用说明。","tray unavailable");
                    Evidence.Check(attempts.All(t => t == (host,project+"#readme")) && !host.closed && !host.IsVisible,
                        "F10-24 tray help hands off the 1.0.1 README URL and retains the hidden workbench on refusal");
                }
                PrepareLookPage("关于");
                var modal = host.ShowSettingsDialog(view,host);
                try
                {
                    await Wait(() => view.IsVisible && view.Rows.Bounds.Width > 0,"About links");
                    if (!refusalOnly)
                    {
                        fail = false;
                        foreach (var (button,url) in new[] { ("RoamerFly","https://github.com/RoamerFly"),
                            ("在 GitHub 打开",project), ("查看与提交问题",project+"/issues"),
                            ("查看操作说明",project+"/blob/main/manual/usage.md") })
                        {
                            int before = attempts.Count;
                            Press(view.Rows,button);
                            Evidence.Check(attempts.Count == before+1 && attempts[^1] == (view,url) && !busy &&
                                view.IsVisible && page == "关于", "F10-24 About dispatch " + url);
                        }
                    }
                    fail = true;
                    int expected = refusalOnly ? 1 : 7;
                    Press(view.Rows,"在 GitHub 打开");
                    await Wait(() => view.OwnedWindows.Any(w => w.IsVisible),"About browser unavailable");
                    var notice = view.OwnedWindows.Single(w => w.IsVisible);
                    // The owner sees a mapped modal before the ScrollViewer has
                    // attached its content presenter. Wait for its first layout.
                    await Wait(() => notice.GetVisualDescendants().OfType<TextBlock>().Any(t =>
                        t.Text == "无法打开浏览器。" && t.IsEffectivelyVisible && t.Bounds.Width > 0),
                        "About error body not visible");
                    Evidence.Check(busy && attempts.Count == expected && attempts[^1] == (view,project) &&
                        notice.IsDialog && notice.Title == "FlyPin 设置" && Math.Abs(notice.Width - 410)*notice.RenderScaling <= .501 &&
                        notice.Owner == view,
                        $"F10-24 rejected launch shows a single 1.0.1 Settings notice owned by About, width={notice.Width}, busy={busy}");
                    await Evidence.Snap(notice,"help-unavailable");
                    Press(notice,"确定");
                    await Wait(() => !busy && !notice.IsVisible,"dismiss notice");
                    Evidence.Check(!modal.IsCompleted && page == "关于" && view.IsVisible &&
                        Find(view.Rows,"在 GitHub 打开").IsEnabled && attempts.Count == expected,
                        "F10-24 ACK restores About without navigation, retry or real browser");
                }
                finally
                {
                    // Closing Settings while the nested notice owns it is vetoed.
                    // Release the notice first so cleanup cannot mask an assertion.
                    foreach (var child in view.OwnedWindows.Where(w => w.IsVisible).ToArray()) child.Close(false);
                    if (busy) await Task.Yield();
                    if (!busy && view.IsVisible) view.Close(false);
                    if (!view.IsVisible && !token.IsCancellationRequested) await modal.WaitAsync(token);
                }
            }
            finally { host.helpLinkFixture = null; }
        }
    }
}
#endif
