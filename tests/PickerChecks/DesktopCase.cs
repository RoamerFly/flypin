using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;

namespace FlyPin.Desktop;

// Link one targeted case via -p:FlyPinCase=... on an isolated test desktop.
internal sealed class DesktopCase : Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());
    private static string directory = "";

    [STAThread]
    public static int Main(string[] args)
    {
        directory = Path.GetFullPath(args.Single());
        if (Directory.Exists(directory)) return 2;
        Portable.Data = Directory.CreateDirectory(Path.Combine(directory, "env", "data")).FullName;
        return AppBuilder.Configure<DesktopCase>().UsePlatformDetect().StartWithClassicDesktopLifetime([]);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            throw new InvalidOperationException("Desktop lifetime required");
        var owner = new SaveWindow();
        desktop.MainWindow = owner;
        bool started = false;
        owner.Opened += (_,_) =>
        {
            if (started) return;
            started = true;
            Dispatcher.UIThread.Post(async () =>
            {
                var log = Path.Combine(directory, "result.txt");
                try
                {
                    using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(14));
                    var summary = await owner.RunDesktopCase(directory, stop.Token).WaitAsync(stop.Token);
                    File.WriteAllText(log, "PASS " + summary);
                    desktop.Shutdown(0);
                }
                catch (Exception error)
                {
                    File.WriteAllText(log, error.ToString());
                    desktop.Shutdown(1);
                }
            });
        };
        base.OnFrameworkInitializationCompleted();
    }
}
