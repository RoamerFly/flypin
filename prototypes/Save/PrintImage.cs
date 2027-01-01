using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using FlyPin.Core;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private bool printBusy;
    private bool preparingPrint;

    private void PrintImage(object? sender, RoutedEventArgs e) => PrintCurrent(false);
    private void PrintPreviewImage(object? sender, RoutedEventArgs e) => PrintCurrent(true);

    private async void PrintCurrent(bool preview)
    {
        if (preparingPrint || printBusy || closed || capturing || savingImage || editingInk || loadingImage || !IsEnabled ||
            CaptureDialog != null || OwnedWindows.Any(w => w.IsVisible)) return;
        if (source == null) { Report("请先截图或打开图片，再进行打印。"); return; }
        if (!Save.IsEnabled) { Report("请等待预览完成，并检查图片尺寸。"); return; }
        preparingPrint = true;
        try
        {
            if (workbench && workbenchAfter != null)
            {
                using var sheet = await ComparisonSheet();
                if (closed || capturing || savingImage || !IsEnabled) return;
                if (preview) await PrintPreview(sheet);
                else await PrintDirect(sheet, this);
                return;
            }
            var (w, h) = OutputSize();
            CheckSize(w, h);
            using var image = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
            using (var canvas = new SKCanvas(image))
            {
                canvas.Clear(SKColors.White);
                DrawView(source, canvas, new(w, h, rotation, ".pdf", 100, false,
                    w == OriginalWidth && h == OriginalHeight, flipX, flipY));
            }
            image.SetImmutable();
            if (preview) await PrintPreview(image);
            else await PrintDirect(image, this);
        }
        catch (Exception error) { if (!closed) Report(error.Message); }
        finally { preparingPrint = false; }
    }

    private async Task PrintDirect(SKBitmap image, Window owner)
    {
        if (printBusy || closed) return;
        printBusy = true;
        using var job = new CancellationTokenSource();
        void Cancel(object? sender, EventArgs e) => job.Cancel();
        owner.Closed += Cancel;
        try
        {
            if (await PrintOutput.Confirm(owner, image, null, job.Token) && !closed) Report("已提交打印。");
        }
        catch (OperationCanceledException) when (job.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!closed) await ShowDesktopNotice(ex.Message, "打印图片");
        }
        finally
        {
            owner.Closed -= Cancel;
            printBusy = false;
        }
    }

    private async Task PrintPreview(SKBitmap image)
    {
        var dialog = new Window { Title = "打印预览", Width = 820, Height = 620, MinWidth = 620, MinHeight = 480,
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var previewImage = new Image { Stretch = Stretch.Uniform };
        var count = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        var previous = new Button { Content = "上一页" };
        var next = new Button { Content = "下一页" };
        var note = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var paper = new ComboBox { ItemsSource = new[] { "A4", "Letter", "A3" }, SelectedIndex = 0 };
        var direction = new ComboBox { ItemsSource = new[] { "纵向", "横向" },
            SelectedIndex = image.Width > image.Height ? 1 : 0 };
        var mode = new ComboBox { ItemsSource = new[] { "单页适应", "长图分页" }, SelectedIndex = 0 };
        var pdf = new Button { Content = "保存为 PDF…" };
        var print = new Button { Content = "选择打印机…" };
        print.Classes.Add("accent");
        var cancel = new Button { Content = "取消", IsCancel = true };
        var options = new StackPanel { Spacing = 10, Children = {
            new TextBlock { Text = $"当前图片   {image.Width} × {image.Height} px" },
            new TextBlock { Text = "纸张" }, paper, new TextBlock { Text = "方向" }, direction,
            new TextBlock { Text = "缩放" }, mode,
            new TextBlock { Text = "四边页边距 12.7 mm", FontSize = 12 }, note, print, pdf, cancel
        }};
        var nav = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 12, Margin = new Thickness(0, 12, 0, 0), Children = { previous, count, next } };
        var sheet = new DockPanel();
        DockPanel.SetDock(nav, Dock.Bottom);
        sheet.Children.Add(nav);
        sheet.Children.Add(new Border { Background = Brushes.LightGray, Padding = new Thickness(14), Child = previewImage });
        var panel = new Grid { ColumnDefinitions = new("*,230"), ColumnSpacing = 20, Margin = new Thickness(20) };
        var controls = new ScrollViewer { Content = options };
        Grid.SetColumn(controls, 1);
        panel.Children.Add(sheet);
        panel.Children.Add(controls);
        dialog.Content = panel;

        Bitmap? thumbnail = null;
        int page = 0;
        PrintLayout? layout = null;
        CancellationTokenSource? active = null;
        void Refresh(int index)
        {
            if (active != null) return;
            try
            {
                layout = new PrintLayout(image.Width, image.Height, (PrintPaper)paper.SelectedIndex,
                    direction.SelectedIndex == 1, mode.SelectedIndex == 1);
                page = Math.Clamp(index, 0, layout.Pages.Count - 1);
                using var bitmap = PrintOutput.Raster(image, layout, page, 1);
                var fresh = CopyPreview(bitmap);
                previewImage.Source = fresh;
                thumbnail?.Dispose();
                thumbnail = fresh;
                previous.IsEnabled = page > 0;
                next.IsEnabled = page + 1 < layout.Pages.Count;
                count.Text = $"第 {page + 1} / {layout.Pages.Count} 页";
                pdf.IsEnabled = true;
                print.IsEnabled = true;
                note.Text = $"共 {layout.Pages.Count} 页，在系统窗口中确认打印。";
            }
            catch (Exception error)
            {
                layout = null;
                previewImage.Source = null;
                count.Text = "";
                previous.IsEnabled = next.IsEnabled = print.IsEnabled = pdf.IsEnabled = false;
                note.Text = error.Message;
            }
        }
        async Task Output(bool save)
        {
            if (layout == null || active != null) return;
            var plan = layout;
            using var job = new CancellationTokenSource();
            active = job;
            panel.IsEnabled = false;
            try
            {
                if (save)
                {
#if CLASSIC_NATIVE
                    string? path = testPrintPdfPath;
#else
                    string? path = await ChoosePrintPdf(dialog, job.Token);
#endif
                    if (path == null) return;
                    if (!Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
                        throw new IOException("请使用 .pdf 文件扩展名。");
                    await Task.Run(() => {
                        var existing = InspectExisting(path);
                        var bytes = PrintOutput.Pdf(image, plan, job.Token);
                        job.Token.ThrowIfCancellationRequested();
                        WriteFile(new ImageExport(Path.GetDirectoryName(path)!, path, ".pdf", bytes), existing);
                    }, job.Token);
                }
                else if (!await PrintOutput.Confirm(dialog, image, plan, job.Token)) return;
                active = null;
                dialog.Close(true);
                Report(save ? "已保存打印版 PDF。" : "已将图片提交到打印队列。");
            }
            catch (OperationCanceledException) { note.Text = "已取消。"; }
            catch (Exception error) { note.Text = error.Message; }
            finally { active = null; panel.IsEnabled = true; }
        }
        previous.Click += (_, _) => Refresh(page - 1);
        next.Click += (_, _) => Refresh(page + 1);
        dialog.Opened += (_, _) => mode.Focus();
        dialog.AddHandler(InputElement.KeyDownEvent, (_, args) => {
            if (active != null || layout == null || paper.IsDropDownOpen || direction.IsDropDownOpen ||
                mode.IsDropDownOpen || args.KeyModifiers != KeyModifiers.None ||
                args.Key is not (Key.PageUp or Key.PageDown)) return;
            args.Handled = true;
            Refresh(page + (args.Key == Key.PageDown ? 1 : -1));
        }, RoutingStrategies.Tunnel);
        foreach (var item in new[] { paper, direction, mode }) item.SelectionChanged += (_, _) => Refresh(0);
        cancel.Click += (_, _) => dialog.Close(false);
        print.Click += async (_, _) => await Output(false);
        pdf.Click += async (_, _) => await Output(true);
        dialog.Closing += (_, args) => { if (active != null) { args.Cancel = true; active.Cancel(); } };
        try { Refresh(0); await ShowSettingsDialog(dialog, this); }
        finally { previewImage.Source = null; thumbnail?.Dispose(); }
    }

    private async Task<string?> ChoosePrintPdf(Window dialog, CancellationToken token)
    {
        string? initial = await FolderAvailable(CurrentFolder, 500, token) ? CurrentFolder : null;
        if (DesktopCapture.UsesPortal)
        {
            var (available, path) = await FolderPortal.Choose(dialog, "保存打印版 PDF", initial, token, "FlyPin.pdf");
            if (available) return path;
        }
        using var folder = initial == null ? null : await dialog.StorageProvider.TryGetFolderFromPathAsync(initial);
        token.ThrowIfCancellationRequested();
        using var file = await dialog.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions {
            Title = "保存打印版 PDF", SuggestedStartLocation = folder, SuggestedFileName = "FlyPin.pdf",
            DefaultExtension = "pdf", ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType("PDF") { Patterns = ["*.pdf"] }]
        });
        return file == null ? null : file.TryGetLocalPath() ?? throw new IOException("请使用本地可写目录。");
    }
}

internal static class PrintOutput
{
    // A null plan is the classic single sheet. Only the explicit preview supplies
    // preset media, rotation and page breaks. Never fall back to a silent queue.
    internal static Task<bool> Confirm(Window owner, SKBitmap image, PrintLayout? plan, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
#if CLASSIC_NATIVE && HOSTED_LOCAL_PRINT
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Environment.GetEnvironmentVariable("FLYPIN_PRINT_LOCAL")!="1" ||
            Environment.GetEnvironmentVariable("FLYPIN_CHECK_INCREMENT")!="hosted-print")
            throw new IOException("Local queues on disposable runner only");
        if (OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("CUPS_SERVER")=="/run/cups/cups.sock")
            return PrintPortal.Send(owner,image,plan,token);
        if (OperatingSystem.IsMacOS() && Environment.GetEnvironmentVariable("CUPS_SERVER")=="/private/var/run/cupsd" &&
            Environment.GetEnvironmentVariable("FLYPIN_MAC_PRINT_LOOPBACK")=="1")
            return PrintMac.Send(image,plan,token);
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        return PrintWindows.Send(owner.TryGetPlatformHandle()?.Handle ?? 0, image, plan, token);
#elif CLASSIC_NATIVE
        if (OperatingSystem.IsWindows() && PrintWindows.TestReceiver != null)
            return PrintWindows.Send(owner.TryGetPlatformHandle()?.Handle ?? 0, image, plan, token);
        return Task.FromResult(SaveWindow.TestPrintConfirmation?.Invoke(owner,image,plan) ?? false);
#else
        if (OperatingSystem.IsWindows())
            return PrintWindows.Send(owner.TryGetPlatformHandle()?.Handle ?? 0, image, plan, token);
        if (OperatingSystem.IsMacOS()) return PrintMac.Send(image, plan, token);
        if (OperatingSystem.IsLinux()) return PrintPortal.Send(owner, image, plan, token);
        throw new PlatformNotSupportedException("此系统不支持打印，请在打印预览中保存 PDF。");
#endif
    }

    internal static bool Landscape(SKBitmap image, PrintLayout? plan) =>
        plan == null ? image.Width > image.Height : plan.Width > plan.Height;

    private static void Draw(SKCanvas canvas, SKBitmap image, PrintPage page)
    {
        canvas.Clear(SKColors.White);
        var r = page.Source;
        using var slice = new SKBitmap();
        if (!image.ExtractSubset(slice, SKRectI.Create(r.X, r.Y, r.Width, r.Height)))
            throw new IOException("无法读取打印区域。");
        using var view = SKImage.FromBitmap(slice);
        canvas.DrawImage(view, SKRect.Create((float)page.X, (float)page.Y, (float)page.Width, (float)page.Height),
            new SKSamplingOptions(SKFilterMode.Linear));
    }

    internal static SKBitmap Raster(SKBitmap image, PrintLayout layout, int index, int scale)
    {
        var result = new SKBitmap(layout.Width * scale, layout.Height * scale, SKColorType.Bgra8888, SKAlphaType.Premul);
        try
        {
            using var canvas = new SKCanvas(result);
            canvas.Scale(scale, scale);
            Draw(canvas, image, layout.Pages[index]);
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    internal static byte[] Pdf(SKBitmap image, PrintLayout layout, CancellationToken token)
        => Pdf(image, layout.Width, layout.Height, layout.Pages, token);

    internal static byte[] SinglePdf(SKBitmap image, PrintSheet sheet, CancellationToken token)
        => Pdf(image, sheet.Width, sheet.Height, [sheet.Fit(image.Width, image.Height)], token);

    // PDFKit fits this content-only PDF to the media selected in its print panel.
    // Do not bake A4 or a second set of margins into the direct-print document.
    internal static byte[] ContentPdf(SKBitmap image, CancellationToken token) =>
        Pdf(image, image.Width, image.Height,
            [new PrintPage(new PixelBox(0, 0, image.Width, image.Height), 0, 0, image.Width, image.Height)], token);

    private static byte[] Pdf(SKBitmap image, double width, double height, IReadOnlyList<PrintPage> pages,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var stream = new MemoryStream();
        using var document = SKDocument.CreatePdf(stream) ?? throw new IOException("无法创建 PDF。");
        foreach (var page in pages)
        {
            token.ThrowIfCancellationRequested();
            using var canvas = document.BeginPage((float)width, (float)height);
            Draw(canvas, image, page);
            document.EndPage();
        }
        document.Close();
        return stream.ToArray();
    }
}
