using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using FlyPin.Core;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private bool editingVideo;

    internal async Task EditVideoAsync(string? input = null)
    {
        if (closed || editingVideo || pinExport || !IsEnabled || CaptureDialog != null ||
            OwnedWindows.Any(w => w.IsVisible)) return;
        editingVideo = true;
        try
        {
            string ffmpeg = Path.Combine(AppContext.BaseDirectory, "env", "bin",
                OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg");
            if (!File.Exists(ffmpeg)) throw new IOException("未找到 FFmpeg，请在设置中检查录屏组件。");
            if (string.IsNullOrWhiteSpace(input)) input = await PickRecording(this);
            if (input == null || closed) return;
            var dialog = new VideoExportDialog(ffmpeg, Path.GetFullPath(input));
            try { await ShowSettingsDialog(dialog, this); }
            finally { await dialog.ReleasePreview(); }
            if (!closed && dialog.LastExport != null) Report("已保存   " + Path.GetFileName(dialog.LastExport));
        }
        catch (Exception error) { if (!closed) Report(error.Message); }
        finally { editingVideo = false; }
    }

    private static async Task<string?> PickRecording(Window owner)
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions {
            Title = "选择录屏文件", AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("MP4 或网页录课 WebM") { Patterns = ["*.mp4", "*.webm"], MimeTypes = ["video/mp4", "video/webm"] }]
        });
        using var file = files.FirstOrDefault();
        if (file == null) return null;
        string? path = file.TryGetLocalPath();
        if (path == null || !Path.IsPathFullyQualified(path) ||
            Path.GetExtension(path).ToLowerInvariant() is not (".mp4" or ".webm"))
            throw new IOException("请选择本地 MP4 或 WebM 视频。");
        return path;
    }

    private sealed partial class VideoExportDialog : Window
    {
        private readonly string ffmpeg;
        private string path;
        private static readonly double[] Speeds = [.25, .5, .75, 1, 1.25, 1.5, 1.75, 2, 2.5, 3, 3.5, 4];
        private static readonly string[] Extensions = ["mp4", "gif", "webp"];
        private readonly TextBlock name = new() { TextTrimming = TextTrimming.CharacterEllipsis,
            FontSize = 16, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        private readonly Image preview = new() { Stretch = Stretch.Uniform };
        private double? frameRate;
        private VideoFrameTimes? frameTimes;
        private double Frame => 1d / (frameRate ?? RecordingExport.Fps);
        private readonly TrimTimeline cursor;
        private readonly TextBlock time = new() { VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock selection = new() { TextWrapping = TextWrapping.Wrap };
        private readonly Button startHere = new() { Content = "设为起点" };
        private readonly Button endHere = new() { Content = "设为终点" };
        private readonly Button reset = new() { Content = "完整片段" };
        private readonly TextBox start = new() { Text = "0", MaxLength = 16 };
        private readonly TextBox end = new() { PlaceholderText = "到结尾", MaxLength = 16 };
        private readonly TextBox width = new() { PlaceholderText = "原始宽度", MaxLength = 4 };
        private readonly ComboBox format = new() { ItemsSource = new[] { "MP4 视频", "GIF 动图", "动态 WebP" },
            SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        private readonly ComboBox speed = new() { ItemsSource = Speeds.Select(s => $"{s:0.##} ×").ToArray(),
            SelectedIndex = Array.IndexOf(Speeds, 1d), HorizontalAlignment = HorizontalAlignment.Stretch };
        private readonly CheckBox audio = new() { Content = "保留原声", IsChecked = true };
        private readonly CheckBox hardware = new() { Content = "优先使用硬件编码" };
        private readonly CheckBox clock = new() { Content = "显示计时" };
        private readonly CheckBox progress = new() { Content = "显示进度条" };
        private readonly TextBlock silent = new() { Text = "动图不含音频。", IsVisible = false };
        private readonly TextBlock feedback = new() { TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock frameStatus = new() { TextWrapping = TextWrapping.Wrap };
        private readonly Button dismiss = new() { Content = "关闭", IsCancel = true };
        private readonly Button export = new() { Content = "导出为…", IsDefault = true };
        private readonly Grid workspace;
        private readonly SemaphoreSlim previewSlot = new(1, 1);
        private CancellationTokenSource? seek, exporting;
        private Bitmap? shown;
        private Task pending = Task.CompletedTask;
        private double duration;
        internal string? LastExport { get; private set; }

        internal VideoExportDialog(string ffmpeg, string input, RecordingDraft? recording = null)
        {
            this.ffmpeg = ffmpeg;
            path = input;
            draft = recording;
            cursor = new TrimTimeline(this);
            Title = "录屏剪辑与导出";
            Width = 940;
            Height = 640;
            MinWidth = 680;
            MinHeight = 440;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            var replace = new Button { Content = "更换视频…" };
            var retry = new Button { Content = "刷新预览" };
            if (draft != null)
                workspace = RecordingLayout();
            else
            {
                var header = new Grid { ColumnDefinitions = new("*,Auto,Auto"), ColumnSpacing = 10,
                    Children = { name, retry, replace } };
                Grid.SetColumn(retry, 1);
                Grid.SetColumn(replace, 2);
                var monitor = new Border { Child = preview, Background = Brush.Parse("#15201F"),
                    CornerRadius = new(8), Padding = new(6) };
                var markers = new Grid { ColumnDefinitions = new("*,Auto,Auto,Auto"), ColumnSpacing = 6,
                    Children = { time, startHere, endHere, reset } };
                Grid.SetColumn(startHere, 1);
                Grid.SetColumn(endHere, 2);
                Grid.SetColumn(reset, 3);
                time.TextWrapping = TextWrapping.Wrap;
                var player = new Grid { RowDefinitions = new("*,Auto,Auto,Auto,Auto"), RowSpacing = 6,
                    Children = { monitor, cursor, markers, selection, frameStatus } };
                Grid.SetRow(cursor, 1);
                Grid.SetRow(markers, 2);
                Grid.SetRow(selection, 3);
                Grid.SetRow(frameStatus, 4);
                static StackPanel Field(string caption, Control control) => new() {
                    Spacing = 5, Children = { new TextBlock { Text = caption }, control }
                };
                var last = Field("终点（秒）", end);
                ToolTip.SetTip(end, "手填终点为停止时间，不包含该时刻。点“设为终点”可以保留预览中的这一帧。");
                ToolTip.SetTip(endHere, "保留当前预览帧，在该帧结束后停止。");
                var times = new Grid { ColumnDefinitions = new("*,*"), ColumnSpacing = 8,
                    Children = { Field("起点（秒）", start), last } };
                Grid.SetColumn(last, 1);
                var extras = new WrapPanel { Children = { clock, progress } };
                clock.Margin = new Thickness(0, 0, 12, 0);
                var options = new ScrollViewer { Content = new StackPanel { Spacing = 10, Children = {
                    times, Field("播放速度", speed), Field("输出宽度（像素）", width),
                    Field("文件格式", format), extras, audio, hardware, silent
                } } };
                var body = new Grid { ColumnDefinitions = new("*,244"), ColumnSpacing = 18, Children = { player, options } };
                Grid.SetColumn(options, 1);
                workspace = new Grid { RowDefinitions = new("Auto,*"), RowSpacing = 12, Children = { header, body } };
                Grid.SetRow(body, 1);
                export.Classes.Add("accent");
                var footer = new Grid { ColumnDefinitions = new("*,Auto,Auto"), ColumnSpacing = 10,
                    Children = { feedback, dismiss, export } };
                Grid.SetColumn(dismiss, 1);
                Grid.SetColumn(export, 2);
                Content = new Grid { Margin = new(18), RowDefinitions = new("*,Auto"), RowSpacing = 14,
                    Children = { workspace, footer } };
                Grid.SetRow(footer, 1);
            }

            Opened += (_, _) => LoadVideo(path);
            replace.Click += async (_, _) =>
            {
                try
                {
                    if (await PickRecording(this) is string next && IsVisible) LoadVideo(next);
                }
                catch (Exception error) { feedback.Text = error.Message; }
            };
            retry.Click += (_, _) => RequestFrame(false);
            void ChangeRange()
            {
                UpdateRange();
                if (draft != null && (clock.IsChecked == true || progress.IsChecked == true)) RequestFrame(true);
            }
            start.TextChanging += (_, _) => ChangeRange();
            end.TextChanging += (_, _) => ChangeRange();
            speed.SelectionChanged += (_, _) => ChangeRange();
            if (draft != null)
            {
                clock.IsCheckedChanged += (_, _) => RequestFrame(true);
                progress.IsCheckedChanged += (_, _) => RequestFrame(true);
            }
            startHere.Click += (_, _) => cursor.SetEdge(true);
            endHere.Click += (_, _) => cursor.SetEdge(false);
            reset.Click += (_, _) =>
            {
                start.Text = "0";
                end.Text = "";
                cursor.SelectPlayhead();
            };
            format.SelectionChanged += (_, _) =>
            {
                audio.IsVisible = hardware.IsVisible = format.SelectedIndex == 0;
                silent.IsVisible = format.SelectedIndex != 0;
            };
            export.Click += async (_, _) => await Export();
            dismiss.Click += (_, _) => { if (exporting != null) CancelExport(); else Close(false); };
            Closing += (_, e) =>
            {
                if (exporting != null) { e.Cancel = true; CancelExport(); }
                else if (draft != null && LastExport == null && !Discarded)
                {
                    e.Cancel = true;
                    if (!confirming) ConfirmDiscard();
                }
            };
            Closed += (_, _) => seek?.Cancel();
        }

        private void LoadVideo(string input)
        {
            path = input;
            name.Text = Path.GetFileName(path);
            ToolTip.SetTip(name, path);
            duration = 0;
            frameRate = null;
            frameTimes = null;
            cursor.Reset();
            cursor.IsEnabled = startHere.IsEnabled = endHere.IsEnabled = false;
            start.Text = "0";
            end.Text = "";
            preview.Source = null;
            shown?.Dispose();
            shown = null;
            if (draft != null)
            {
                feedback.Text = "";
                SetTiming(draft.Duration, RecordingExport.Fps, null);
                cursor.SelectPlayhead();
            }
            else feedback.Text = "拖动下方两端调整浅绿色保留区间，也可输入秒数。原视频会保留。";
            RequestFrame(false);
        }

        private static string Seconds(double seconds) => seconds.ToString("0.###", CultureInfo.InvariantCulture);

        private void UpdateRange()
        {
            if (duration <= 0) { selection.Text = ""; return; }
            double to = duration;
            bool valid = TrySeconds(start.Text, out double from) &&
                (string.IsNullOrWhiteSpace(end.Text) || TrySeconds(end.Text, out to)) &&
                from < duration && to > from && to <= duration + .0005;
            cursor.SetRange(valid ? from : 0, valid ? Math.Min(to, duration) : duration, valid);
            selection.Text = valid && draft != null
                ? RecordingRangeLabel(from,to)
                : valid
                ? $"保留 {Seconds(from)} 至 {Seconds(to)} 秒    ·    导出约 {Seconds((to - from) / SelectedSpeed)} 秒"
                : "请调整起止时间，或点“完整片段”重新选择。";
        }

        private sealed partial class TrimTimeline : Control
        {
            private enum Part { Playhead, Start, End }
            private const double MarginX = 14;
            private readonly VideoExportDialog owner;
            private readonly IBrush track = Brush.Parse("#95A4A5");
            private readonly IBrush selected = Brush.Parse("#A1E7CD");
            private readonly IBrush grip = Brush.Parse("#14795E");
            private readonly IBrush focus = Brush.Parse("#1063B8");
            private Part active;
            private IPointer? drag;
            private double offset, first, last;
            private bool valid;
            internal double Value { get; private set; }
            private double Span => Math.Max(1, Bounds.Width - 2 * MarginX);
            private double X(double seconds) => MarginX + Span * seconds / owner.duration;

            internal TrimTimeline(VideoExportDialog owner)
            {
                this.owner = owner;
                Height = 52;
                Focusable = true;
                Cursor = new Cursor(StandardCursorType.SizeWestEast);
                GotFocus += (_, _) => InvalidateVisual();
                LostFocus += (_, _) => InvalidateVisual();
                ToolTip.SetTip(this, "上方预览，下方调整保留区间。← → 按帧微调，Home / End 跳至首帧或末帧。");
            }

            internal void Reset()
            {
                active = Part.Playhead;
                Value = owner.frameTimes?.At(0) ?? 0;
                first = last = 0;
                valid = false;
                owner.selection.Text = "";
                InvalidateVisual();
            }

            internal void SetRange(double from, double to, bool isValid)
            {
                first = from;
                last = to;
                valid = isValid;
                InvalidateVisual();
            }

            internal void SelectPlayhead()
            {
                active = Part.Playhead;
                Focus();
                InvalidateVisual();
            }

            internal void SetEdge(bool isStart)
            {
                active = isStart ? Part.Start : Part.End;
                Focus();
                Seek(Value, mark: true);
            }

            private void Seek(double seconds, bool mark = false, int move = 0)
            {
                double total = owner.duration;
                if (total <= 0) return;
                double step = owner.Frame;
                var times = owner.frameTimes;
                double Boundary(double value) => times?.Nearest(value) ?? Math.Round(value / step);
                double Time(double i) => times?.At((int)i) ?? i * step;
                // Walk presentation-order indices, not seconds. A boundary can
                // point to EOF for trimming, but a preview always needs a frame.
                double count = times?.Count ?? Math.Max(1, Math.Round(total / step));
                double index = Math.Clamp(Boundary(seconds) + move, 0, count - 1);
                if (!mark && valid)
                {
                    // Grips stop at one another. The explicit mark buttons
                    // instead move the opposite grip to keep the chosen frame.
                    if (active == Part.Start)
                        index = Math.Min(index, Math.Max(0, Boundary(last) - 1));
                    if (active == Part.End)
                        index = Math.Max(index, Math.Min(count - 1, Boundary(first)));
                }
                double at = Time(index);
                if (active != Part.Playhead)
                {
                    // The displayed frame is inclusive. Exports and typed
                    // timestamps use the first instant *after* the selection.
                    double after = index == count - 1 ? total : Time(index + 1);
                    static string Stamp(double value) => value.ToString("0.########", CultureInfo.InvariantCulture);
                    if (active == Part.Start)
                    {
                        if (!valid) owner.end.Text = "";
                        else if (last < after - 0.000001) owner.end.Text = Stamp(after);
                        owner.start.Text = Stamp(at);
                    }
                    else
                    {
                        if (!valid) owner.start.Text = "0";
                        else if (first > at + 0.000001) owner.start.Text = Stamp(at);
                        owner.end.Text = Stamp(after);
                    }
                }
                bool changed = Value != at;
                Value = at;
                InvalidateVisual();
                if (changed) owner.RequestFrame(true);
            }

            private void DragTo(double x)
            {
                if (owner.draft is { } recording)
                {
                    double fraction = Math.Clamp((x - 11) / RecordingSpan, 0, 1);
                    Seek(Math.Round(fraction * (recording.Frames - 1)) / RecordingExport.Fps);
                    return;
                }
                double seconds = (x - offset - MarginX) / Span * owner.duration;
                Seek(seconds, move: active == Part.End ? -1 : 0);
            }

            public override void Render(DrawingContext context)
            {
                if (owner.draft != null) { DrawRecordingRange(context); return; }
                context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
                context.DrawRectangle(track, null, new Rect(MarginX, 10, Span, 16), 4, 4);
                if (owner.duration <= 0) return;
                double left = X(first), right = X(last), current = X(Value);
                if (valid)
                    context.DrawRectangle(selected, null, new Rect(left, 10, Math.Max(1, right - left), 16), 3, 3);
                for (int tick = 1; tick < 10; tick++)
                {
                    double x = MarginX + Span * tick / 10;
                    context.DrawLine(new Pen(Brushes.White), new Point(x, 11), new Point(x, 15));
                }
                void Handle(double x, bool start)
                {
                    var brush = IsFocused && active == (start ? Part.Start : Part.End) ? focus : grip;
                    context.DrawLine(new Pen(brush, 2), new Point(x, 10), new Point(x, 37));
                    double center = x + (start ? -6 : 6);
                    context.DrawRectangle(brush, null, new Rect(center - 6, 29, 12, 20), 3, 3);
                    context.DrawLine(new Pen(Brushes.White, 2), new Point(center, 34), new Point(center, 44));
                }
                Handle(left, true);
                Handle(right, false);
                context.DrawLine(new Pen(Brushes.White, 4), new Point(current, 6), new Point(current, 28));
                context.DrawLine(new Pen(focus, 2), new Point(current, 6), new Point(current, 28));
                double radius = IsFocused && active == Part.Playhead ? 6 : 4;
                context.DrawEllipse(focus, null, new Point(current, 6), radius, radius);
            }

            protected override void OnPointerPressed(PointerPressedEventArgs e)
            {
                base.OnPointerPressed(e);
                if (drag != null || owner.duration <= 0 || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
                Focus();
                var p = e.GetPosition(this);
                offset = 0;
                if (owner.draft != null) active = RecordingPart(p);
                else if (p.Y < 28) active = Part.Playhead;
                else
                {
                    // Handles sit outside their edges so both remain reachable
                    // even when a long recording is trimmed to a single frame.
                    bool left = p.X < (X(first) + X(last)) / 2;
                    active = left ? Part.Start : Part.End;
                    double edge = X(left ? first : last);
                    if (Math.Abs(p.X - edge) <= MarginX) offset = p.X - edge;
                }
                drag = e.Pointer;
                drag.Capture(this);
                DragTo(p.X);
                e.Handled = true;
            }

            protected override void OnPointerMoved(PointerEventArgs e)
            {
                base.OnPointerMoved(e);
                if (e.Pointer != drag) return;
                DragTo(e.GetPosition(this).X);
                e.Handled = true;
            }

            protected override void OnPointerReleased(PointerReleasedEventArgs e)
            {
                base.OnPointerReleased(e);
                if (e.Pointer != drag) return;
                DragTo(e.GetPosition(this).X);
                drag = null;
                e.Pointer.Capture(null);
                e.Handled = true;
            }

            protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
            {
                if (e.Pointer == drag) drag = null;
                base.OnPointerCaptureLost(e);
            }

            protected override void OnKeyDown(KeyEventArgs e)
            {
                if (owner.draft != null && e.Key is Key.Left or Key.Right or Key.Home or Key.End or Key.PageUp or Key.PageDown)
                {
                    keyboardFocus = true;
                    InvalidateVisual();
                }
                if (e.Key is Key.Left or Key.Right)
                {
                    if (owner.draft != null) active = Part.Playhead;
                    Seek(Value, move: e.Key == Key.Left ? -1 : 1);
                    e.Handled = true;
                }
                else if (e.Key is Key.PageUp or Key.PageDown)
                {
                    active = Part.Playhead;
                    Seek(Value + (e.Key == Key.PageUp ? -1 : 1));
                    e.Handled = true;
                }
                else if (e.Key is Key.Home or Key.End)
                {
                    active = Part.Playhead;
                    Seek(e.Key == Key.Home ? 0 : owner.duration);
                    e.Handled = true;
                }
                else base.OnKeyDown(e);
            }
        }

        private void RequestFrame(bool debounce)
        {
            seek?.Cancel();
            UpdatePosition();
            RecordingDraft.PreviewEffects? effects = null;
            if (draft != null && (clock.IsChecked == true || progress.IsChecked == true))
            {
                double to = draft.Duration;
                if (TrySeconds(start.Text, out double from) &&
                    (string.IsNullOrWhiteSpace(end.Text) || TrySeconds(end.Text, out to)) &&
                    from < draft.Duration && to > from && to <= draft.Duration + .0005)
                {
                    int first = (int)Math.Round(from * RecordingExport.Fps);
                    int after = Math.Min(draft.Frames, (int)Math.Round(to * RecordingExport.Fps));
                    if (after > first)
                        effects = new(clock.IsChecked == true, progress.IsChecked == true, first, after, SelectedSpeed);
                }
            }
            pending = ReadFrame(path, cursor.Value, debounce, effects);
        }

        private void SetTiming(double total, double? fps, VideoFrameTimes? frames)
        {
            if (duration <= 0)
            {
                frameRate = fps;
                frameTimes = frames;
                cursor.Reset();
            }
            duration = frameTimes?.Duration ?? total;
            cursor.IsEnabled = startHere.IsEnabled = endHere.IsEnabled = true;
            UpdateRange();
        }

        private async Task ReadFrame(string file, double at, bool debounce, RecordingDraft.PreviewEffects? effects)
        {
            using var request = seek = new CancellationTokenSource();
            try
            {
                frameStatus.Text = "正在读取预览…";
                if (debounce) await Task.Delay(effects.HasValue ? 90 : 220, request.Token);
                await previewSlot.WaitAsync(request.Token);
                try
                {
                    // Avoid skipping the chosen frame after rounding to microseconds.
                    double position = Math.Max(0, at - .000001);
                    var frame = draft != null ? await draft.Preview(at, request.Token,effects)
                        : await VideoPreview.ReadAsync(file, position, request.Token, duration > 0 ? duration : null);
                    if (request.IsCancellationRequested) { frame.Bitmap.Dispose(); return; }
                    preview.Source = frame.Bitmap;
                    shown?.Dispose();
                    shown = frame.Bitmap;
                    SetTiming(frame.DurationSeconds, frame.FrameRate, frame.Frames);
                    UpdatePosition();
                    string rate = frameTimes != null ? $"第 {frameTimes.Nearest(cursor.Value) + 1} / {frameTimes.Count} 帧" :
                        frameRate is double fps ? $"约 {Seconds(fps)} fps" : "按 12 fps 估算";
                    frameStatus.Text = draft != null ? ""
                        : $"{rate} · ← → 微调 · 设为终点会保留当前帧 · F1 截图并复制";
                }
                finally { previewSlot.Release(); }
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            catch (Exception error)
            {
                if (!request.IsCancellationRequested)
                {
                    preview.Source = null;
                    shown?.Dispose();
                    shown = null;
                    frameStatus.Text = "未能读取预览。" + error.Message;
                }
            }
            finally { if (seek == request) seek = null; }
        }

        internal async Task ReleasePreview()
        {
            seek?.Cancel();
            await pending;
            await previewSlot.WaitAsync();
            previewSlot.Dispose();
            preview.Source = null;
            shown?.Dispose();
        }

        private static bool TrySeconds(string? value, out double seconds) =>
            double.TryParse(value?.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out seconds) && double.IsFinite(seconds) && seconds >= 0;

        private static double ParseSeconds(string? value)
        {
            if (!TrySeconds(value, out double seconds))
                throw new ArgumentException("请输入有效的非负秒数，例如 3.5。");
            return seconds;
        }

        private async Task<string?> ChooseOutput(string extension, CancellationToken token)
        {
            if (draft != null) return await RecordingDestination.Choose(this, draft.Folder, false, token);
            string suggested = Path.GetFileNameWithoutExtension(path) + "_剪辑." + extension;
            string? initial = Path.GetDirectoryName(path);
            if (DesktopCapture.UsesPortal)
            {
                var (available, output) = await FolderPortal.Choose(this, "导出录屏片段", initial, token, suggested);
                if (available) return output;
                token.ThrowIfCancellationRequested();
            }
            using var folder = initial == null ? null : await StorageProvider.TryGetFolderFromPathAsync(initial);
            token.ThrowIfCancellationRequested();
            using var target = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions {
                Title = "将片段另存为新文件", SuggestedFileName = suggested, SuggestedStartLocation = folder,
                DefaultExtension = extension, ShowOverwritePrompt = false,
                FileTypeChoices = [new FilePickerFileType(extension.ToUpperInvariant()) { Patterns = ["*." + extension] }]
            });
            return target == null ? null : target.TryGetLocalPath() ?? throw new IOException("请选择本地文件夹。");
        }

        private void CancelExport()
        {
            if (exporting == null || exporting.IsCancellationRequested) return;
            dismiss.IsEnabled = false;
            feedback.Text = "正在取消导出…";
            exporting.Cancel();
        }

        internal async Task Export(string? output = null)
        {
            if (exporting != null) return;
            using var request = exporting = new CancellationTokenSource();
            bool resumeSeek = false;
            string? destination = null;
            workspace.IsEnabled = export.IsEnabled = false;
            dismiss.Content = "取消导出";
            try
            {
                double from = ParseSeconds(start.Text);
                double? to = string.IsNullOrWhiteSpace(end.Text) ? frameTimes?.Duration : ParseSeconds(end.Text);
                if (to <= from || duration > 0 && (from >= duration || to > duration + .0005))
                    throw new ArgumentException("终点应晚于起点，且所选片段不能超出视频时长。");
                if (progress.IsChecked == true && to == null && duration <= 0)
                    throw new ArgumentException("显示进度条需要知道片段时长，请等待预览载入或填写终点。");
                int? pixels = null;
                if (!string.IsNullOrWhiteSpace(width.Text))
                {
                    if (!int.TryParse(width.Text, out int w) || w is < 2 or > 8192)
                        throw new ArgumentException("输出宽度应为 2 至 8192 像素，留空使用原始宽度。");
                    pixels = w;
                }
                string extension = Extensions[format.SelectedIndex];
                feedback.Text = "请选择新文件的保存位置。";
                string? file = output ?? await ChooseOutput(extension, request.Token);
                request.Token.ThrowIfCancellationRequested();
                if (file == null) { feedback.Text = "已取消选择，可继续调整片段。"; return; }
                if (!Path.HasExtension(file)) file += "." + extension;
                if (draft != null)
                {
                    destination = Path.GetDirectoryName(file);
                    extension = Path.GetExtension(file).TrimStart('.').ToLowerInvariant();
                }
                bool mp4 = extension == "mp4";
                if (!Path.GetExtension(file).Equals("." + extension, StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException($"请使用 .{extension} 扩展名。");
                if (File.Exists(file)) throw new IOException("同名文件已存在，请更换文件名。");
                feedback.Text = "正在导出片段，完成前可随时取消。";
                resumeSeek = seek != null;
                seek?.Cancel();
                if (draft != null)
                    await draft.Export(ffmpeg, file, from, to, SelectedSpeed, clock.IsChecked == true,
                        progress.IsChecked == true, request.Token);
                else await VideoExport.ExportAsync(ffmpeg, path, file, from, to, SelectedSpeed,
                    !mp4 || audio.IsChecked != true, pixels, mp4 && hardware.IsChecked == true, request.Token,
                    clock: clock.IsChecked == true, progress: progress.IsChecked == true,
                    durationSeconds: duration > 0 ? duration : null, preserveFrameTimes: frameTimes?.Variable == true);
                LastExport = file;
                feedback.Text = "已保存   " + file;
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested)
            {
                feedback.Text = "已取消导出。原视频和剪辑设置已保留。";
            }
            catch (Exception) when (destination != null && !Directory.Exists(destination))
            {
                feedback.Text = "保存目录不可用，剪辑已保留。请换个位置重试。";
            }
            catch (UnauthorizedAccessException) when (destination != null)
            {
                feedback.Text = "无法读写录屏文件，剪辑已保留。请检查权限或换个位置重试。";
            }
            catch (Exception error) { feedback.Text = error.Message; }
            finally
            {
                exporting = null;
                workspace.IsEnabled = export.IsEnabled = dismiss.IsEnabled = true;
                dismiss.Content = draft == null ? "关闭" : "放弃录制";
                if (draft != null && LastExport != null) Close(true);
                else if (resumeSeek && IsVisible) RequestFrame(false);
            }
        }
    }
}
