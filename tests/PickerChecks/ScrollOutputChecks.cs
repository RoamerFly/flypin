using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using SkiaSharp;
using System.Text.Json;

namespace FlyPin.Desktop;

// Run on a private test desktop. Never acquire actual display frames or register hotkeys.
internal sealed class ScrollOutputChecks : Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());
    private static string output = "";

    [STAThread]
    public static int Main(string[] args)
    {
        output = Path.GetFullPath(args.Single());
        if (Directory.Exists(output)) return 2;
        Directory.CreateDirectory(output);
        Portable.Data = Directory.CreateDirectory(Path.Combine(output, "env","data")).FullName;
        File.WriteAllBytes(Path.Combine(Portable.Data, "quick-save.json"), JsonSerializer.SerializeToUtf8Bytes(new
        {
            Folder = output, Template = "long.png", Notify = false, Overwrite = false
        }));
        return AppBuilder.Configure<ScrollOutputChecks>().UsePlatformDetect().StartWithClassicDesktopLifetime([]);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            throw new InvalidOperationException("Scroll output checks require the desktop lifetime");
        var main = new SaveWindow();
        desktop.MainWindow = main;
        main.Opened += (_,_) => Dispatcher.UIThread.Post(() => Check(desktop, main));
        base.OnFrameworkInitializationCompleted();
    }

    private static async void Check(IClassicDesktopStyleApplicationLifetime desktop, SaveWindow owner)
    {
        static void Command(Window window, Key key, KeyModifiers mods = KeyModifiers.None) =>
            window.RaiseEvent(new KeyEventArgs { Key = key, KeyModifiers = mods, RoutedEvent = InputElement.KeyDownEvent });
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        async Task<Window> AwaitWindow(string title)
        {
            while (true)
            {
                await Task.Delay(40, cancel.Token);
                if (desktop.Windows.FirstOrDefault(w => w.IsVisible && w.Title == title) is { } window) return window;
            }
        }
        try
        {
            using var pixels = new SKBitmap(256,1024,SKColorType.Bgra8888,SKAlphaType.Premul);
            pixels.Erase(new SKColor(76,86,105));
            pixels.SetPixel(117,508,new SKColor(200,30,60));
            pixels.SetImmutable();
            var preview = SaveWindow.ShowScrollPreview(owner, pixels, false, cancel.Token, null, 256, 256);
            var dialog = await AwaitWindow("FlyPin · 长截图预览");
            Command(dialog, Key.S, KeyModifiers.Control);
            var child = await AwaitWindow("保存图片");
            Command(child, Key.Escape);
            while (child.IsVisible || !dialog.IsEnabled) await Task.Delay(40,cancel.Token);
            await Dispatcher.UIThread.InvokeAsync(() => {}, DispatcherPriority.Background);
            Command(dialog, Key.S, KeyModifiers.Control | KeyModifiers.Shift);
            string path = Path.Combine(output, "long.png");
            while (!File.Exists(path)) await Task.Delay(40,cancel.Token);
            Command(dialog, Key.Escape);
            await preview.WaitAsync(cancel.Token);
            using var saved = SKBitmap.Decode(path) ?? throw new IOException("Missing PNG");
            if (saved.Width != pixels.Width || saved.Height != pixels.Height ||
                !saved.GetPixelSpan().SequenceEqual(pixels.GetPixelSpan()))
                throw new IOException("Preview markers or edits changed the original image");
            File.WriteAllText(Path.Combine(output,"result.txt"),"PASS preview, cancel editor, quick save, exact 256x1024 pixels");
            desktop.Shutdown(0);
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(output, "result.txt"), ex.ToString());
            desktop.Shutdown(1);
        }
    }
}
