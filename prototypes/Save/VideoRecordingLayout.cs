using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task<string?> EditStoppedRecording(RecordingDraft recording)
    {
        if (closed || editingVideo) throw new IOException("无法打开剪辑窗口，录屏已保留。");
        editingVideo = true;
        try
        {
            string tool = Path.Combine(AppContext.BaseDirectory, "env", "bin",
                OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg");
            var dialog = new VideoExportDialog(tool, recording.Suggested, recording);
            try { await ShowSettingsDialog(dialog, this); }
            finally { await dialog.ReleasePreview(); }
            if (dialog.LastExport == null && !dialog.Discarded)
                throw new IOException("剪辑意外结束，可从保存目录恢复片段。");
            return dialog.LastExport;
        }
        finally { editingVideo = false; }
    }

    private sealed partial class VideoExportDialog
    {
        private static readonly double[] ClassicSpeeds = [.25, .5, 1, 1.5, 2, 4];
        private readonly RecordingDraft? draft;
        private double SelectedSpeed => (draft == null ? Speeds : ClassicSpeeds)[Math.Max(0, speed.SelectedIndex)];
        private bool confirming;
        internal bool Discarded { get; private set; }

        private async void ConfirmDiscard()
        {
            confirming = true;
            try
            {
                // A Close initiated by Esc or Alt+F4 must unwind before the
                // confirmation is opened or its result is applied.
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                if (IsVisible && await RecordingRetake.Confirm(this, "剪辑录屏", "放弃此次录制？", "放弃录制"))
                {
                    Discarded = true;
                    Close(false);
                }
            }
            catch (Exception error) { feedback.Text = error.Message; }
            finally { confirming = false; }
        }

        private Grid RecordingLayout()
        {
            Title = "剪辑录屏";
            Width = 680; Height = 500;
            MinWidth = 565; MinHeight = 438;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            cursor.Height = 36;
            cursor.Name = "playhead";
            speed.Name = "speed";
            speed.ItemsSource = new[] { "0.25 倍速", "0.5 倍速", "原速", "1.5 倍速", "2 倍速", "4 倍速" };
            speed.SelectedIndex = 2;
            speed.Width = 115;
            speed.Height = 36;
            startHere.Width = endHere.Width = 100;
            reset.Width = 95;
            export.Content = "导出文件…";
            export.Name = "export";
            export.Classes.Add("accent");
            export.Width = 130;
            dismiss.Content = "放弃录制";
            dismiss.Width = 100;
            feedback.VerticalAlignment = frameStatus.VerticalAlignment = VerticalAlignment.Center;
            feedback.MaxLines = 2;
            feedback.TextTrimming = frameStatus.TextTrimming = TextTrimming.CharacterEllipsis;
            frameStatus.MaxLines = 1;
            frameStatus.HorizontalAlignment = HorizontalAlignment.Right;
            var monitor = new Border { Child = preview, Background = Brush.Parse("#102E30") };
            var position = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 10, Children = { time, frameStatus } };
            Grid.SetColumn(frameStatus, 1);
            var trim = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center,
                Children = { startHere, endHere, reset, speed } };
            var overlays = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16,
                Children = { clock, progress } };
            selection.VerticalAlignment = VerticalAlignment.Center;
            var tools = new Grid { RowDefinitions = new("*,28,36,46,32,30"),
                Children = { monitor, position, cursor, trim, overlays, selection } };
            for (int i = 0; i < tools.Children.Count; i++) Grid.SetRow(tools.Children[i], i);
            var footer = new Grid { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = 8, Children = { dismiss, feedback, export } };
            Grid.SetColumn(feedback, 1);
            Grid.SetColumn(export, 2);
            Content = new Grid { RowDefinitions = new("*,45"), Margin = new(12), Children = { tools, footer } };
            Grid.SetRow(footer, 1);
            return tools;
        }
    }
}

internal static class RecordingDestination
{
    // The fast encoder needs to create a session next to this exact file.
    // Check the new choice only after Save As, without touching the output.
    internal static void CheckQuickFolder(string path)
    {
        string folder = Path.GetDirectoryName(path) ?? throw new IOException("请选择可用的本地文件夹。");
        try
        {
            string scratch = Path.Combine(folder,".flypin-write-" + Guid.NewGuid().ToString("N"));
            using var probe = new FileStream(scratch,FileMode.CreateNew,FileAccess.Write,
                FileShare.None,4096,FileOptions.DeleteOnClose);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or NotSupportedException)
        {
            throw new IOException("所选目录不可写，请重新选择快速 MP4 的保存位置。",ex);
        }
    }
    internal static string? InitialFolder(string folder) =>
        Path.IsPathFullyQualified(folder) && Directory.Exists(folder) ? folder : null;
    internal static async Task<string?> Choose(Window owner, string folder, bool quick, CancellationToken token)
    {
        string title = quick ? "保存快速 MP4" : "导出录屏";
        var initialFolder = InitialFolder(folder);
        string suggested = $"FlyPin_{DateTime.Now:yyyy-MM-dd_HH-mm-ss_fff}.mp4";
        if (DesktopCapture.UsesPortal)
        {
            var (available, path) = await FolderPortal.Choose(owner, title, initialFolder, token, suggested);
            if (available) return Validate(path, quick);
            token.ThrowIfCancellationRequested();
        }
        using var initial = initialFolder == null ? null :
            await owner.StorageProvider.TryGetFolderFromPathAsync(initialFolder);
        token.ThrowIfCancellationRequested();
        var formats = new List<FilePickerFileType> { new("MP4 视频") { Patterns = ["*.mp4"] } };
        if (!quick)
        {
            formats.Add(new("GIF 动图") { Patterns = ["*.gif"] });
            formats.Add(new("动态 WebP") { Patterns = ["*.webp"] });
        }
        var result = await owner.StorageProvider.SaveFilePickerWithResultAsync(new FilePickerSaveOptions {
            Title = title, SuggestedFileName = suggested, SuggestedStartLocation = initial, DefaultExtension = "mp4",
            ShowOverwritePrompt = false, FileTypeChoices = formats
        });
        using var target = result.File;
        if (target == null) return null;
        string file = target.TryGetLocalPath() ?? throw new IOException("请选择本地文件。");
        if (!quick && result.SelectedFileType?.Patterns?.FirstOrDefault() is "*.gif" or "*.webp" &&
            (!Path.HasExtension(file) || Path.GetExtension(file).Equals(".mp4",StringComparison.OrdinalIgnoreCase)))
            file = Path.ChangeExtension(file,result.SelectedFileType.Patterns[0][1..]);
        return Validate(file, quick);
    }

    internal static string? Validate(string? path, bool quick)
    {
        if (path == null) return null;
        if (!Path.HasExtension(path)) path += ".mp4";
        if (!Path.IsPathFullyQualified(path) || !Directory.Exists(Path.GetDirectoryName(path)))
            throw new IOException("请选择可用的本地文件夹。");
        string extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension != ".mp4" && (quick || extension is not (".gif" or ".webp")))
            throw new IOException(quick ? "快速录制请选择 MP4 文件。" : "请选择 MP4、GIF 或 WebP 文件。");
        if (Path.Exists(path) || new FileInfo(path).LinkTarget != null)
            throw new IOException("同名文件已存在，请更换文件名。");
        return path;
    }
}
