using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using FlyPin.Core;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal static readonly SwitchPreference OpenAsPins = new(ProfilePreferences.OpenAsPinsFile,
        ProfilePreferences.OpenAsPinsField, "从文件管理器打开图片时直接贴图", false);

    private static readonly string[] PinImagePatterns =
        ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp", "*.gif", "*.ico", "*.tif", "*.tiff"];

    private bool PinInputBusy => closed || pinExport || pinEditor != null || loadingImage || savingImage ||
        capturing || CaptureDialog != null || !IsEnabled;

    private async void OpenImagePins(object? sender, RoutedEventArgs e)
    {
        const int maxFiles = DesktopActivation.MaxDocuments;
        if (pastingPins || PinInputBusy) return;
        pastingPins = true;
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择要置顶的图片",
                AllowMultiple = true,
                FileTypeFilter = [new FilePickerFileType("图片") { Patterns = PinImagePatterns }]
            });
            string[] paths;
            try
            {
                if (files.Count == 0 || PinInputBusy) return;
                if (files.Count > maxFiles)
                    throw new IOException($"一次最多贴出 {maxFiles} 张图片，请分批选择。");
                paths = files.Select(file => file.TryGetLocalPath()).OfType<string>()
                    .Where(path => Path.IsPathFullyQualified(path) &&
                        DesktopActivation.IsImage(path))
                    .Distinct(FolderComparer).ToArray();
            }
            finally { foreach (var file in files) file.Dispose(); }

            await PinBatch(paths, files.Count);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (!closed) Report("打开图片贴图失败。" + error.Message); }
        finally { pastingPins = false; }
    }

    private async Task PinBatch(string[] paths, int requested)
    {
        // Check the entire selection before opening any windows, both for the
        // picker and for file-manager activation.
        var images = await Task.Run(() => CheckPinBatch(paths));
        if (closed) return;
        if (PinInputBusy) throw new IOException("当前正在处理其他操作，请稍后再贴图。");
        var unreadable = paths.Except(images,FolderComparer).FirstOrDefault();
        if (images.Length == 0) throw new IOException("没有可读取的本地图片，请重新选择。" + Path.GetFileName(unreadable));
        await ExpandImages(images);
        if (!closed && requested > images.Length)
            Report($"{Message.Text} 另跳过 {requested - images.Length} 个重复或不可用的文件。" +
                (unreadable == null ? "" : "首个不可读文件为 " + Path.GetFileName(unreadable)));
    }

    private static string[] CheckPinBatch(string[] paths)
    {
        long pixels = 0, gifBytes = 0;
        var images = new List<string>(paths.Length);
        foreach (var path in paths)
        {
            try
            {
                using var input = File.OpenRead(path);
                int width, height;
                if (Path.GetExtension(path).ToLowerInvariant() is ".tif" or ".tiff")
                    (width, height) = RasterEncoder.ReadTiffHeader(input);
                else
                {
                    long bytes = input.Length;
                    using var codec = SKCodec.Create(input);
                    if (codec == null) continue;
                    width = codec.Info.Width;
                    height = codec.Info.Height;
                    if (codec.EncodedFormat == SKEncodedImageFormat.Gif) gifBytes += bytes;
                }
                DesktopCapture.CheckImageSize(width, height);
                pixels += (long)width * height;
                images.Add(path);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { continue; }
            if (pixels > FrameLimits.MaxPixels || gifBytes > 64L * 1024 * 1024)
                throw new IOException("每批图片合计最多 3200 万像素，GIF 文件合计最多 64 MiB。请分批选择。");
        }
        return images.ToArray();
    }
}
