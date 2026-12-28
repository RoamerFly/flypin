using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using FlyPin.Core;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal static bool ShouldPreviewSelectionText
    {
        get
        {
            try { return !OcrCopyPreference.Read(Portable.Data); }
            catch (Exception) { return false; } // The direct route reports the read error and still opens a review.
        }
    }

    internal static async Task<bool?> PreviewSelectionText(Window owner, SKBitmap pixels, CancellationToken token)
    {
        if (token.IsCancellationRequested || !owner.IsVisible) return false;
        if (!ShouldPreviewSelectionText) return null;
        SKImage? image = null;
        bool shown = false;
        try
        {
            image = SKImage.FromBitmap(pixels) ?? throw new IOException("无法读取截图。");
            var host = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow as SaveWindow;
            var dialog = new OcrWindow(image, 0, fromSelection: true) { Archive = host?.NewArchiveTicket() };
            dialog.Opened += (_, _) => shown = true;
            using var registration = token.Register(() => Dispatcher.UIThread.Post(() =>
            {
                if (dialog.IsVisible) dialog.Close();
            }));
            await dialog.ShowDialog(owner);
            // 1.0.1 keeps the selection alive even after the user copies text.
            return false;
        }
        catch (Exception) { return shown || token.IsCancellationRequested ? false : null; }
        finally { if (!shown) image?.Dispose(); }
    }

    private async void OpenClassicTable()
    {
        if (closed || !IsEnabled) return;
        if (source == null) { Report("请先截图或打开一张图片。"); return; }
        try
        {
            using var pixels = CurrentPixels() ?? throw new IOException("无法读取当前图片。");
            using var snapshot = SKImage.FromBitmap(pixels) ?? throw new IOException("无法复制当前图片。");
            var ticket = currentArchive;
            var window = new OcrTableWindow(new TableResult([[""]], []), async (rotation, token) =>
            {
                ticket?.Save(ArchiveTrigger.Ocr, pixels);
                return await OfflineOcr.ReadTable(snapshot, rotation, token);
            }, loadAtOpen: true);
            await ShowSettingsDialog(window, this);
            await window.Reading;
        }
        catch (Exception error) { if (!closed) Report(error.Message); }
    }

    private async void OpenClassicFormula()
    {
        if (closed || !IsEnabled || imageLanguageOpen) return;
        if (source == null) { Report("请先截图或打开一张图片。"); return; }
        imageLanguageOpen = true;
        try
        {
            using var pixels = CurrentPixels() ?? throw new IOException("无法读取当前图片。");
            using var snapshot = pixels.Copy() ?? throw new IOException("无法复制当前图片。");
            var dialog = new LanguageWindow("", () => snapshot.Copy() ?? throw new IOException("无法读取截图副本。"),
                this, currentArchive, LanguageTask.Formula);
            await ShowSettingsDialog(dialog, this);
        }
        catch (Exception error) { if (!closed) Report(error.Message); }
        finally { imageLanguageOpen = false; }
    }
}

internal sealed partial class OcrWindow
{
    private readonly Button left = new() { Content = "左转 90° 重识" };
    private readonly ComboBox format = new() { ItemsSource = new[] { "保留换行", "合并成段" }, Width = 118,
        SelectedIndex = 0, VerticalAlignment = VerticalAlignment.Center };
    private string scanned = "";
    private Bitmap? comparison;
    private bool copyLong;

    internal static string LayoutText(string text, bool join) => !join ? text :
        System.Text.RegularExpressions.Regex.Replace(text.Trim(), @"(?<=\S)[ \t]*\r?\n[ \t]*(?=\S)", " ");

    private void SetScanned(string text)
    {
        scanned = text;
        format.SelectedIndex = 0;
        editor.Text = text;
        editor.CaretIndex = 0;
    }

    private void CompareSource(Grid content)
    {
        if (selectionPreview || Owner == null || Owner is SaveWindow) return;
        // Pin and long-image entry points own their windows independently.
        Width = 790;
        if (Owner is not PinWindow)
        {
            try { copyLong = OcrCopyPreference.Read(Portable.Data); }
            catch (Exception) { copyLong = false; }
        }
        try
        {
            double scale = Math.Min(1, Math.Min(800d / image.Width, 1000d / image.Height));
            using var pixels = new SKBitmap(Math.Max(1, (int)(image.Width * scale)), Math.Max(1, (int)(image.Height * scale)));
            using var canvas = new SKCanvas(pixels);
            canvas.Clear(SKColors.Transparent);
            canvas.DrawImage(image, new SKRect(0, 0, pixels.Width, pixels.Height), new SKSamplingOptions(SKFilterMode.Linear));
            using var png = pixels.Encode(SKEncodedImageFormat.Png, 90);
            using var stream = png.AsStream();
            comparison = new Bitmap(stream);
            content.ColumnDefinitions = new("42*,58*");
            Grid.SetColumn(editor, 1);
            content.Children.Add(new Image { Source = comparison, Stretch = Stretch.Uniform, Margin = new(0, 0, 6, 0) });
        }
        catch (Exception) { comparison?.Dispose(); comparison = null; }
    }
}
