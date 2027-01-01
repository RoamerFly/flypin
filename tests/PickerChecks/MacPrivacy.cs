using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;

namespace FlyPin.Desktop;

// Read-only hosted check. The peer sees only our own window identifiers.
internal sealed class MacPrivacy : Application
{
    [STAThread]
    public static int Main(string[] args)
    {
        static string? Env(string key) => Environment.GetEnvironmentVariable(key);
        if (!OperatingSystem.IsMacOS() || args is not ["empty" or "legacy"] || Env("GITHUB_ACTIONS") != "true" ||
            Env("RUNNER_ENVIRONMENT") != "github-hosted" || Env("RUNNER_TEMP") is not { } temp ||
            Env("HOME") is not { } home || !Path.IsPathFullyQualified(home) || Path.GetDirectoryName(home) != temp ||
            !Path.GetFileName(home).StartsWith("flypin-privacy-", StringComparison.Ordinal) ||
            Env("CFFIXED_USER_HOME") != home || Directory.GetCurrentDirectory() != home ||
            AppContext.BaseDirectory.TrimEnd('/') != Path.Combine(home, "FlyPin.app/Contents/MacOS") ||
            FlyPin.Updates.BundleProfile.Root != Path.Combine(home, "Library/Application Support/FlyPin")) return 2;
        return AppBuilder.Configure<MacPrivacy>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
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
                host.ConfigureWorkbench();
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(55));
                await host.VerifyUnavailablePrivacy(app.Args![0]=="legacy",limit.Token,
                    Directory.GetCurrentDirectory(),Path.Combine(FlyPin.Updates.BundleProfile.Root!,"data"),
                    MacPointer.PrivacyWindow);
                Console.WriteLine("MAC_PRIVACY_UI_OK "+app.Args[0]);
                app.Shutdown();
            }
            catch (Exception error) { Console.Error.WriteLine(error); app.Shutdown(1); }
        });
        base.OnFrameworkInitializationCompleted();
    }
}

internal static partial class MacPointer
{
    internal static string PrivacyWindow(Window window)
    {
        var native=NativeWindow(window);
        if (native==0 || !window.IsVisible) throw new IOException("Missing NSWindow");
        var id=Send(native,sel_registerName("windowNumber"));
        if (id<=0) throw new IOException("Missing window number");
        return $"{Environment.ProcessId} {id}";
    }
}
