using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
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
            // Only an explicit readable opt-in can end the selection.
            catch (Exception) { return true; }
        }
    }

    // SelectionToolbar.Complete chooses the direct path before entering this
    // modal. A failed preview must not re-dispatch the selection as direct OCR.
    internal static async Task PreviewSelectionText(Window owner, SKBitmap pixels, CancellationToken token)
    {
        if (token.IsCancellationRequested || !owner.IsVisible) return;
        SKImage? image = null;
        bool shown = false;
        try
        {
            image = SKImage.FromBitmap(pixels) ?? throw new IOException("无法读取截图。");
            var host = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow as SaveWindow;
            var dialog = new OcrWindow(image, 0, fromSelection: true) {
                Archive = host?.NewArchiveTicket(),
#if CLASSIC_NATIVE
                TextTransfer = OcrWindow.previewTransferFixture,
#endif
            };
            dialog.Opened += (_, _) => shown = true;
            using var registration = token.Register(() => Dispatcher.UIThread.Post(() =>
            {
                if (dialog.IsVisible) dialog.Close();
            }));
            await dialog.ShowDialog(owner);
        }
        finally { if (!shown) image?.Dispose(); }
    }

#if CLASSIC_NATIVE
    private Func<SKImage,int,CancellationToken,Task<TableResult>>? testWorkbenchTableRead;
#endif

    private async void OpenClassicText()
    {
        if (closed || !IsEnabled || source == null || HasCaptureChild(this)) return;
        try
        {
            OcrWindow window;
            using (var pixels = CurrentPixels() ?? throw new IOException("无法读取当前图片。"))
                window = new OcrWindow(SKImage.FromBitmap(pixels),0,workbenchReview:true)
                {
                    Archive = currentArchive,
#if CLASSIC_NATIVE
                    TextTransfer = OcrWindow.previewTransferFixture ?? new OcrTextTransfer(
                        _ => throw new IOException("Missing review test writer"),
                        () => throw new IOException("Missing review test reader")),
#endif
                };
            await ShowSettingsDialog(window,this);
            if (!closed && IsVisible && IsEnabled && CaptureDialog == null &&
                workbenchCommands.TryGetValue("识别图片文字", out var command))
                command.Focus();
            await window.Reading;
        }
        catch (Exception error) { if (!closed) Report(error.Message); }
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
#if CLASSIC_NATIVE
                if (testWorkbenchTableRead is { } read) return await read(snapshot,rotation,token);
#endif
                return await OfflineOcr.ReadTable(snapshot, rotation, token);
            }, loadAtOpen: true) { Name = "ocrResult" };
            await ShowSettingsDialog(window, this);
            if (!closed && IsVisible && IsEnabled && CaptureDialog == null &&
                workbenchCommands.TryGetValue("表格转 Excel", out var command))
                command.Focus();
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
    // CaptureTools.cs creates 572x315. AuroraWindow.OnLoad then adds its
    // Font.Height + 25 header, leaving the original editing area intact.
    private const int PreviewBand = 41;

    private Grid ProofreadLayout(Grid root, WrapPanel actions, WrapPanel recovery)
    {
        Name = workbenchReview ? "ocrResult" : "captureOcrPreview";
        ClassicCaptureFields.Apply(this);
        this.Bind(Window.BackgroundProperty,this.GetResourceObservable("FlyPinPanel"));
        status.Name = "ocrBanner";
        status.Text = Title;
        status.FontWeight = FontWeight.Bold;
        status.Margin = new Thickness(16,0);
        status.TextWrapping = TextWrapping.NoWrap;
        status.TextTrimming = TextTrimming.CharacterEllipsis;
        status.PropertyChanged += (_, e) =>
        {
            if (e.Property != TextBlock.TextProperty) return;
            Title = status.Text ?? (workbenchReview ? "图片转文字" : "识别文字");
            ToolTip.SetTip(status, status.Text);
        };
        var band = new Grid { Height = PreviewBand, Children = { new AuroraSky(), status } };
        root.RowSpacing = 0;
        if (workbenchReview)
        {
            band.ColumnDefinitions = new("*,Auto");
            Grid.SetColumnSpan(band.Children[0],2);
            Grid.SetColumn(recovery,1);
            recovery.VerticalAlignment = VerticalAlignment.Center;
            recovery.Margin = new Thickness(0,0,10,0);
            band.Children.Add(recovery);
            editor.AcceptsTab = false;
            left.Name = "ocrLeft";
            rotate.Name = "ocrRight";
            left.Width = rotate.Width = 126;
        }
        else root.Children.Add(recovery);
        editor.Name = "ocrText";
        editor.FontSize = 12;
        editor.Padding = new Thickness(8,6);
        editor.CornerRadius = new CornerRadius(8);
        editor.Bind(TextBox.BackgroundProperty,editor.GetResourceObservable("FlyPinField"));
        editor.Bind(TextBox.ForegroundProperty,editor.GetResourceObservable("FlyPinLight"));
        editor.Bind(TextBox.BorderBrushProperty,editor.GetResourceObservable("FlyPinEdge"));
        // The Fluent accent class otherwise restores the OS blue treatment
        // over the 1.0.1 SoftButton's mint background.
        copy.Classes.Remove("accent");
        copy.CornerRadius = new CornerRadius(11);
        copy.Bind(Button.BackgroundProperty,copy.GetResourceObservable("FlyPinMint"));
        copy.Bind(Button.BorderBrushProperty,copy.GetResourceObservable("FlyPinMint"));
        copy.Bind(Button.ForegroundProperty,copy.GetResourceObservable("FlyPinAccentText"));
        void PreviewColors()
        {
            if (Application.Current is not { } app) return;
            if (app.TryGetResource("FlyPinMint", ActualThemeVariant, out var mint) && mint is IBrush brush)
            {
                Resources["TextControlBorderBrushFocused"] = brush;
                copy.Resources["ButtonBackgroundPointerOver"] = brush;
                copy.Resources["ButtonBorderBrushPointerOver"] = brush;
            }
            if (app.TryGetResource("FlyPinAccentText", ActualThemeVariant, out var text) && text is IBrush ink)
                copy.Resources["ButtonForegroundPointerOver"] = ink;
        }
        PreviewColors();
        ActualThemeVariantChanged += (_,_) => PreviewColors();
        ScrollViewer.SetVerticalScrollBarVisibility(editor,ScrollBarVisibility.Auto);
        actions.Name = "ocrBar";
        actions.Margin = new Thickness(5,0);
        foreach (var item in actions.Children) item.Margin = new Thickness(3,8,3,7);
        copy.Name = "copyOcr";
        autoCopy.Name = "ocrDirectNext";
        autoCopy.Width = 152;
        format.Name = "ocrFormat";
        AutomationProperties.SetName(format, "排版");
        format.CornerRadius = new CornerRadius(10);
        format.Bind(ComboBox.BackgroundProperty,format.GetResourceObservable("FlyPinField"));
        format.Bind(ComboBox.BorderBrushProperty,format.GetResourceObservable("FlyPinEdge"));
        Opened += (_,_) => editor.Focus();
        Grid.SetRow(root,1);
        return new Grid { RowDefinitions = new("Auto,*"), Children = { band,root } };
    }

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
            content.Children.Add(new Image { Name = "ocrSource", Source = comparison, Stretch = Stretch.Uniform, Margin = new(0, 0, 6, 0) });
        }
        catch (Exception) { comparison?.Dispose(); comparison = null; }
    }
}
