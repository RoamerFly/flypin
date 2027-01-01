using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using SkiaSharp;

namespace FlyPin.Desktop;

// Isolated desktop and in-memory clipboard images. No access to user clipboard contents.
internal sealed class EditorActionsChecks : Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());
    private static string directory = "";

    [STAThread]
    public static int Main(string[] args)
    {
        directory = Path.GetFullPath(args.Single());
        if (Directory.Exists(directory)) return 2;
        Portable.Data = Directory.CreateDirectory(Path.Combine(directory, "env", "data")).FullName;
        return AppBuilder.Configure<EditorActionsChecks>().UsePlatformDetect().StartWithClassicDesktopLifetime([]);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            throw new InvalidOperationException("Desktop lifetime required");
        var owner = new SaveWindow();
        desktop.MainWindow = owner;
        owner.Opened += (_,_) => Dispatcher.UIThread.Post(async () =>
        {
            var result = Path.Combine(directory, "result.txt");
            try
            {
                RegionPicker.CheckRelease();
                await owner.CheckImageCommands(directory).WaitAsync(TimeSpan.FromSeconds(12));
                File.WriteAllText(result, "PASS release option, Shift override, Ctrl+S, output PNG / PDF, crop gate, pin, modal capture routing and text input");
                desktop.Shutdown(0);
            }
            catch (Exception error)
            {
                File.WriteAllText(result, error.ToString());
                desktop.Shutdown(1);
            }
        });
        base.OnFrameworkInitializationCompleted();
    }
}

internal sealed partial class RegionPicker
{
    internal static void CheckRelease()
    {
        if (!RegionReleasePreference.ShowToolbar()) throw new IOException("Toolbar should open by default");
        RegionReleasePreference.Write(Portable.Data, false);
        if (RegionReleasePreference.ShowToolbar()) throw new IOException("Toolbar opt-out failed");
        RegionReleasePreference.Write(Portable.Data, true);
        using var frame = new RenderTargetBitmap(new PixelSize(200, 100));
        var area = new PixelRect(20, 10, 140, 72);
        PixelRect? accepted = null;
        RegionAction? action = null;
        var picker = new RegionPicker(frame, r => accepted = r) {
            regionAction = a => action = a, recalled = area,
            toolbarOnRelease = RegionReleasePreference.ShowToolbar()
        };
        if (!picker.KeepSelection(KeyModifiers.None) || picker.KeepSelection(KeyModifiers.Shift))
            throw new IOException("Wrong Shift behavior");
        if (!picker.HandleActionKey(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.S,
                KeyModifiers = KeyModifiers.Control }) || action != RegionAction.Save || accepted != area)
            throw new IOException("Selection did not reach Save");
    }
}

public partial class SaveWindow
{
    internal async Task CheckImageCommands(string directory)
    {
        void Command(Key key) => RaiseEvent(new KeyEventArgs { Key = key, KeyModifiers = KeyModifiers.Control,
            RoutedEvent = InputElement.KeyDownEvent });
        var pixels = new SKBitmap(160, 90, SKColorType.Bgra8888, SKAlphaType.Premul);
        pixels.Erase(SKColors.ForestGreen);
        SetSource(pixels);
        HalfSize(this, new());
        using var pasted = CopyBitmapPixels(preview!);
        if (pasted.Width != 80 || pasted.GetPixel(10,10) != SKColors.ForestGreen)
            throw new IOException("Paste buffer conversion");
        foreach (int index in new[] { 5, 0 })
        {
            Format.SelectedIndex = index;
            using var copy = SKBitmap.Decode(await ImageOutputPng());
            if (copy.Width != 80 || copy.Height != 45 || copy.GetPixel(8,15) != SKColors.ForestGreen)
                throw new IOException("Unexpected output for " + index);
        }
        ToggleCrop(this, new());
        try { await ImageOutputPng(); throw new IOException("Crop allowed stale output"); }
        catch (InvalidOperationException) { }
        CancelCrop();
        Folder.Text = directory;
        Stem.Text = "save-shortcut";
        Command(Key.S);
        while (savingImage) await Task.Delay(35);
        if (!File.Exists(Path.Combine(directory,"save-shortcut.png"))) throw new IOException("Save key " + Message.Text);
        Command(Key.T);
        if (pins.Count != 1 || pins[0].SnapshotSize != new PixelSize(80,45))
            throw new IOException("Pin key");
        var popup = new Window { Title = "Nested return" };
        var completion = ShowCapturableDialog<string?>(popup, this);
        if (CaptureDialog == null) throw new IOException("Snapshot not routed");
        popup.Close("accepted");
        if (await completion != "accepted" || CaptureDialog != null) throw new IOException("Modal result or callback lost");
        foreach (var key in new[] { Key.C, Key.V })
            if (HandleOutputShortcut(new KeyEventArgs { Key = key, KeyModifiers = KeyModifiers.Control,
                Source = Stem, RoutedEvent = InputElement.KeyDownEvent }))
                throw new IOException("Text field shortcut intercepted");
    }
}
