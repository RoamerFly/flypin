using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using SkiaSharp;
using System.Runtime.InteropServices;

namespace FlyPin.Desktop;

// Standalone entry point, on an isolated Windows desktop with synthetic inputs.
internal sealed class EditorInkChecks : Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());
    private static string output = "";

    [STAThread]
    public static int Main(string[] args)
    {
        output = Path.GetFullPath(args.Single());
        if (Directory.Exists(output)) return 2;
        Directory.CreateDirectory(output);
        Portable.Data = Directory.CreateDirectory(Path.Combine(output,"env","data")).FullName;
        return AppBuilder.Configure<EditorInkChecks>().UsePlatformDetect().StartWithClassicDesktopLifetime([]);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            throw new InvalidOperationException("Desktop lifetime required");
        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var main = new SaveWindow();
        desktop.MainWindow = main;
        bool started = false;
        main.Opened += (_,_) => {
            if (started) return;
            started = true;
            Dispatcher.UIThread.Post(async () => {
                string path = Path.Combine(output, "result.txt");
                try
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(14));
                    await main.CheckEditorInk(desktop, output, timeout.Token);
                    File.AppendAllText(path, "PASS\n");
                    desktop.Shutdown(0);
                }
                catch (Exception error)
                {
                    File.AppendAllText(path, error.ToString());
                    desktop.Shutdown(1);
                }
            });
        };
        base.OnFrameworkInitializationCompleted();
    }

    internal static void KeyPress(Window target, Key key, KeyModifiers mods = KeyModifiers.Control) =>
        target.RaiseEvent(new KeyEventArgs { Key = key, KeyModifiers = mods, RoutedEvent = InputElement.KeyDownEvent });
}

internal sealed partial class PinWindow
{
    internal void CheckLayerCommands(bool cancel)
    {
        if (!editingForSave || persisted || SessionOwner != null || SnapshotSize != new PixelSize(52,70))
            throw new IOException("Unexpected temporary pin or transformed size");
        if (cancel)
        {
            if (marks.Length != 1) throw new IOException("Editable marks lost");
            CommitInk([]);
            EditorInkChecks.KeyPress(this, Key.Escape, KeyModifiers.None);
            return;
        }
        CommitInk([new PinMark(PinTool.Cover, 0xffca2430, 4, [new(40,34), new(60,54)])]);
        EditorInkChecks.KeyPress(this, Key.Z);
        if (marks.Length != 0) throw new IOException("Undo failed");
        EditorInkChecks.KeyPress(this, Key.Y);
        if (marks.Length != 1) throw new IOException("Redo failed");
        EditorInkChecks.KeyPress(this, Key.Enter);
    }
}

public partial class SaveWindow
{
    [DllImport("user32.dll", EntryPoint="PostMessageW")]
    private static extern bool PostTestClose(nint window, uint message, nuint wParam, nint lParam);

    internal async Task CheckEditorInk(IClassicDesktopStyleApplicationLifetime desktop, string output, CancellationToken stop)
    {
        void Step(string name) => File.AppendAllText(Path.Combine(output,"result.txt"), name + "\n");
        async Task Wait(Func<bool> done, string label)
        {
            while (!done())
            {
                if (stop.IsCancellationRequested) throw new IOException(label + " " + Message.Text);
                await Task.Delay(35);
            }
        }
        var original = new SKBitmap(180,110,SKColorType.Bgra8888,SKAlphaType.Premul);
        original.Erase(SKColors.White);
        original.SetPixel(3,5,SKColors.Blue);
        SetSource(original);
        void Cut(PixelRect crop)
        {
            ToggleCrop(this, new());
            ApplyCrop(crop);
        }
        Cut(new(13,17,120,68));
        Rotate(this, new());
        Flip(true);
        Cut(new(6,11,52,70));
        Flip(false);
        HalfSize(this, new());
        foreach (bool cancel in new[] { false, true })
        {
            EditorInkChecks.KeyPress(this, Key.E);
            await Wait(() => desktop.Windows.OfType<PinWindow>().Any(p => p.IsVisible), "No ink dialog");
            desktop.Windows.OfType<PinWindow>().Single(p => p.IsVisible).CheckLayerCommands(cancel);
            await Wait(() => !editingInk && IsEnabled, "Return from ink dialog");
            using var bitmap = CurrentPixels()!;
            if (pins.Count != 0 || editorMarks.Length != 1 || bitmap.GetPixel(21,43) != new SKColor(202,36,48) ||
                OutputSize() != (26,35) || !Save.IsEnabled)
                throw new IOException("Layers, scale or crop lost " + Message.Text);
        }
        ShowOriginal(this, new());
        if (source != original || original.GetPixel(50,44) != SKColors.White) throw new IOException("Source modified");
        ShowCurrent(this, new());
        Step("Ink, undo/redo, rotated double crop, both mirrors, 50%, cancel and original toggle");
        EditorInkChecks.KeyPress(this, Key.E, KeyModifiers.Control|KeyModifiers.Alt);
        await Wait(() => pinEditor is { IsVisible:true }, "No .flypin dialog");
        var child = pinEditor!;
        child.Folder.Text = output;
        child.Stem.Text = "layers";
        EditorInkChecks.KeyPress(child, Key.S);
        await Wait(() => pinEditor == null && !editingInk, "Export " + child.Message.Text);
        var path = Path.Combine(output, "layers.flypin");
        var reopened = LegacyReview.OpenPin(path, false);
        using var raw = SKBitmap.Decode(reopened.Original);
        if (raw.GetPixel(3,5) != SKColors.Blue || raw.GetPixel(50,44) != SKColors.White ||
            reopened.Marks.Length != 1 || reopened.Effects.Crop != new PinCrop(23,86,52,70) ||
            reopened.Effects != InkView(original)) throw new IOException("Layer archive lost full-resolution edits");
        using (var archive = System.IO.Compression.ZipFile.OpenRead(path))
        using (var stream = archive.GetEntry("baseline.png")!.Open())
        using (var saved = SKBitmap.Decode(stream))
            if (saved.Width != 52 || saved.Height != 70 || saved.GetPixel(21,43) != new SKColor(202,36,48))
                throw new IOException("Wrong baseline");
        ResetSize(this, new());
        if (editorMarks.Length != 0 || original != source) throw new IOException("Reset did not restore original");
        Step("Editable .flypin written and reopened, unmasked original, flattened baseline, reset");
        string[] images = [Path.Combine(output,"one.png"),Path.Combine(output,"two.png")];
        foreach (var file in images) File.WriteAllBytes(file, EditorInkRenderer.Png(original));
        await ExpandImages(CheckPinBatch([..images, Path.Combine(output, "missing.png")]));
        if (pins.Count != 2) throw new IOException("Batch pin failure " + Message.Text);
        Step("Two image pins, unreadable path skipped");
        if (!CloseToTrayPreference.Read(Portable.Data)) throw new IOException("Tray default");
        CloseToTrayPreference.Write(Portable.Data, false);
        if (CloseToTrayPreference.Read(Portable.Data)) throw new IOException("Tray preference off");
        CloseToTrayPreference.Write(Portable.Data, true);
        canReactivate = true;
        InstallTray();
        if (tray == null) throw new IOException("Tray creation");
        if (!PostTestClose(this.TryGetPlatformHandle()!.Handle, 0x0010, 0, 0)) throw new IOException("WM_CLOSE");
        await Wait(() => !IsVisible, "Tray hide");
        if (closed || !pins.All(p => p.IsVisible) || pins.Count != 2) throw new IOException("Pins lost on hide");
        ActivateEditor(false);
        if (!IsVisible) throw new IOException("Restore failed");
        Close();
        if (!closed) throw new IOException("Explicit exit intercepted");
        Step("Tray default, off/on, WM_CLOSE, retained pins, activate and explicit exit");
    }
}
