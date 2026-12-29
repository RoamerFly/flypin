using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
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

        private static string RecordingSeconds(double frames) =>
            (frames / RecordingExport.Fps).ToString("0.00") + " 秒";

        private void UpdatePosition()
        {
            if (draft == null)
                time.Text = duration > 0 ? $"{Seconds(cursor.Value)} / {Seconds(duration)} 秒" : "";
            else
            {
                int frame = (int)Math.Round(cursor.Value * RecordingExport.Fps);
                time.Text = $"预览  {RecordingSeconds(frame)}    第 {frame + 1} / {draft.Frames} 帧";
            }
        }

        private string RecordingRangeLabel(double from, double to)
        {
            double first = Math.Round(from * RecordingExport.Fps), after = Math.Round(to * RecordingExport.Fps);
            return $"保留 {RecordingSeconds(first)} 至 {RecordingSeconds(after)}     导出时长 " +
                RecordingSeconds((after - first) / SelectedSpeed);
        }

        // The stopped-session ruler uses frame centres, including the last
        // displayed frame. The external file editor uses an exclusive end
        // timestamp and supports variable-rate media.
        private sealed partial class TrimTimeline
        {
            private static readonly Pen RecordingTrack = new(Brush.Parse("#34534F"), 5) { LineCap = PenLineCap.Round };
            private bool keyboardFocus;
            private double RecordingSpan => Math.Max(1, Bounds.Width - 22);
            private double RecordingX(double seconds, int offset = 0)
            {
                double frame = Math.Round(seconds * RecordingExport.Fps) + offset;
                return 11 + Math.Round(frame / Math.Max(1, owner.draft!.Frames - 1) * RecordingSpan);
            }

            internal void ConfigureRecording()
            {
                Name = "playhead";
                Margin = new(3);
                Height = 30;
                Cursor = new Cursor(StandardCursorType.Hand);
                AutomationProperties.SetName(this,"预览帧与保留范围");
                ToolTip.SetTip(this,"拖动下方把手调整保留范围。← → 逐帧，Home / End 首尾帧，PageUp / PageDown 前后一秒。");
                GotFocus += (_, e) => keyboardFocus = e.NavigationMethod == NavigationMethod.Tab;
                ActualThemeVariantChanged += (_, _) => InvalidateVisual();
            }

            private Part RecordingPart(Point point)
            {
                keyboardFocus = false;
                if (point.Y <= Bounds.Height / 2 + 2) return Part.Playhead;
                double left = RecordingX(first);
                double a = Math.Abs(point.X - left), b = Math.Abs(point.X - RecordingX(last, -1));
                if (Math.Min(a,b) > 9) return Part.Playhead;
                return a < b || a == b && point.X < left ? Part.Start : Part.End;
            }

            private void DrawRecordingRange(DrawingContext context)
            {
                var bounds = new Rect(Bounds.Size);
                context.FillRectangle(Brushes.Transparent, bounds);
                if (owner.duration <= 0 || !valid) return;
                var mint = Application.Current is { } app &&
                    app.TryGetResource("FlyPinMint", ActualThemeVariant, out var color) && color is IBrush brush
                    ? brush : selected;
                double y = Bounds.Height / 2, a = RecordingX(first), b = RecordingX(last, -1);
                context.DrawLine(RecordingTrack, new Point(11,y), new Point(11 + RecordingSpan,y));
                context.DrawLine(new Pen(mint,5) { LineCap = PenLineCap.Round }, new Point(a,y), new Point(b,y));
                context.FillRectangle(mint, new Rect(a-2,y+3,4,8));
                context.FillRectangle(mint, new Rect(b-2,y+3,4,8));
                context.DrawEllipse(Brushes.White,null,new Point(RecordingX(Value),y),6,6);
                if (IsFocused && keyboardFocus)
                    context.DrawRectangle(null,new Pen(mint,1,DashStyle.Dot),bounds.Deflate(.5));
            }
        }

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
            Width = 680; Height = 500 + RecordingOptions.BannerHeight;
            MinWidth = 565; MinHeight = 438;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ClassicCaptureFields.Apply(this);
            preview.Name = "framePreview";
            cursor.ConfigureRecording();
            startHere.Name = "setStart";
            endHere.Name = "setEnd";
            clock.Name = "clock";
            progress.Name = "progress";
            speed.Name = "speed";
            AutomationProperties.SetName(speed, "导出速度");
            speed.ItemsSource = new[] { "0.25 倍速", "0.5 倍速", "原速", "1.5 倍速", "2 倍速", "4 倍速" };
            speed.SelectedIndex = 2;
            speed.Width = 110;
            speed.Height = 36;
            speed.CornerRadius = new(8);
            speed.Bind(ComboBox.BackgroundProperty,speed.GetResourceObservable("FlyPinField"));
            speed.Bind(ComboBox.BorderBrushProperty,speed.GetResourceObservable("FlyPinEdge"));
            speed.Bind(ComboBox.ForegroundProperty,speed.GetResourceObservable("FlyPinLight"));
            startHere.Width = endHere.Width = 100;
            reset.Width = 95;
            export.Content = "导出文件…";
            export.Name = "export";
            export.Width = 130;
            dismiss.Content = "放弃录制";
            dismiss.Width = 95;
            foreach (var button in new[] { startHere, endHere, reset, export, dismiss })
            {
                button.Height = 36;
                button.CornerRadius = new(9);
                button.HorizontalContentAlignment = HorizontalAlignment.Center;
                button.Bind(Button.BackgroundProperty, button.GetResourceObservable(button == export ? "FlyPinMint" : "FlyPinPanel"));
                button.Bind(Button.ForegroundProperty, button.GetResourceObservable(button == export ? "FlyPinAccentText" : "FlyPinLight"));
                button.Bind(Button.BorderBrushProperty, button.GetResourceObservable(button == export ? "FlyPinMint" : "FlyPinEdge"));
            }
            feedback.VerticalAlignment = frameStatus.VerticalAlignment = VerticalAlignment.Center;
            feedback.MaxLines = 2;
            feedback.TextTrimming = frameStatus.TextTrimming = TextTrimming.CharacterEllipsis;
            frameStatus.MaxLines = 1;
            frameStatus.HorizontalAlignment = HorizontalAlignment.Right;
            var monitor = new Border { Child = preview, Margin = new(3) };
            monitor.Bind(Border.BackgroundProperty,monitor.GetResourceObservable("FlyPinPanel"));
            var position = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 10, Children = { time, frameStatus } };
            Grid.SetColumn(frameStatus, 1);
            var trim = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center,
                Children = { startHere, endHere, reset, speed } };
            var overlays = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16,
                Children = { clock, progress } };
            selection.VerticalAlignment = VerticalAlignment.Center;
            var tools = new Grid { RowDefinitions = new("*,28,36,46,29,30"),
                Children = { monitor, position, cursor, trim, overlays, selection } };
            for (int i = 0; i < tools.Children.Count; i++) Grid.SetRow(tools.Children[i], i);
            var footer = new Grid { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = 8, Children = { dismiss, feedback, export } };
            Grid.SetColumn(feedback, 1);
            Grid.SetColumn(export, 2);
            Content = RecordingOptions.WithBanner("剪辑录屏",
                new Grid { RowDefinitions = new("*,45"), Margin = new(12), Children = { tools, footer } });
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
#if CLASSIC_NATIVE
    internal static Func<Window,FilePickerSaveOptions,string?,Tmds.DBus.Protocol.VariantValue?,
        (string? Path,int Index)>? TestClipPicker { get; set; }
#endif
    internal static async Task<string?> Choose(Window owner, string folder, bool quick, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string title = quick ? "保存快速 MP4" : "导出录屏";
        var initialFolder = InitialFolder(folder);
        string suggested = quick ? $"FlyPin_{DateTime.Now:yyyy-MM-dd_HH-mm-ss_fff}.mp4" :
            $"录屏-{DateTime.Now:yyyyMMdd-HHmmss}";
        var formats = new List<FilePickerFileType> { new("MP4 视频") { Patterns = ["*.mp4"] } };
        if (!quick)
        {
            formats.Add(new("GIF 动图") { Patterns = ["*.gif"] });
            formats.Add(new("WebP 动图") { Patterns = ["*.webp"] });
        }
        var options = new FilePickerSaveOptions {
            Title = title, SuggestedFileName = suggested, DefaultExtension = "mp4",
            ShowOverwritePrompt = false, FileTypeChoices = formats
        };
        Tmds.DBus.Protocol.VariantValue? filters = DesktopCapture.UsesPortal
            ? FolderPortal.SaveFilters(formats) : (Tmds.DBus.Protocol.VariantValue?)null;
#if CLASSIC_NATIVE
        if (TestClipPicker is { } pick)
        {
            var (choice,index) = pick(owner,options,initialFolder,filters);
            token.ThrowIfCancellationRequested();
            string? pattern = choice == null || index < 0 ? null : filters is { } offered
                ? FolderPortal.SelectedPattern(offered,offered.GetItem(index)) : formats[index].Patterns![0];
            return Selected(choice,quick,pattern);
        }
#endif
        if (filters != null)
        {
            string? selected = null;
            var (available, path) = await FolderPortal.Choose(owner,title,initialFolder,token,suggested,filters,
                pattern=>selected=pattern);
            token.ThrowIfCancellationRequested();
            if (available) return Selected(path,quick,selected);
        }
        using var initial = initialFolder == null ? null :
            await owner.StorageProvider.TryGetFolderFromPathAsync(initialFolder);
        token.ThrowIfCancellationRequested();
        options.SuggestedStartLocation = initial;
        var result = await owner.StorageProvider.SaveFilePickerWithResultAsync(options);
        using var target = result.File;
        token.ThrowIfCancellationRequested();
        if (target == null) return null;
        string file = target.TryGetLocalPath() ?? throw new IOException("请选择本地文件。");
        return Selected(file,quick,result.SelectedFileType?.Patterns?.FirstOrDefault());
    }

    // A chooser may append its default .mp4 even after a filter change.
    // Validate the final destination, including collisions after conversion.
    private static string? Selected(string? path, bool quick, string? pattern)
    {
        if (path == null) return null;
        if (!quick && pattern is "*.gif" or "*.webp" &&
            (!Path.HasExtension(path) || Path.GetExtension(path).Equals(".mp4",StringComparison.OrdinalIgnoreCase)))
            path = Path.ChangeExtension(path,pattern[1..]);
        return Validate(path,quick);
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
