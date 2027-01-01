using Avalonia.Controls;
using Avalonia.Interactivity;
using FlyPin.Core;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task<string> CheckLanguageOverlay(string directory, CancellationToken stop)
    {
        using var pixels = new SKBitmap(1600, 480);
        pixels.Erase(new SKColor(35, 120, 114));
        var dialog = new LanguageWindow("", () => throw new IOException("Re-read live source"), this);
        dialog.Show(this);
        try
        {
            var path = Path.Combine(directory, "译图 对照.png");
            await dialog.CheckComparison(pixels, path, stop);
            return "PASS translation preview toggle, original retained, full-resolution PNG and invalid suffix";
        }
        finally { dialog.Close(); }
    }
}

internal sealed partial class LanguageWindow
{
    internal async Task CheckComparison(SKBitmap pixels, string path, CancellationToken stop)
    {
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await RenderOverlay(pixels, [(new PixelBox(48, 40, 350, 100), "示例 Translation")], stop);
        if (overlay == null || preview.Source != overlay.Translated || overlay.Translated.PixelSize.Width != 1440 ||
            !saveOverlay.IsVisible || !saveOverlay.IsEnabled) throw new IOException("Translation preview not ready");
        Click(originalView);
        Click(expandView);
        if (preview.Source != overlay.Original || result.IsVisible) throw new IOException("Original view lost");
        await SaveTranslation(_ => Task.FromResult<string?>(path));
        using var exported = SKBitmap.Decode(path) ?? throw new IOException(feedback.Text);
        if (exported.Width != pixels.Width || exported.Height != pixels.Height ||
            exported.GetPixel(0, 0) != pixels.GetPixel(0, 0) ||
            exported.GetPixel(50, 42) == pixels.GetPixel(50, 42) || pixels.GetPixel(50, 42) != pixels.GetPixel(0, 0))
            throw new IOException("Wrong translation image or changed source");
        Click(translatedView);
        string invalid = Path.ChangeExtension(path, ".jpg");
        await SaveTranslation(_ => Task.FromResult<string?>(invalid));
        if (File.Exists(invalid) || !saveOverlay.IsEnabled || preview.Source != overlay.Translated ||
            feedback.Text?.Contains(".png") != true) throw new IOException("Failed save affected overlay");
        SetOverlay(null);
        if (preview.Source != null || !result.IsVisible || saveOverlay.IsVisible)
            throw new IOException("Stale overlay after switching result");
    }
}
