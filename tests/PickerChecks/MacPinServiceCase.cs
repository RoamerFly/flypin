using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using SkiaSharp;

namespace FlyPin.Desktop;

internal static partial class MacPinService
{
    internal static string LastServiceEvent = "no callback";
    static partial void ServiceTrace(string eventName)
    {
        LastServiceEvent = eventName;
        Console.WriteLine($"Service {eventName}");
    }

    [STAThread]
    public static int Main(string[] args)
    {
        string? home = Environment.GetEnvironmentVariable("HOME");
        string? temp = Environment.GetEnvironmentVariable("RUNNER_TEMP");
        if (args.Length != 0 || !OperatingSystem.IsMacOS() ||
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
            home == null || temp == null || Path.GetDirectoryName(home) != temp.TrimEnd('/') ||
            !Path.GetFileName(home).StartsWith("flypin-finder-", StringComparison.Ordinal) ||
            AppContext.BaseDirectory.TrimEnd('/') != Path.Combine(home, "FlyPin.app/Contents/MacOS") ||
            FlyPin.Updates.BundleProfile.Root != Path.Combine(home, "Library/Application Support/FlyPin")) return 2;
        return global::Program.Main(args);
    }

    [DllImport(ObjC, EntryPoint="objc_msgSend")] private static extern void Invoke(nint obj, nint sel,
        nint board, nint data, out nint error);

    internal static string? Deliver(params string[] paths)
    {
        var target = Get(app, Sel("servicesProvider"));
        if (target == 0 || target != provider) throw new IOException("Missing AppKit receiver");
        var board = Get(Class("NSPasteboard"), Sel("pasteboardWithUniqueName"));
        try
        {
            var objects = Get(Class("NSMutableArray"), Sel("array"));
            foreach (string path in paths)
                Send(objects, Sel("addObject:"), One(Class("NSURL"), Sel("fileURLWithPath:"), Str(path)));
            if (One(board, Sel("writeObjects:"), objects) == 0 ||
                Get(Get(board, Sel("pasteboardItems")), Sel("count")) != paths.Length)
                throw new IOException("Failed to prepare service input");
            var before = Get(board, Sel("changeCount"));
            Invoke(target, Sel(Selector), board, 0, out var error);
            if (Get(board, Sel("changeCount")) != before) throw new IOException("Modified service pasteboard");
            return Text(error);
        }
        finally { Release(board, Sel("releaseGlobally")); }
    }
}

public partial class SaveWindow
{
    static SaveWindow()
    {
        var home = Environment.GetEnvironmentVariable("HOME")!;
        string first = Path.Combine(home, "中文 置顶 100%.png"), second = Path.Combine(home, "内部打开.png");
        void Fixture(string file, SKColor color)
        {
            using var bitmap = new SKBitmap(224, 144);
            bitmap.Erase(color);
            using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(file, encoded.ToArray());
        }
        bool Pixels(SKBitmap? image, SKColor color)
        {
            if (image is not { Width:224, Height:144 }) return false;
            for (int y = 0; y < 144; y++) for (int x = 0; x < 224; x++)
                if (image.GetPixel(x,y) != color) return false;
            return true;
        }
        int stage = 0;
        long pressed = 0;
        var clientStatus = Path.Combine(home, "client-status");
        DispatcherTimer.Run(() =>
        {
            if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime app ||
                app.MainWindow is not SaveWindow window || !window.workbench) return true;
            try
            {
                if (stage == 0 && Environment.GetEnvironmentVariable("FLYPIN_FINDER_EXTERNAL") == "1")
                {
                    var image = Path.Combine(home, "Finder check.png");
                    Fixture(image, SKColors.Blue);
                    FileManagerIntegration.Set(true);
                    if (FileManagerIntegration.Read() != (true,null)) throw new IOException("Service not ready");
                    // LaunchServices and the CI shell have separate AX grants.
                    // The client is started by the shell only after this signal.
                    File.WriteAllText(Path.Combine(home, "service-ready"), Environment.ProcessId.ToString());
                    pressed = Environment.TickCount64;
                    stage = 20;
                }
                else if (stage == 20 && File.Exists(clientStatus))
                {
                    if (File.ReadAllText(clientStatus) != "0") throw new IOException("Service unavailable");
                    pressed = Environment.TickCount64;
                    stage = 21;
                }
                else if (stage == 20 && Environment.TickCount64 - pressed > 28000)
                    throw new IOException("No external client status");
                else if (stage == 21 && !window.openingDocuments &&
                    window.pins.SingleOrDefault() is { IsVisible:true, Topmost:true } externalPin)
                {
                    using var bitmap = SKBitmap.Decode(externalPin.ExportSnapshot(PinOutput.Original).Png);
                    if (!Pixels(bitmap, SKColors.Blue) || window.IsVisible || window.source != null ||
                        window.documentWindows.Count != 0 || OpenAsPins.Read(Portable.Data))
                        throw new IOException("external pin");
                    FileManagerIntegration.Set(false);
                    Console.WriteLine("FINDER_EXTERNAL_PASS single topmost 32256 pixels editor-hidden");
                    app.Shutdown();
                    return false;
                }
                else if (stage == 21 && Environment.TickCount64 - pressed > 12000)
                {
                    var state = string.Join(",", app.Windows.Select(w => $"{w.GetType().Name}/{w.IsVisible}/{w.Topmost}"));
                    throw new IOException($"service={MacPinService.LastServiceEvent} provider={FileManagerIntegration.Read()} " +
                        $"opening={window.openingDocuments} pins={window.pins.Count} source={window.source != null} windows={state}");
                }
                else if (stage == 0)
                {
                    Fixture(first, SKColors.Red);
                    Fixture(second, SKColors.Blue);
                    var initial = FileManagerIntegration.Read();
                    if (initial != (false,null)) throw new IOException("initial " + initial);
                    if (MacPinService.Deliver(first)?.Contains("已关闭") != true) throw new IOException("default");
                    FileManagerIntegration.Set(true);
                    var other = Path.Combine(home, "record.mp4");
                    File.WriteAllText(other, "test");
                    if (FileManagerIntegration.Read() != (true,null) || MacPinService.Deliver(first, second) == null ||
                        MacPinService.Deliver(other) == null || MacPinService.Deliver(first + ".png") == null)
                        throw new IOException("invalid input accepted");
                    stage++;
                }
                else if (stage == 1)
                {
                    if (window.IsVisible || window.pins.Count != 0 || window.openingDocuments ||
                        window.source != null || window.documentWindows.Count != 0) throw new IOException("unexpected open");
                    var damaged = Path.Combine(home, "invalid.png");
                    File.WriteAllText(damaged, "broken image");
                    if (MacPinService.Deliver(damaged) is { } failed) throw new IOException(failed);
                    stage = 10;
                }
                else if (stage == 10 && app.Windows.SingleOrDefault(w => w.IsVisible && w.Title == "FlyPin 图片贴图") is { } dialog)
                {
                    if (window.IsVisible || window.pins.Count != 0 || window.source != null ||
                        window.documentWindows.Count != 0) throw new IOException("damaged image opened an editor");
                    dialog.Close();
                    stage = 11;
                }
                else if (stage == 11 && !window.openingDocuments)
                {
                    if (MacPinService.Deliver(first) is { } reason) throw new IOException(reason);
                    stage = 2;
                }
                else if (stage == 2 && !window.openingDocuments &&
                    window.pins.SingleOrDefault() is { IsVisible:true, Topmost:true } pin)
                {
                    using var bitmap = SKBitmap.Decode(pin.ExportSnapshot(PinOutput.Original).Png);
                    if (!Pixels(bitmap, SKColors.Red) || window.IsVisible || window.source != null ||
                        window.documentWindows.Count != 0 || OpenAsPins.Read(Portable.Data)) throw new IOException("pin");
                    FileManagerIntegration.Set(false);
                    if (FileManagerIntegration.Read() != (false,null) ||
                        MacPinService.Deliver(second)?.Contains("已关闭") != true) throw new IOException("disable");
                    stage++;
                }
                else if (stage == 3)
                {
                    if (window.IsVisible || window.pins.Count != 1 || window.openingDocuments || window.source != null)
                        throw new IOException("disabled side effect");
                    FileManagerIntegration.Set(true);
                    window.OpenDocuments([first]);
                    stage++;
                }
                else if (stage == 4 && !window.openingDocuments && window.IsVisible &&
                    window.Save.IsEnabled && Pixels(window.source, SKColors.Red))
                {
                    _ = window.OpenImageAsync(second);
                    stage++;
                }
                else if (stage == 5 && window.Save.IsEnabled && Pixels(window.source, SKColors.Blue))
                {
                    FileManagerIntegration.Set(false);
                    if (window.pins.Count != 1 || window.documentWindows.Count != 0 || OpenAsPins.Read(Portable.Data))
                        throw new IOException("ordinary/internal open");
                    Console.WriteLine("FINDER_RECEIVER_PASS private-pasteboard disabled invalid single topmost 32256 pixels revoked ordinary internal");
                    app.Shutdown();
                    return false;
                }
                else return true;
                Console.WriteLine($"Finder receiver stage={stage}");
                return true;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"Finder receiver stage={stage} {e}");
                app.Shutdown(3);
                return false;
            }
        }, TimeSpan.FromMilliseconds(150));
    }
}
