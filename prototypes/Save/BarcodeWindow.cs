using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using SkiaSharp;
using ZXing;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private void ReadCode(object? sender, RoutedEventArgs e)
    {
        if (source == null) { Report("请先截图或打开一张图片。"); return; }
        try
        {
            using var image = CurrentPixels();
            new BarcodeWindow(SKImage.FromBitmap(image!)).Show(this);
        }
        catch (Exception error) { Report(error.Message); }
    }
}

internal sealed partial class BarcodeWindow : Window
{
    private readonly SKImage snapshot;
    private readonly TextBox text = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button copy = new() { Content = "复制内容", IsEnabled = false, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly ComboBox mode = new() {
        ItemsSource = new[] { "自动检测常见码制", "MSI（保留校验位）", "MSI（验证 Mod 10）" },
        SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch
    };
    private Task reading = Task.CompletedTask;
    private bool closed;
    private Result? result;

    internal BarcodeWindow(SKImage image)
    {
        snapshot = image;
        DesktopTheme.StyleDialog(this);
        Title = "条码内容";
        Width = 460;
        Height = 250;
        MinWidth = 340;
        MinHeight = 250;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new Grid { Margin = new Thickness(10), RowSpacing = 8, RowDefinitions = new("Auto,Auto,*,Auto") };
        Grid.SetRow(status, 1);
        Grid.SetRow(text, 2);
        Grid.SetRow(copy, 3);
        copy.Classes.Add("accent");
        root.Children.Add(mode);
        root.Children.Add(status);
        root.Children.Add(text);
        root.Children.Add(copy);
        Content = root;
        Opened += (_, _) => {
            mode.SelectionChanged += (_, _) => reading = Read();
            reading = Read();
        };
        Closed += async (_, _) => { closed = true; await reading; snapshot.Dispose(); };
        copy.Click += async (_, _) => {
            try
            {
                var clipboard = Clipboard ?? throw new IOException("剪贴板不可用。");
                string value = text.Text ?? "";
                await clipboard.SetTextAsync(value);
                status.Text = (await clipboard.TryGetTextAsync())?.ReplaceLineEndings() == value.ReplaceLineEndings()
                    ? "已复制 " + result?.BarcodeFormat + " 内容。" : "未能确认复制，请选中文字后手动复制。";
            }
            catch (Exception ex) { status.Text = ex.Message; }
        };
    }

    private async Task Read()
    {
        int selected = mode.SelectedIndex;
        mode.IsEnabled = copy.IsEnabled = false;
        text.Text = "";
        status.Text = "正在本机识别…";
        result = null;
        try
        {
            var decoded = await Task.Run(() => Decode(snapshot, selected));
            if (closed) return;
            result = decoded;
            text.Text = decoded?.Text ?? "";
            status.Text = decoded?.BarcodeFormat.ToString() ?? "未识别到匹配的二维码或条码。";
            copy.IsEnabled = !string.IsNullOrEmpty(text.Text);
        }
        catch (Exception ex) { if (!closed) status.Text = ex.Message; }
        finally { if (!closed) mode.IsEnabled = true; }
    }

    private static Result? Decode(SKImage image, int selected)
    {
        double scale = Math.Min(1, 4096.0 / Math.Max(image.Width, image.Height));
        int w = Math.Max(1, (int)(image.Width * scale)), h = Math.Max(1, (int)(image.Height * scale));
        using var bitmap = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        canvas.DrawImage(image, new SKRect(0, 0, w, h), new SKSamplingOptions(SKFilterMode.Nearest));
        canvas.Flush();
        var reader = new BarcodeReaderGeneric { AutoRotate = true };
        reader.Options.TryHarder = true;
        if (selected != 0)
        {
            reader.Options.PossibleFormats = [BarcodeFormat.MSI];
            reader.Options.AssumeMSICheckDigit = selected == 2;
        }
        return reader.Decode(bitmap.Bytes, w, h, RGBLuminanceSource.BitmapFormat.BGRA32);
    }
}
