using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using FlyPin.Desktop;
using System.Diagnostics;

internal static class Portable
{
    public static string Data { get; set; } = Path.Combine(AppContext.BaseDirectory, "env", "data");
}

internal class Program : Application
{
    internal static readonly Stopwatch Startup = new Stopwatch();

    private static DesktopActivation? activation;

    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--recovery-smoke", var directory] &&
            Environment.GetEnvironmentVariable("FLYPIN_RESTORE_TEST") == "1")
        {
            Console.OutputEncoding = new System.Text.UTF8Encoding(false);
            if (!RecordingRecovery.Available) return 2;
            var session = RecordingRecovery.Find(directory).Single();
            try { RecordingRecovery.Export(session, false).GetAwaiter().GetResult(); }
            catch (IOException error)
            {
                Console.Error.WriteLine(error.Message);
                return 5;
            }
            return 0;
        }
        if (OperatingSystem.IsLinux() && args is ["--probe-window-cast"])
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            try { return ProbeCast(timeout.Token).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { Console.WriteLine("cancelled"); return 0; }
            catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        }
        if (OperatingSystem.IsLinux() && args is ["--probe-portal"])
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try
            {
                using var bitmap = ScreenshotPortal.Capture(timeout.Token).GetAwaiter().GetResult();
                Console.WriteLine(bitmap == null ? "declined" : $"image {bitmap.Width}x{bitmap.Height}");
                return 0;
            }
            catch (OperationCanceledException) { Console.WriteLine("cancelled"); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args is ["--test-signal", var scope] && scope.StartsWith("test-"))
        {
            using var check = new DesktopActivation(scope);
            return check.IsOwner ? 3 : check.Forward(true).GetAwaiter().GetResult();
        }
        Startup.Start();
        bool shortcut = args is ["--capture"];
        using var channel = args.Length <= 1 ? new DesktopActivation(AppContext.BaseDirectory) : null;
        if (channel is { IsOwner: false } && (args.Length == 0 || shortcut))
            return channel.Forward(shortcut).GetAwaiter().GetResult();
        if (channel is { IsOwner: true }) activation = channel;
        var builder = AppBuilder.Configure<Program>().UsePlatformDetect();
        if (OperatingSystem.IsLinux() && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")))
                builder.UseWayland();
            else
                builder.UseWaylandWithFallback();
        }
        return builder.StartWithClassicDesktopLifetime(args);
    }

    private static async Task<int> ProbeCast(CancellationToken cancel)
    {
        await using var session = await WindowCast.Open(cancel, () => Console.Error.WriteLine("ScreenCast Start"));
        if (session == null) { Console.WriteLine("declined"); return 0; }
        using var frame = await session.Read(true,cancel) ?? throw new IOException("No window frame");
        Console.WriteLine($"window {frame.Width}x{frame.Height}");
        return 0;
    }

    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var args = desktop.Args ?? [];
            var smoke = args.Length == 3 && args[0] is "--external-smoke" or "--clipboard-smoke" or "--scroll-smoke" or "--smoke" or "--capture-smoke" or "--portal-window-smoke" or "--portal-timeout-smoke" or "--mac-record-smoke" or "--cast-record-smoke" or "--cast-interrupt-smoke" or "--cast-scroll-smoke" or "--cast-revoke-smoke" or "--recovery-window-smoke";
            if (smoke)
            {
                var target = Path.GetFullPath(args[2]);
                if (Directory.Exists(target)) throw new IOException("Test output must be a new folder");
                Directory.CreateDirectory(target);
                if (args[0] == "--external-smoke" && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true")
                    target = Path.GetDirectoryName(target)!; // Three fresh processes share one private portable store.
                Portable.Data = Path.Combine(target, "env", "data");
            }
            var window = new SaveWindow();
            bool shortcut = args is ["--capture"];
            if (shortcut)
            {
                // Start with no editor on screen. Closing the picker should not
                // shut down the application before the editor receives its image.
                desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                window.Closed += (_, _) => desktop.Shutdown();
                Dispatcher.UIThread.Post(() => {
                    desktop.MainWindow = window;
                    window.ActivateEditor(true);
                });
            }
            else desktop.MainWindow = window;
            if (activation != null) window.ListenForActivation(activation);
            bool started = false;
            window.Opened += async (_, _) => {
                if (started) return;
                started = true;
                try
                {
                    window.SetupShortcut(activation != null || smoke);
                    if (!smoke && activation != null)
                    {
                        window.InstallTray();
                        window.RestorePins();
                    }
                    if (shortcut) return;
                    if (smoke && args[0] == "--clipboard-smoke")
                    {
                        await WaylandClicks.FocusReader(window);
                        if (args[1] == "files") await window.CheckFiles(Path.GetFullPath(args[2]));
                        else await window.CheckClipboard();
                        desktop.Shutdown(0);
                        return;
                    }
                    if (smoke && args[0] == "--scroll-smoke")
                    {
                        window.VerifyScroll(args[1], Path.GetFullPath(args[2]));
                        desktop.Shutdown(0);
                        return;
                    }
                    if (args.Length > 0) window.LoadImage(args[smoke ? 1 : 0]);
                    if (!smoke) return;
                    long opened = Startup.ElapsedMilliseconds;
                    await Task.Delay(500);
                    if (args[0] == "--recovery-window-smoke")
                    {
                        await window.VerifyRecoveryWindow(Path.GetFullPath(args[2]));
                        desktop.Shutdown(0);
                        return;
                    }
                    if (args[0] == "--mac-record-smoke")
                    {
                        await window.VerifyMacRecording(Path.GetFullPath(args[2]));
                        desktop.Shutdown(0);
                        return;
                    }
                    if (args[0] is "--cast-record-smoke" or "--cast-interrupt-smoke")
                    {
                        await window.VerifyWindowRecording(Path.GetFullPath(args[2]), args[0] == "--cast-interrupt-smoke");
                        desktop.Shutdown(0);
                        return;
                    }
                    if (args[0] is "--cast-scroll-smoke" or "--cast-revoke-smoke")
                    {
                        await window.VerifyWindowScroll(Path.GetFullPath(args[2]), args[0] == "--cast-revoke-smoke");
                        desktop.Shutdown(0);
                        return;
                    }
                    if (args[0] == "--external-smoke")
                    {
                        await window.VerifyExternalDesktop(Path.GetFullPath(args[2]));
                        desktop.Shutdown(0);
                        return;
                    }
                    if (args[0] is "--portal-window-smoke" or "--portal-timeout-smoke")
                        await window.VerifyPortalRecovery(args[0] == "--portal-timeout-smoke");
                    else if (args[0] == "--capture-smoke") await window.VerifyCapture();
                    else
                    {
                        if (Environment.GetEnvironmentVariable("FLYPIN_TEST_PIN") == "1")
                            await window.VerifyPins(Path.GetFullPath(args[2]));
                        if (Environment.GetEnvironmentVariable("FLYPIN_TEST_CONTEXT_MENU") == "1")
                            await window.VerifyEditorMenu(Path.GetFullPath(args[2]));
                        if (Environment.GetEnvironmentVariable("FLYPIN_TEST_QUESTIONS") == "1")
                            await window.VerifyQuestions(Path.GetFullPath(args[2]));
                        await ShortcutChecks.VerifyChannel();
                        Console.WriteLine("PASS activation child process to UI");
                        if (Environment.GetEnvironmentVariable("FLYPIN_TEST_NATIVE_F1") == "1" &&
                            (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()))
                        {
                            await ShortcutChecks.VerifyNative(window);
                            Console.WriteLine("PASS native F1 delivery, release and reacquire");
                        }
                    }
                    window.Verify(Path.GetFullPath(args[2]), opened);
                    if (args[0] == "--smoke" && Environment.GetEnvironmentVariable("FLYPIN_TEST_QUESTIONS") == "1")
                        SaveWindow.VerifyMovedPlaces(args[1], Path.GetFullPath(args[2]));
                    desktop.Shutdown(0);
                }
                catch (Exception ex)
                {
                    if (!smoke) { window.Report(ex.Message); return; }
                    File.WriteAllText(Path.Combine(args[2], "failure.txt"), ex.ToString());
                    desktop.Shutdown(1);
                }
            };
        }
        base.OnFrameworkInitializationCompleted();
    }
}
