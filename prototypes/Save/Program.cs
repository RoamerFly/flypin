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
            var smoke = args.Length == 3 && args[0] == "--smoke";
            if (smoke)
            {
                var target = Path.GetFullPath(args[2]);
                if (Directory.Exists(target)) throw new IOException("Test output must be a new folder");
                Directory.CreateDirectory(target);
                Portable.Data = Path.Combine(target, "env", "data");
            }
            var window = new SaveWindow();
            desktop.MainWindow = window;
            window.Opened += async (_, _) => {
                try
                {
                    if (args.Length > 0) window.LoadImage(args[smoke ? 1 : 0]);
                    if (!smoke) return;
                    long opened = Startup.ElapsedMilliseconds;
                    await Task.Delay(500);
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
