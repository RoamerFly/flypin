using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task<string> RunDesktopCase(string directory, CancellationToken stop)
    {
        var home = Path.Combine(Portable.Data, "history");
        var display = new PixelRect(-480, 0, 480, 360);
        var area = new PixelRect(40,50,160,90);
        var anchor = new ReviewAnchor(display, display.Size, area, ReviewAnchor.CurrentBackend);
        var picture = new SKBitmap(area.Width,area.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
        picture.Erase(SKColors.White);
        picture.SetPixel(25,24,SKColors.Blue);
        SetSource(picture, anchor: anchor);
        ToggleCrop(this, new());
        ApplyCrop(new(8,10,82,42));
        HalfSize(this, new());

        async Task SaveNote(string? note)
        {
            RaiseEvent(new KeyEventArgs { Key = Key.B, KeyModifiers = KeyModifiers.Control,
                RoutedEvent = InputElement.KeyDownEvent });
            var dialog = OwnedWindows.OfType<Window>().Single(w => w.Title == "将当前图片保存为基准");
            if (note == null) dialog.Close();
            else dialog.Close(note);
            while (savingBaseline) await Task.Delay(35, stop);
            if (pendingArchives != 0) throw new IOException("Unfinished baseline");
        }
        await SaveNote(null);
        if (Directory.Exists(home) && Directory.GetFiles(home).Length != 0) throw new IOException("Cancel wrote data");
        await SaveNote("修改前 & <对照>");
        var entries = LegacyReview.Scan(home, stop).Item1;
        if (entries.Count != 1) throw new IOException("Missing baseline " + Message.Text);
        var seed = entries.Single().Seed();
        var stored = ReviewAnchor.Read(seed.Info, [display]);
        using var image = SKBitmap.Decode(seed.Baseline);
        if (stored.Selection != new PixelRect(48,60,82,42) || image.Width != 82 || image.Height != 42 ||
            image.GetPixel(17,14) != SKColors.Blue || entries.Single().Note != "修改前 & <对照>")
            throw new IOException("Crop anchor, note or baseline pixels");
        Flip(true);
        if (CurrentReviewAnchor() != null) throw new IOException("Mirrored anchor");
        await SaveNote("镜像");
        var after = LegacyReview.Scan(home,stop).Item1;
        if (after.Count != 2 || after.Single(x => x.Note == "镜像").Seed().Info.Element("Anchor") != null)
            throw new IOException("Stale anchor or previous record overwritten");
        SetSource(new SKBitmap(160,90));
        if (CurrentReviewAnchor() != null) throw new IOException("Stale source anchor");
        GlobalF1.IsVisible = true;
        GlobalF1.IsChecked = false;
        if (!RetryShortcuts().Contains("已关闭") || registered.Count != 0 ||
            File.Exists(Path.Combine(Portable.Data,"global-f1")))
            throw new IOException("Disabled retry changed registration");
        return "Ctrl+B, cancel, crop position, unscaled pixels, escaped note, mirrored fallback, append and disabled hotkey retry";
    }
}
