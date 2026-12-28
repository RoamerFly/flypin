using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // Program creates a fresh output directory and redirects the portable
    // profile before the editor starts. Never toggle policies on a real profile.
    internal async Task CheckPinSession(string output)
    {
        var data = Path.Combine(Path.GetFullPath(output), "env", "data");
        string automatic = Path.Combine(data, "auto-pins");
        string kept = Path.Combine(data, "pin-prototype");
        string queue = Path.Combine(data, "closed-pins", "queue-v1.bin");
        if (Portable.Data != data || pins.Count != 0 || Directory.Exists(automatic) ||
            Directory.Exists(kept) || Directory.Exists(Path.GetDirectoryName(queue)))
            throw new IOException("Pin session check requires a fresh isolated profile.");
        if (Environment.GetEnvironmentVariable("FLYPIN_CHECK_CLASSIC_CARDS") == "1")
        {
            await CheckCardsAndJoin(output);
            return;
        }
        if (Environment.GetEnvironmentVariable("FLYPIN_CHECK_CLASSIC_PIN") == "1")
        {
            await CheckClassicPin(output);
            return;
        }
        using var report = new StreamWriter(new FileStream(Path.Combine(output, "session-report.txt"),
            FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        void Check(bool ok, string message)
        {
            report.WriteLine((ok ? "PASS " : "FAIL ") + message);
            if (!ok) throw new IOException("Pin session: " + message);
        }
        static bool HasPair(string folder, string extension)
        {
            if (!Directory.Exists(folder)) return false;
            var layouts = Directory.GetFiles(folder, "*.json");
            return layouts.Length == 1 && File.Exists(Path.ChangeExtension(layouts[0], extension));
        }
        static bool Empty(string folder) => !Directory.Exists(folder) || !Directory.EnumerateFiles(folder).Any();
        static bool Fixture(byte[]? bytes)
        {
            if (bytes == null) return false;
            using var image = SKBitmap.Decode(bytes);
            return image is { Width: 128, Height: 80 } && image.GetPixel(7, 11) == SKColors.Orange &&
                image.GetPixel(80, 44) == SKColors.Teal;
        }

        async Task DiscardDialog(PinWindow pin, bool confirm)
        {
            pin.RequestDiscard();
            pin.RequestDiscard();
            Window? dialog;
            Button[] buttons;
            do
            {
                await Task.Delay(25, limit.Token);
                dialog = pin.OwnedWindows.SingleOrDefault(w => w.IsVisible && w.Title == "销毁贴图");
                buttons = dialog?.GetVisualDescendants().OfType<Button>().ToArray() ?? [];
            } while (dialog == null || !buttons.Any(b => b.Content is "销毁"));
            var cancel = buttons.Single(b => b.Content is "取消");
            var discard = buttons.Single(b => b.Content is "销毁");
            if (!cancel.IsDefault || !cancel.IsCancel || discard.IsDefault)
                throw new IOException("Discard must default to cancel.");
            (confirm ? discard : cancel).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            // Let the asynchronous modal continuation run. No desktop input or
            // focus assumptions are needed on the private test desktop.
            do { await Task.Delay(25, limit.Token); }
            while (dialog.IsVisible || (confirm ? pins.Contains(pin) : !pin.IsEnabled));
        }

        EnablePinSession();
        using var sample = new SKBitmap(128, 80, SKColorType.Bgra8888, SKAlphaType.Premul);
        sample.Erase(SKColors.Teal);
        sample.SetPixel(7, 11, SKColors.Orange);
        var first = new PinWindow(CopyPreview(sample), Report);
        AddPin(first);
        Check(HasPair(automatic, ".png") && Empty(kept), "new pin immediately saved in automatic store");
        first.ChangeGroups(["会话样本"]);
        first.ExitSession();
        Check(pins.Count == 0 && HasPair(automatic, ".png") && !File.Exists(queue),
            "exit preserved the open pin without recording an ordinary close");
        RestorePins();
        var restored = pins.Single();
        Check(restored.IsVisible && restored.Groups.SequenceEqual(["会话样本"]) &&
            Fixture(restored.Png(source: true)) && HasPair(automatic, ".png"),
            "one restored pin retained original pixels and group");

        restored.Close();
        Check(pins.Count == 0 && Empty(automatic) && File.Exists(queue) &&
            Fixture(ClosedPinStore.Load(data).Single().Pixels), "ordinary close persisted the image in queue-v1.bin");
        RestoreLastPin();
        var reopened = pins.Single();
        Check(reopened.IsVisible && reopened.Groups.SequenceEqual(["会话样本"]) && Fixture(reopened.Png(source: true)) &&
            ClosedPinStore.Load(data).Count == 0 && HasPair(automatic, ".png"),
            "reopen consumed queue entry and restored a usable automatic pin");
        reopened.TogglePersistence();
        Check(Empty(automatic) && HasPair(kept, ".png"), "explicit keep promoted the existing automatic pin");

        var path = Path.Combine(output, "fixture.txt");
        using (var file = File.Open(path, FileMode.CreateNew, FileAccess.Write)) file.Write("fixture"u8);
        var card = new PinWindow([path], Report, ExpandImages);
        AddPin(card);
        await DiscardDialog(card, false);
        Check(card.IsVisible && pins.Contains(card) && HasPair(automatic, ".files"),
            "duplicate discard requests opened one prompt and cancel retained the file card");
        await DiscardDialog(card, true);
        Check(Empty(automatic) && ClosedPinStore.Load(data).Count == 0 && File.ReadAllText(path) == "fixture" &&
            pins.Single() == reopened, "discard removed only the card and preserved its original file");

        var text = new PinWindow("自动会话样本", Report);
        AddPin(text);
        var recent = new PinWindow("最近关闭样本", Report);
        AddPin(recent);
        recent.Close();
        Check(HasPair(automatic, ".text") && ClosedPinStore.Load(data).Single().Text == "最近关闭样本",
            "open and recently closed text pins stored separately");
        ApplyPinSessionSettings(new PinSessionSettings(false, false));
        Check(Empty(automatic) && !File.Exists(queue) && HasPair(kept, ".png") && reopened.IsVisible && text.IsVisible,
            "disabling both policies cleared automatic records and retained the explicit pin and open views");
    }
}
