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

#if CLASSIC_NATIVE
    internal Func<FilePickerOpenOptions,string[]>? TestPinSelection { get; set; }
#endif
    private async void OpenImagePins(object? sender, RoutedEventArgs e)
    {
        const int maxFiles = DesktopActivation.MaxDocuments;
        if (pastingPins || PinInputBusy) return;
        pastingPins = true;
        try
        {
            var options = new FilePickerOpenOptions
            {
                Title = "选择要置顶的图片",
                AllowMultiple = true,
                FileTypeFilter = [new FilePickerFileType("图片") { Patterns = PinImagePatterns }]
            };
            string?[] selected;
#if CLASSIC_NATIVE
            if (TestPinSelection is { } pick) selected = pick(options);
            else
#endif
            {
                var files = await StorageProvider.OpenFilePickerAsync(options);
                try { selected = files.Select(file => file.TryGetLocalPath()).ToArray(); }
                finally { foreach (var file in files) file.Dispose(); }
            }
            if (selected.Length == 0 || PinInputBusy) return;
            if (selected.Length > maxFiles)
                throw new IOException($"一次最多贴出 {maxFiles} 张图片，请分批选择。");
            var paths = selected.OfType<string>().Where(path => Path.IsPathFullyQualified(path) &&
                DesktopActivation.IsImage(path)).Distinct(FolderComparer).ToArray();
            await PinBatch(paths,selected.Length,notify:true);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (!closed) await ShowDesktopNotice("打开图片贴图失败。" + error.Message,"图片贴图"); }
        finally { pastingPins = false; }
    }

    private async Task PinBatch(string[] paths, int requested, bool notify = false, bool handoff = false)
    {
        // Check the entire selection before opening any windows, both for the
        // picker and for file-manager activation.
        var images = await Task.Run(() => CheckPinBatch(paths));
        if (closed) return;
        if (PinInputBusy) throw new IOException("当前正在处理其他操作，请稍后再贴图。");
        var unreadable = paths.Except(images,FolderComparer).FirstOrDefault();
        if (images.Length == 0) throw new IOException(handoff && requested == 1 ? "无法打开这张图片。" :
            "没有可读取的本地图片，请重新选择。" + Path.GetFileName(unreadable));
        var (added,failure) = await ExpandImages(images);
        if (closed || requested == added) return;
        if (handoff && requested == 1 && added == 0) throw new IOException("无法打开这张图片。");
        string message = $"已置顶 {added} 张图片。";
        if (paths.Length > added)
            message += $"\n有 {paths.Length-added} 个文件无法读取。\n" + (failure ?? Path.GetFileName(unreadable));
        if (requested > paths.Length) message += $"\n另跳过 {requested-paths.Length} 个重复或不可用的文件。";
        // A tray-initiated selection can finish while the workbench and its
        // status label are hidden. Report the failed file without showing it.
        if (notify) await ShowDesktopNotice(message,"图片贴图");
        else Report(message);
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
                    (width, height) = new TiffImport(input).Dimensions;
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
