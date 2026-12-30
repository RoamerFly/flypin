using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Threading;
using FlyPin.Core;
using SkiaSharp;

namespace FlyPin.Desktop;

// Only the registration setup/teardown runs outside the production
// entry point. Explorer launches the same apphost as the resident.
internal static class ExplorerEntry
{
    internal static bool Hosted =>
        OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" &&
        Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") == "github-hosted" &&
        Environment.GetEnvironmentVariable("RUNNER_OS") == "Windows" &&
        long.TryParse(Environment.GetEnvironmentVariable("GITHUB_RUN_ID"), out _) &&
        Environment.GetEnvironmentVariable("RUNNER_TEMP") is { } temp &&
        string.Equals(Environment.ProcessPath, Path.Combine(temp, "flypin-explorer-publish", "FlyPin.Save.exe"),
                      StringComparison.OrdinalIgnoreCase);

    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--check-explorer-enable" or "--check-explorer-disable"])
        {
            if (!Hosted) return 3;
            bool enable = args[0] == "--check-explorer-enable";
            try
            {
                var old = FileManagerIntegration.Read();
                if (old.Unavailable != null || old.Enabled == enable) return 4;
                FileManagerIntegration.Set(enable);
                var now = FileManagerIntegration.Read();
                return now.Enabled == enable && now.Unavailable == null ? 0 : 5;
            }
            catch (Exception) { return 6; }
        }
        return global::Program.Main(args);
    }
}

public partial class SaveWindow
{
    static SaveWindow()
    {
        if (!ExplorerEntry.Hosted || Environment.GetEnvironmentVariable("FLYPIN_EXPLORER_OBSERVE") != "1") return;
        string folder = AppContext.BaseDirectory;
        static string Pixels(SKBitmap image)
        {
            var expected = new[] { new SKColor(38,93,152), new SKColor(204,84,48),
                                   new SKColor(65,167,119), new SKColor(227,184,61) };
            if (image.Width != 316 || image.Height != 178) return "bad-size";
            for (int y=0; y<image.Height; y++)
                for (int x=0; x<image.Width; x++)
                    if (image.GetPixel(x,y) != expected[(x>=158 ? 1 : 0) + (y>=89 ? 2 : 0)]) return "bad-rgb";
            return "316x178-exact";
        }
        void Log(string line) => File.AppendAllText(Path.Combine(folder,"input-events.txt"), line + "\n");
        Window.WindowOpenedEvent.AddClassHandler<SaveWindow>((w, _) => Log(w.workbench ? "workbench" : "editor"),
            RoutingStrategies.Direct | RoutingStrategies.Bubble);
        Window.WindowOpenedEvent.AddClassHandler<PinWindow>((_, _) => Log("pin-opened"),
            RoutingStrategies.Direct | RoutingStrategies.Bubble);
        bool ready = false, pinChecked = false, shown = false, loaded = false;
        DispatcherTimer.Run(() =>
        {
            if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime app ||
                app.MainWindow is not SaveWindow owner || !owner.workbench) return true;
            if (!ready && owner.tray is { IsVisible:true })
            {
                ready = true;
                Log($"resident ordinaryPin={OpenAsPins.Read(Portable.Data)}");
            }
            if (!pinChecked && !owner.openingDocuments && owner.pins.Count == 1 &&
                owner.pins.First() is { IsVisible:true, Topmost:true } pin)
            {
                pinChecked = true;
                using var pixels = SKBitmap.Decode(pin.ExportSnapshot(PinOutput.Original).Png);
                Log($"pinned {Pixels(pixels)} hidden={!owner.IsVisible} empty={owner.source == null} documents={owner.documentWindows.Count}");
            }
            // Only expose the existing empty workbench after the Shell
            // verdict. The Python driver uses actual Ctrl+O and the native
            // file picker. No image is supplied through this observer.
            if (!shown && pinChecked && File.Exists(Path.Combine(folder, "show-workbench")))
            {
                shown = true;
                owner.Show();
                owner.Activate();
            }
            if (shown && !loaded && owner.IsVisible && owner.source is { } bitmap && owner.Save.IsEnabled)
            {
                loaded = true;
                Log($"opened {Pixels(bitmap)} pins={owner.pins.Count} documents={owner.documentWindows.Count}");
            }
            return !owner.closed;
        },TimeSpan.FromMilliseconds(75));
    }
}
