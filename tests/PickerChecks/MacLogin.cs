using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace FlyPin.Desktop;

// Test-only startup object. /usr/bin/open supplies no command-line arguments.
internal sealed class MacLogin : Application
{
    internal static string Home => Environment.GetEnvironmentVariable("HOME")!;
    internal static string Phase => Environment.GetEnvironmentVariable("FLYPIN_LOGIN_PHASE")!;

    [STAThread]
    public static int Main(string[] args)
    {
        static string? Env(string key) => Environment.GetEnvironmentVariable(key);
        if (!OperatingSystem.IsMacOS() || args.Length != 0 || Env("GITHUB_ACTIONS") != "true" ||
            Env("RUNNER_ENVIRONMENT") != "github-hosted" || Env("RUNNER_TEMP") is not { } temp ||
            Home == null || !Path.IsPathFullyQualified(Home) || Path.GetDirectoryName(Home) != temp ||
            !Path.GetFileName(Home).StartsWith("flypin-login-", StringComparison.Ordinal) ||
            Env("CFFIXED_USER_HOME") != Home || Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) != Home ||
            FlyPin.Updates.BundleProfile.Root != Path.Combine(Home, "Library/Application Support/FlyPin") ||
            PortableLaunch.Managed || Phase is not ("enable" or "open" or "move" or "withdraw")) return 2;
        var expected = Path.Combine(Home, Phase is "enable" or "open" ? "原 目录 & A" : "新 目录 & B",
            "FlyPin.app/Contents/MacOS");
        if (Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory) != expected ||
            Environment.ProcessPath != Path.Combine(expected, "FlyPin.Save")) return 3;
        foreach (string directory in new[] { Home, Path.Combine(Home,"Library"), Path.Combine(Home,"Library/LaunchAgents") })
            if (new DirectoryInfo(directory).LinkTarget != null) return 4;
        if (Phase == "open") return global::Program.Main(args);
        return AppBuilder.Configure<MacLogin>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
    }

    public override void Initialize() => Styles.Add(new FluentTheme());
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime app) throw new IOException();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                DesktopTheme.Initialize(this);
                var host = new SaveWindow();
                app.MainWindow = host;
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(25));
                await host.CheckMacLogin(limit.Token);
                Console.WriteLine("MAC_LOGIN_OK " + Phase);
                app.Shutdown(0);
            }
            catch (Exception e) { Console.Error.WriteLine(e); app.Shutdown(1); }
        });
        base.OnFrameworkInitializationCompleted();
    }
}

public partial class SaveWindow
{
    static SaveWindow()
    {
        if (MacLogin.Phase != "open") return;
        DispatcherTimer.Run(() =>
        {
            if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime app ||
                app.MainWindow is not SaveWindow window || !window.workbench) return true;
            if (window.tray == null || window.IsVisible || window.source != null || window.pins.Count != 0 ||
                window.documentWindows.Count != 0 || LoginStartup.Read() != (true,null))
            {
                app.Shutdown(5);
                return false;
            }
            File.WriteAllText(Path.Combine(MacLogin.Home, "login-ready"), Environment.ProcessId.ToString());
            app.Shutdown();
            return false;
        }, TimeSpan.FromMilliseconds(750));
    }

    internal async Task CheckMacLogin(CancellationToken token)
    {
        var entry = Path.Combine(MacLogin.Home,"Library/LaunchAgents/app.flypin.desktop.login.plist");
        static void Check(bool ok, string context)
        {
            if (!ok) throw new IOException(MacLogin.Phase + " " + context + " " + LoginStartup.Read());
        }
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Show();
        while (!IsVisible || ClientSize.Width <= 0) await Task.Delay(50, token);
        foreach (bool apply in MacLogin.Phase == "enable" ? new[] { false, true } : new[] { true })
        {
            var view = new ClassicPreferences();
            new PreferenceEditor(this,view).Open("系统");
            var accepted = ShowSettingsDialog(view,this);
            while (!view.IsVisible || view.Body.Viewport.Height <= 100 || view.ApplyButton.Bounds.Width <= 0 ||
                !view.ApplyButton.IsEffectivelyEnabled || !view.DismissButton.IsEffectivelyEnabled)
                await Task.Delay(50, token);
            ToggleButton Field() => view.Rows.GetVisualDescendants().OfType<ToggleButton>()
                .Single(t => AutomationProperties.GetName(t) == "登录后启动 FlyPin");
            if (MacLogin.Phase == "move")
            {
                void Refresh() => Click(view.Rows.GetVisualDescendants().OfType<Button>()
                    .Single(b => Equals(b.Content,"重新检查")));
                void Conflict(byte[] before)
                {
                    Check(!Field().IsEffectivelyEnabled && LoginStartup.Read().Unavailable != null, "conflict UI");
                    foreach (bool request in new[] { true, false })
                    {
                        try { LoginStartup.Set(request); throw new InvalidOperationException("overwrote conflict"); }
                        catch (IOException) { }
                        Check(File.ReadAllBytes(entry).SequenceEqual(before), "conflict contents");
                    }
                }
                byte[] original = File.ReadAllBytes(entry);
                Conflict(original);
                File.Move(entry, entry + ".old");
                byte[] foreign = "<plist version=\"1.0\"><dict><key>Label</key><string>Other</string></dict></plist>"u8.ToArray();
                File.WriteAllBytes(entry, foreign);
                Refresh();
                Conflict(foreign);
                File.Delete(entry);
                File.CreateSymbolicLink(entry, entry + ".old");
                Refresh();
                Conflict(original);
                Check(new FileInfo(entry).LinkTarget == entry + ".old", "symlink preserved");
                File.Delete(entry);
                Refresh();
            }
            bool old = MacLogin.Phase == "withdraw";
            var toggle = Field();
            Check(view.Heading.Text == "系统" && toggle.IsEffectivelyEnabled && toggle.IsEffectivelyVisible &&
                toggle.IsChecked == old && LoginStartup.Read() == (old,null), "initial toggle");
            toggle.IsChecked = !old;
            Click(toggle);
            Check(!accepted.IsCompleted && toggle.IsChecked != old && LoginStartup.Read() == (old,null), "draft");
            Click(apply ? view.ApplyButton : view.DismissButton);
            Check(await accepted.WaitAsync(token) == apply && LoginStartup.Read() == (apply ? !old : old,null),
                "apply=" + apply);
            await Task.Delay(200, token);
        }
    }
}
