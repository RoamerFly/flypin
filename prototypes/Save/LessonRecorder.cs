using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private bool openingRecorder;
#if CLASSIC_NATIVE
    internal Action<string>? TestLessonPage { get; set; }
#endif

    // Keep the same browser-only page as the original Windows app. The browser
    // asks which tab to share and where the recording should be downloaded.
    private async void OpenLessonRecorder(object? sender, RoutedEventArgs e)
    {
        if (openingRecorder || closed || capturing || !IsEnabled || CaptureDialog != null) return;
        openingRecorder = true;
        try
        {
            var directory = new DirectoryInfo(Portable.Workspace("tools"));
            if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("录课工具目录不能是链接。");
            string page = Path.Combine(directory.FullName, "recorder.html");
            string temp = page + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using var content = typeof(SaveWindow).Assembly.GetManifestResourceStream("FlyPin.Recorder.html")
                    ?? throw new IOException("缺少网页录课组件，请重新安装完整包。");
                await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    await content.CopyToAsync(output);
                File.Move(temp, page, overwrite: true);
            }
            finally { File.Delete(temp); }
            if (closed) return;
#if CLASSIC_NATIVE
            if (TestLessonPage is { } observe) { observe(page); return; }
#endif
            using var file = await StorageProvider.TryGetFileFromPathAsync(page);
            if (file == null || !await Launcher.LaunchFileAsync(file))
                throw new IOException("请用 Edge 或 Chrome 打开 " + page);
            var shortcut = OperatingSystem.IsMacOS() ? "⌘+Shift+J" : "Ctrl+Shift+J";
            Report($"请在浏览器选择要分享的标签页。结束后下载 WebM 文件，按 {shortcut} 剪辑或转成 MP4。");
        }
        catch (Exception error) { Report(error.Message); }
        finally { openingRecorder = false; }
    }
}
