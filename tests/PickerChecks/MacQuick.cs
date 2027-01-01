using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using SkiaSharp;

namespace FlyPin.Desktop;

// Reuse the same mounted dialogs and real quick-save command as Linux.
// The independent AppKit client observes focus, clicks and reads Finder.
internal sealed class MacQuick : Application
{
    [STAThread]
    public static int Main(string[] args)
    {
        static string? Env(string key) => Environment.GetEnvironmentVariable(key);
        if (!OperatingSystem.IsMacOS() || args.Length != 0 || Env("GITHUB_ACTIONS") != "true" ||
            Env("RUNNER_ENVIRONMENT") != "github-hosted" || Env("RUNNER_TEMP") is not { } temp ||
            Env("HOME") is not { } home || !Path.IsPathFullyQualified(home) || Path.GetDirectoryName(home) != temp ||
            !Path.GetFileName(home).StartsWith("flypin-quick-", StringComparison.Ordinal) ||
            Env("CFFIXED_USER_HOME") != home || Directory.GetCurrentDirectory() != home ||
            AppContext.BaseDirectory.TrimEnd('/') != Path.Combine(home, "FlyPin.app/Contents/MacOS") ||
            FlyPin.Updates.BundleProfile.Root != Path.Combine(home, "Library/Application Support/FlyPin")) return 2;
        return AppBuilder.Configure<MacQuick>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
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
                Directory.CreateDirectory("Pictures");
                using (var decoy = new SKBitmap(55,45))
                {
                    decoy.Erase(SKColors.Red);
                    using var png = decoy.Encode(SKEncodedImageFormat.Png,100);
                    File.WriteAllBytes("Pictures/中文, 目标2.png", png.ToArray());
                }
                bool activated = false;
                host.Activated += (_,_) => activated = true;
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(40));
                await host.VerifyLinuxQuick(app,limit.Token);
                if (activated || host.IsActive) throw new IOException("Hidden editor took focus");
                Check("Pictures/retry.png",204,110,SKColors.Green);
                Check("Pictures/中文, 目标.png",224,112,SKColors.Gold);
                Check("Pictures/中文, 目标2.png",55,45,SKColors.Red);
                Console.WriteLine("MAC_QUICK_PASS 22440 original pixels after edit, silent retry, 25088 saved pixels, one click, hidden host");
                app.Shutdown();
            }
            catch (Exception e) { Console.Error.WriteLine(e); app.Shutdown(1); }
        });
        base.OnFrameworkInitializationCompleted();
    }

    private static void Check(string path, int width, int height, SKColor color)
    {
        using var image = SKBitmap.Decode(path);
        if (image.Width != width || image.Height != height) throw new IOException("Unexpected size " + path);
        for (int y = 0; y < height; y++) for (int x = 0; x < width; x++)
            if (image.GetPixel(x,y) != color) throw new IOException("Unexpected pixel " + path);
    }
}
