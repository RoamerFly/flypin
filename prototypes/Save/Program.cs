using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;
using FlyPin.Desktop;
using System.Diagnostics;

internal static class Portable
{
    public static string Data { get; set; } = Path.Combine(AppContext.BaseDirectory, "env", "data");
}

internal class Program : Application
{
    internal static readonly Stopwatch Startup = new Stopwatch();

    [STAThread]
    public static int Main(string[] args)
    {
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
        Startup.Start();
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
            var smoke = args.Length == 3 && args[0] is "--smoke" or "--capture-smoke";
            if (smoke)
            {
                var target = Path.GetFullPath(args[2]);
                if (Directory.Exists(target)) throw new IOException("Test output must be a new folder");
                Directory.CreateDirectory(target);
                Portable.Data = Path.Combine(target, "env", "data");
            }
            var window = new SaveWindow();
            desktop.MainWindow = window;
            bool started = false;
            window.Opened += async (_, _) => {
                if (started) return;
                started = true;
                try
                {
                    if (args.Length > 0) window.LoadImage(args[smoke ? 1 : 0]);
                    if (!smoke) return;
                    long opened = Startup.ElapsedMilliseconds;
                    await Task.Delay(500);
                    if (args[0] == "--capture-smoke") await window.VerifyCapture();
                    window.Verify(Path.GetFullPath(args[2]), opened);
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
