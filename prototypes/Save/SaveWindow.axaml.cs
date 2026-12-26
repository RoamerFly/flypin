using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using SkiaSharp;
using System.Diagnostics;

namespace FlyPin.Desktop;

public partial class SaveWindow : Window
{
    private static readonly string[] Extensions = [".png", ".jpg"];
    private readonly ImageSaveHistory history = ImageSaveHistory.Load();
    private SKBitmap? source;
    private Bitmap? preview;
    private int rotation;
    private bool adjusting;

    public SaveWindow()
    {
        InitializeComponent();
        Folder.Text = Directory.Exists(history.LastFolder) ? history.LastFolder :
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        Stem.Text = "FlyPin_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
        Format.ItemsSource = new[] { "PNG", "JPEG" };
        Format.SelectedIndex = Math.Max(0, Array.IndexOf(Extensions, history.LastFormat));
        Recent.ItemsSource = history.Recent.ToArray();
        Folder.TextChanged += (_, _) => ToolTip.SetTip(Folder, Folder.Text);
        Format.SelectionChanged += (_, _) => UpdatePreview();
        PixelsWide.ValueChanged += (_, _) => SizeChangedByUser(true);
        PixelsHigh.ValueChanged += (_, _) => SizeChangedByUser(false);
        Closed += (_, _) => { preview?.Dispose(); source?.Dispose(); };
    }

    internal void Report(string message)
    {
        Message.Foreground = Avalonia.Media.Brush.Parse(message.StartsWith("已保存") ? "#007563" : "#8E3927");
        Message.Text = message;
    }

    private async void ChooseImage(object? sender, RoutedEventArgs e)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions {
                Title = "打开图片", FileTypeFilter = [new FilePickerFileType("图片") { Patterns = ["*.png","*.jpg","*.jpeg","*.webp","*.bmp"] }]
            });
            if (files.FirstOrDefault()?.TryGetLocalPath() is string path) LoadImage(path);
        }
        catch (Exception ex) { Report(ex.Message); }
    }

    private async void ChooseFolder(object? sender, RoutedEventArgs e)
    {
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions {
                Title = "选择保存目录"
            });
            if (folders.FirstOrDefault()?.TryGetLocalPath() is string path) Folder.Text = path;
        }
        catch (Exception ex) { Report(ex.Message); }
    }

    private void SelectRecent(object? sender, SelectionChangedEventArgs e)
    {
        if (Recent.SelectedItem is string path) Folder.Text = path;
    }

    internal void LoadImage(string path)
    {
        using var file = File.OpenRead(path);
        using var codec = SKCodec.Create(file) ?? throw new IOException("无法读取图片");
        CheckSize(codec.Info.Width, codec.Info.Height);
        var bitmap = SKBitmap.Decode(codec) ?? throw new IOException("图片解码失败");
        source?.Dispose();
        source = bitmap;
        Info.Text = $"原图   {source.Width} × {source.Height} px";
        Hint.IsVisible = false;
        rotation = 0;
        SetSize(source.Width, source.Height);
    }

    private int OriginalWidth => rotation % 2 == 0 ? source!.Width : source!.Height;
    private int OriginalHeight => rotation % 2 == 0 ? source!.Height : source!.Width;

    private static void CheckSize(int width, int height)
    {
        if (width < 1 || height < 1 || Math.Max(width, height) > 32768 || (long)width * height > 32000000)
            throw new ArgumentException("请将尺寸控制在 3200 万像素以内，单边不超过 32768 像素。");
    }

    private void SizeChangedByUser(bool byWidth)
    {
        if (adjusting || source == null) return;
        if (Locked.IsChecked == true && PixelsWide.Value.HasValue && PixelsHigh.Value.HasValue)
        {
            int w = (int)PixelsWide.Value, h = (int)PixelsHigh.Value;
            if (byWidth) h = Math.Max(1, (int)Math.Round(w * (double)OriginalHeight / OriginalWidth));
            else w = Math.Max(1, (int)Math.Round(h * (double)OriginalWidth / OriginalHeight));
            if (Math.Max(w,h) > 32768) { Save.IsEnabled = false; Report("等比尺寸超出范围"); return; }
            SetSize(w, h);
        }
        else UpdatePreview();
    }

    private void SetSize(int w, int h)
    {
        adjusting = true;
        try { PixelsWide.Value = w; PixelsHigh.Value = h; }
        finally { adjusting = false; }
        UpdatePreview();
    }

    private void HalfSize(object? sender, RoutedEventArgs e)
    {
        if (source != null) SetSize(Math.Max(1, OriginalWidth/2), Math.Max(1, OriginalHeight/2));
    }

    private void ResetSize(object? sender, RoutedEventArgs e)
    {
        if (source == null) return;
        rotation = 0;
        SetSize(OriginalWidth, OriginalHeight);
    }

    private void Rotate(object? sender, RoutedEventArgs e)
    {
        if (source == null) return;
        rotation = (rotation + 1) % 4;
        SetSize((int)(PixelsHigh.Value ?? OriginalWidth), (int)(PixelsWide.Value ?? OriginalHeight));
    }

    private byte[]? encoded;

    private void UpdatePreview()
    {
        Save.IsEnabled = false;
        encoded = null;
        Estimate.Text = "";
        if (source == null || PixelsWide.Value == null || PixelsHigh.Value == null) return;
        try
        {
            int width = (int)PixelsWide.Value, height = (int)PixelsHigh.Value;
            CheckSize(width, height);
            bool jpeg = Format.SelectedIndex == 1;
            using var bitmap = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var canvas = new SKCanvas(bitmap);
            canvas.Clear(jpeg ? SKColors.White : SKColors.Transparent);
            canvas.Translate(width/2f, height/2f);
            canvas.RotateDegrees(rotation * 90);
            float w = (rotation % 2 == 0 ? width : height) / 2f;
            float h = (rotation % 2 == 0 ? height : width) / 2f;
            using var original = SKImage.FromBitmap(source);
            canvas.DrawImage(original, new SKRect(-w, -h, w, h), new SKSamplingOptions(SKCubicResampler.Mitchell));
            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(jpeg ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Png, 92);
            var bytes = data.ToArray();
            using var stream = new MemoryStream(bytes);
            var next = new Bitmap(stream);
            Preview.Source = next;
            preview?.Dispose();
            preview = next;
            encoded = bytes;
            Estimate.Text = $"输出   {width} × {height} px     {bytes.Length / 1024.0:F1} KB";
            Report("");
            Save.IsEnabled = true;
        }
        catch (Exception ex) { Report(ex.Message); }
    }

    private string WriteImage()
    {
        if (!Save.IsEnabled || encoded == null) throw new InvalidOperationException("请先检查图片尺寸。");
        var folder = (Folder.Text ?? "").Trim();
        if (!Directory.Exists(folder) || !Path.IsPathFullyQualified(folder))
            throw new IOException("请选择可用的完整目录。");
        string name = (Stem.Text ?? "").Trim();
        if (name.Length == 0 || name.EndsWith('.') || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            name.Contains('/') || name.Contains('\\'))
            throw new IOException("文件名无效。");
        var extension = Extensions[Format.SelectedIndex];
        if (Extensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase))
            name = Path.GetFileNameWithoutExtension(name);
        if (string.IsNullOrWhiteSpace(name)) throw new IOException("请填写文件名。");
        string path = Path.Combine(folder, name + extension);
        if (File.Exists(path)) throw new IOException("同名文件已存在，请修改文件名。");
        string temp = Path.Combine(folder, $".flypin-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(temp, encoded);
            File.Move(temp, path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        try
        {
            history.Remember(folder, extension);
            Recent.ItemsSource = history.Recent.ToArray();
            Report("已保存   " + Path.GetFileName(path));
        }
        catch (Exception) { Report("图片已保存，目录记录写入失败。"); }
        return path;
    }

    private void SaveImage(object? sender, RoutedEventArgs e)
    {
        try { WriteImage(); }
        catch (Exception ex) { Report(ex.Message); }
    }

    internal void Verify(string output, long opened)
    {
        var folder = Directory.CreateDirectory(Path.Combine(output, "导出 目录")).FullName;
        Folder.Text = folder;
        Stem.Text = "测试图片";
        Format.SelectedIndex = 0;
        HalfSize(null, new RoutedEventArgs());
        Rotate(null, new RoutedEventArgs());
        var path = WriteImage();
        using var png = SKBitmap.Decode(path);
        if (png.Width != source!.Height / 2 || png.Height != source.Width / 2)
            throw new IOException("Incorrect transformed dimensions");
        try { WriteImage(); throw new Exception("Collision not rejected"); }
        catch (IOException e) when (e.Message.Contains("同名")) { }
        if (!File.ReadAllBytes(path).SequenceEqual(encoded!)) throw new Exception("Existing file changed");
        Format.SelectedIndex = 1;
        using var jpeg = SKBitmap.Decode(WriteImage());
        if (jpeg.Width != png.Width || jpeg.Height != png.Height) throw new IOException("JPEG size");
        var restored = ImageSaveHistory.Load();
        if (restored.LastFolder != folder || restored.LastFormat != ".jpg" || restored.Recent.Count != 1)
            throw new Exception("Save history did not persist");
        using var shot = new RenderTargetBitmap(new PixelSize((int)Bounds.Width, (int)Bounds.Height));
        shot.Render(this);
        shot.Save(Path.Combine(output, "window.png"), new PngBitmapEncoderOptions());
        using var process = Process.GetCurrentProcess();
        File.WriteAllText(Path.Combine(output, "result.txt"),
            $"PASS {png.Width}x{png.Height} PNG JPEG history collision opened_ms={opened} peak_bytes={process.PeakWorkingSet64}");
    }
}
