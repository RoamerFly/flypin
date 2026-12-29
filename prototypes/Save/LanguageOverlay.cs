using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using FlyPin.Core;
using SkiaSharp;

namespace FlyPin.Desktop;

internal sealed partial class LanguageWindow
{
    private sealed record Overlay(byte[] Png, Bitmap Original, Bitmap Translated) : IDisposable
    {
        public void Dispose() { Original.Dispose(); Translated.Dispose(); }
    }

    private Overlay? overlay;
    private readonly Image preview = new() { Stretch = Stretch.Uniform };
    private readonly Button originalView = new() { Content = "原图" };
    private readonly Button translatedView = new() { Content = "译文覆盖" };
    private readonly Button expandView = new() { Content = "展开" };
    private readonly Button saveOverlay = new() { Content = "保存译图…", IsVisible = false, IsEnabled = false,
        HotKey = new KeyGesture(Key.S, KeyModifiers.Control) };
    private readonly Grid comparison = new() { RowDefinitions = new("Auto,*"), RowSpacing = 6, IsVisible = false };
    private readonly Grid contentArea = new() { ColumnDefinitions = new("*,Auto") };
    private CancellationTokenSource? savingOverlay;
    private string? lastOverlayFolder;

    private Grid BuildOverlayPreview()
    {
        var views = new WrapPanel { ItemSpacing = 4, LineSpacing = 4, HorizontalAlignment = HorizontalAlignment.Center,
            Children = { originalView, translatedView, expandView } };
        comparison.Children.Add(views);
        comparison.Children.Add(preview);
        Grid.SetRow(preview, 1);
        contentArea.Children.Add(result);
        contentArea.Children.Add(comparison);
        Grid.SetColumn(comparison, 1);
        originalView.Click += (_, _) => ShowPreview(true);
        translatedView.Click += (_, _) => ShowPreview(false);
        expandView.Click += (_, _) => ExpandPreview(result.IsVisible);
        DesktopKeys.AddMacCommand(this, saveOverlay, Key.S);
        ToolTip.SetTip(saveOverlay, $"按原始分辨率另存译文覆盖图为 PNG    {DesktopKeys.Label}+S");
        ToolTip.SetTip(copyImage, "复制译文覆盖图");
        saveOverlay.Click += async (_, _) => await SaveTranslation(PickTranslation);
        return contentArea;
    }

    private void ShowPreview(bool original)
    {
        preview.Source = original ? overlay?.Original : overlay?.Translated;
        originalView.Classes.Set("accent", original);
        translatedView.Classes.Set("accent", !original);
    }

    private void ExpandPreview(bool expand)
    {
        result.IsVisible = !expand;
        contentArea.ColumnDefinitions[0].Width = expand ? GridLength.Auto : GridLength.Star;
        contentArea.ColumnDefinitions[1].Width = overlay == null ? GridLength.Auto : GridLength.Star;
        contentArea.ColumnSpacing = expand || overlay == null ? 0 : 10;
        expandView.Content = expand ? "收起" : "展开";
    }

    private void SetOverlay(Overlay? next)
    {
        var old = overlay;
        overlay = next;
        ShowPreview(false);
        ExpandPreview(false);
        old?.Dispose();
        comparison.IsVisible = saveOverlay.IsVisible = copyImage.IsVisible = next != null;
        pin.IsVisible = next != null && editor != null;
        saveOverlay.IsEnabled = copyImage.IsEnabled = pin.IsEnabled = next != null && active == null;
    }

    private async Task RenderOverlay(SKBitmap pixels, (PixelBox Bounds, string Text)[] blocks, CancellationToken token)
    {
        // Both views belong to this request, even if a new image arrives in the editor.
        var next = await Task.Run(() =>
        {
            using var translated = TranslatedImage.Render(pixels, blocks, token);
            using var png = ChatImage.EncodePng(translated, translated.Width, translated.Height);
            token.ThrowIfCancellationRequested();
            var original = SaveWindow.TranslationPreview(pixels);
            try { return new Overlay(png.ToArray(), original, SaveWindow.TranslationPreview(translated)); }
            catch { original.Dispose(); throw; }
        }, token);
        if (closed || token.IsCancellationRequested) next.Dispose();
        else SetOverlay(next);
        token.ThrowIfCancellationRequested();
    }

    private async Task<string?> PickTranslation(CancellationToken token)
    {
        const string title = "保存译文覆盖图";
        string name = $"FlyPin_译图_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.png";
        string? folder = lastOverlayFolder ?? editor?.TranslationFolder;
        if (folder != null && !await SaveWindow.FolderAvailable(folder, 500, token)) folder = null;
        token.ThrowIfCancellationRequested();
        if (DesktopCapture.UsesPortal)
        {
            var choice = await FolderPortal.Choose(this, title, folder, token, name);
            if (choice.Available) return choice.Folder;
            token.ThrowIfCancellationRequested();
        }
        using var start = folder == null ? null : await StorageProvider.TryGetFolderFromPathAsync(folder);
        token.ThrowIfCancellationRequested();
        using var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions {
            Title = title, SuggestedFileName = name, SuggestedStartLocation = start, DefaultExtension = "png",
            ShowOverwritePrompt = true, FileTypeChoices = [new FilePickerFileType("PNG 图片") { Patterns = ["*.png"] }]
        });
        return file == null ? null : file.TryGetLocalPath() ?? throw new IOException("请使用本地可写目录。");
    }

    private async Task SaveTranslation(Func<CancellationToken, Task<string?>> choose)
    {
        if (closed || active != null || savingOverlay != null || overlay == null) return;
        var bytes = overlay.Png;
        using var stop = savingOverlay = new CancellationTokenSource();
        var token = stop.Token;
        submit.IsEnabled = saveOverlay.IsEnabled = false;
        try
        {
            string? path = await choose(token);
            if (path == null || closed) return;
            await Task.Run(() => SaveWindow.WriteTranslation(path, bytes, token), token);
            if (closed) return;
            lastOverlayFolder = Path.GetDirectoryName(path);
            feedback.Text = "已保存译文覆盖图　" + Path.GetFileName(path);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { if (!closed) feedback.Text = "未能保存译图。" + ex.Message; }
        finally
        {
            savingOverlay = null;
            if (!closed) submit.IsEnabled = saveOverlay.IsEnabled = true;
        }
    }
}

public partial class SaveWindow
{
    internal string TranslationFolder => CurrentFolder;

    internal static Bitmap TranslationPreview(SKBitmap source)
    {
        // Bound the two preview surfaces independently of the full-resolution PNG.
        double scale = Math.Min(1, 1440d / Math.Max(source.Width, source.Height));
        int width = Math.Max(1, (int)Math.Round(source.Width * scale));
        int height = Math.Max(1, (int)Math.Round(source.Height * scale));
        using var scaled = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(scaled);
        using var image = SKImage.FromBitmap(source);
        canvas.Clear(SKColors.Transparent);
        canvas.DrawImage(image, new SKRect(0, 0, width, height), new SKSamplingOptions(SKFilterMode.Linear));
        canvas.Flush();
        return CopyPreview(scaled);
    }

    internal static void WriteTranslation(string path, byte[] png, CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(path) || !Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase))
            throw new IOException("请选择本地目录并使用 .png 扩展名。");
        ValidateStem(Path.GetFileNameWithoutExtension(path));
        WriteConfirmedWorkbook(path, temp => {
            token.ThrowIfCancellationRequested();
            using var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            file.Write(png);
            file.Flush(true);
            token.ThrowIfCancellationRequested();
        });
    }
}
