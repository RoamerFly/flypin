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
    private async void ReadCode(object? sender, RoutedEventArgs e)
    {
        if (source == null) { Report("请先截图或打开一张图片。"); return; }
        try
        {
            BarcodeWindow dialog;
            using (var image = CurrentPixels() ?? throw new IOException("无法读取当前图片。"))
                dialog = new BarcodeWindow(SKImage.FromBitmap(image));
            if (workbench) await ShowSettingsDialog(dialog,this);
            else dialog.Show(this);
        }
        catch (Exception error) { Report(error.Message); }
    }
}

internal sealed partial class BarcodeWindow : Window
{
    private readonly SKImage snapshot;
    private readonly TextBox text = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock status = new() { Name = "barcodeFormat", MinHeight = 25, TextWrapping = TextWrapping.Wrap };
    private readonly Button copy = new() { Content = "复制内容", IsEnabled = false, Height = 38,
        HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Button dismiss = new() { Content = "取消", IsVisible = false, IsCancel = true };
    private readonly TextBlock prompt = new() { Text = "复制识别结果？", IsVisible = false };
    private readonly ComboBox mode = new() {
        Name = "barcodeMode", Height = 34,
        ItemsSource = new[] { "自动检测常见码制", "MSI（校验位作为内容）", "MSI（验证 Mod 10）" },
        SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch
    };
    private Task reading = Task.CompletedTask;
    private bool closed, fromPin;
    private Result? result;
#if CLASSIC_NATIVE
    internal Func<string,string?>? TestBarcodeCopy { get; set; }
#endif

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
        var root = new Grid { Margin = new Thickness(10), RowSpacing = 8, RowDefinitions = new("Auto,Auto,*,Auto,Auto") };
        Grid.SetRow(status, 1);
        Grid.SetRow(text, 2);
        Grid.SetRow(prompt, 3);
        Avalonia.Automation.AutomationProperties.SetName(mode,"条码识别模式");
        var buttons = new StackPanel { Spacing = 8, Children = { copy, dismiss } };
        Grid.SetRow(buttons, 4);
        copy.Classes.Add("accent");
        root.Children.Add(mode);
        root.Children.Add(status);
        root.Children.Add(text);
        root.Children.Add(prompt);
        root.Children.Add(buttons);
        Content = root;
        Opened += (_, _) => {
            if (Owner is PinWindow)
            {
                buttons.Orientation = Orientation.Horizontal;
                buttons.HorizontalAlignment = HorizontalAlignment.Right;
                ConfigurePinPrompt();
            }
            mode.SelectionChanged += (_, _) => reading = Read();
            reading = Read();
        };
        Closed += async (_, _) => { closed = true; await reading; snapshot.Dispose(); };
        dismiss.Click += (_, _) => Close();
        copy.Click += async (_, _) => {
            if (closed || !copy.IsEnabled || string.IsNullOrEmpty(text.Text)) return;
            try
            {
                string value = text.Text;
                bool copied = (await CopyAndRead(value))?.ReplaceLineEndings() == value.ReplaceLineEndings();
                if (closed) return;
                if (copied && fromPin) { Close(); return; }
                status.IsVisible = true;
                status.Text = copied ? "已复制 " + result?.BarcodeFormat + " 内容。" : "未能确认复制，请选中文字后手动复制。";
            }
            catch (Exception ex) { status.IsVisible = true; status.Text = ex.Message; }
        };
    }

    private Task<string?> CopyAndRead(string value)
    {
#if CLASSIC_NATIVE
        // A missing receiver must never fall through to the desktop clipboard.
        return Task.FromResult((TestBarcodeCopy ?? throw new IOException("Missing barcode test receiver"))(value));
#else
        return WriteClipboard();
        async Task<string?> WriteClipboard()
        {
            var clipboard = Clipboard ?? throw new IOException("剪贴板不可用。");
            await clipboard.SetTextAsync(value);
            return await clipboard.TryGetTextAsync();
        }
#endif
    }

    private void ConfigurePinPrompt()
    {
        fromPin = true;
        Title = "识别";
        Topmost = true;
        mode.IsVisible = text.IsVisible = copy.IsVisible = false;
        dismiss.IsVisible = true;
        copy.Content = "是";
    }

    private void PresentResult(Result? decoded)
    {
        result = decoded;
        text.Text = decoded?.Text ?? "";
        copy.IsEnabled = !string.IsNullOrEmpty(text.Text);
        status.Text = decoded?.BarcodeFormat.ToString() ?? (fromPin ? "未识别到二维码或条码。" : "未识别到匹配的二维码或条码");
        if (!fromPin) return;
        status.IsVisible = !copy.IsEnabled;
        text.IsVisible = prompt.IsVisible = copy.IsVisible = copy.IsEnabled;
        dismiss.Content = copy.IsEnabled ? "否" : "确定";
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
            PresentResult(decoded);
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
