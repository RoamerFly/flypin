using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Styling;
using Avalonia.Threading;

namespace FlyPin.Desktop;

internal static class RecordingToolbar
{
    internal static string Backend => Path.Combine(AppContext.BaseDirectory, "env", "recorder",
        OperatingSystem.IsWindows() ? "FlyPin.Recording.exe" : "FlyPin.Recording");
    internal static string? MissingWindowsComponent() => OperatingSystem.IsWindows()
        ? RecordingAvailability.Inspect(AppContext.BaseDirectory).Missing : null;

    internal static bool Available => RecordingAvailability.Inspect(AppContext.BaseDirectory).CanRecord;

    private const int barWidth = RecordingControlsWin.Width, barHeight = RecordingControlsWin.Height;

    internal static (PixelRect Target, PixelRect? Actual, PixelPoint? Placement) Layout(
        PixelRect area, PixelSize preview, PixelRect region, double scale)
    {
        var target = new PixelRect(area.X + region.X, area.Y + region.Y, region.Width, region.Height);
        var actual = area.Size == preview ? target : CastMonitor.Map(area,preview,region);
        return (target,actual,actual.HasValue
            ? ScrollToolbar.Placement(area,actual.Value,scale,barWidth,barHeight) : null);
    }

    internal static ProcessStartInfo RecordingCommand(string session, PixelRect target, PixelRect region, bool shared)
    {
        // macOS expects pixels relative to the monitor; portal workers receive
        // an already cropped stream. Windows and X11 use desktop coordinates.
        var box = shared ? new PixelRect(region.Size) : OperatingSystem.IsMacOS() ? region : target;
        return new ProcessStartInfo(Backend)
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
            ArgumentList = { session, "False", "--region", box.X.ToString(), box.Y.ToString(),
                box.Width.ToString(), box.Height.ToString() }
        };
    }

    // A compositor owns the position of a shared-source window. Keep the
    // entire client area accessible on a single small logical display.
    internal static void FitSharedControls(Window window)
    {
        if (!DesktopCapture.UsesPortal || window.Screens.All is not [var screen]) return;
        FitControls(window,screen.WorkingArea,screen.Scaling);
    }

    internal static void FitControls(Window window, PixelRect work, double scale)
    {
        if (window.Content is not Control content || scale <= 0) return;
        double fit = Math.Min(work.Width/window.Width,work.Height/window.Height) / scale;
        if (fit is <= 0 or >= 1 || !double.IsFinite(fit)) return;
        content.Width = window.Width;
        content.Height = window.Height;
        content.UseLayoutRounding = false;
        window.Content = null;
        window.Width = Math.Max(1,Math.Floor(window.Width*fit));
        window.Height = Math.Max(1,Math.Floor(window.Height*fit));
        window.Content = new Viewbox { Stretch=Stretch.Uniform,Child=content };
    }

    internal static void CameraHint(TextBlock warning, Button toggle, bool recording, bool blocked)
    {
        // Quick MP4 has no pause action unless the compact controller is used.
        const string waiting = "正在连接摄像头";
        const string restricted = "摄像头受限";
        string check = warning.Text switch
        {
            waiting => "正在等待摄像头画面。若系统请求访问，请选择是否允许。连接前仅录制屏幕。",
            "摄像头未授权" => "请在系统设置的“隐私与安全性”中允许 FlyPin 访问摄像头。",
            restricted => "系统限制了摄像头访问。本次录制不含画中画。",
            _ => "请检查摄像头权限和连接。"
        };
        string message = blocked || !toggle.IsEnabled || warning.Text is waiting or restricted ? check :
            !toggle.IsVisible ? recording ? check + "停止并保存后，可重新录制。" : check :
            recording ? check + "暂停后点继续，可重试原摄像头。" :
            check + "点继续可重试原摄像头。";
        if (ToolTip.GetTip(warning) as string != message) ToolTip.SetTip(warning,message);
    }

    private static void StyleController(Window bar)
    {
        ClassicCaptureFields.Apply(bar);
        // Compact AuroraWindow draws the sky behind the controls, without
        // adding another title row. Preserve the measured 446 × 192 body.
        var content = (Control)bar.Content!;
        bar.Content = null;
        bar.Content = new Grid { Children = { new AuroraSky(),content } };
        bar.Styles.Add(new Style(s=>s.OfType<Button>()) { Setters = {
            new Setter(Button.CornerRadiusProperty,new CornerRadius(10)),
            new Setter(Button.MinHeightProperty,0d),
            new Setter(Button.VerticalContentAlignmentProperty,VerticalAlignment.Center),
            new Setter(Button.BackgroundProperty,new DynamicResourceExtension("FlyPinPanel")),
            new Setter(Button.ForegroundProperty,new DynamicResourceExtension("FlyPinLight")),
            new Setter(Button.BorderBrushProperty,new DynamicResourceExtension("FlyPinEdge"))
        } });
        bar.Styles.Add(new Style(s=>s.OfType<Button>().Class("accent")) { Setters = {
            new Setter(Button.BackgroundProperty,new DynamicResourceExtension("FlyPinMint")),
            new Setter(Button.ForegroundProperty,new DynamicResourceExtension("FlyPinAccentText")),
            new Setter(Button.BorderBrushProperty,new DynamicResourceExtension("FlyPinMint"))
        } });
        bar.Styles.Add(new Style(s=>s.OfType<Button>().Class("audioWarning")) { Setters = {
            new Setter(Button.BackgroundProperty,new DynamicResourceExtension("FlyPinErrorSurface")),
            new Setter(Button.ForegroundProperty,new DynamicResourceExtension("FlyPinErrorInk"))
        } });
    }

    internal static async Task<string?> Run(SaveWindow owner, PixelRect area, PixelRect region, double scale, string folder,
        IRecordingCast? cast, SkiaSharp.SKBitmap frame, bool windowsPattern, Action<string>? encoderSelected = null,
        ReviewAnchor? recordingAnchor = null, WindowsRecordingSelection? currentRecording = null)
    {
        var portal = DesktopCapture.UsesPortal;
#if CLASSIC_NATIVE
        bool optionsOnly = owner.TestRecordDialog;
        if (optionsOnly) portal = false;
        var availability = optionsOnly ? new RecordingAvailability(true,null,null,null,null,null) :
            await RecordingAvailability.InspectForRecordingAsync(AppContext.BaseDirectory);
#else
        var availability = await RecordingAvailability.InspectForRecordingAsync(AppContext.BaseDirectory);
#endif
        if (availability.Missing is string missing)
            throw new IOException($"录屏组件缺失或不可用 {missing}，请检查与修复组件。");
        if (!availability.CanRecord || portal != (cast != null) || region.Width < 2 || region.Height < 2 ||
            (recordingAnchor != null && cast != null) ||
            (currentRecording != null && (cast != null || recordingAnchor != null)))
            throw new IOException("请重新选择录屏区域。");
        var macDisplays = OperatingSystem.IsMacOS() && cast == null ? MacPointer.ActiveDisplays() : null;
        var initialLayout = cast == null && !portal ? RecordingControlsWin.LayoutOf(owner) : null;
        using var x11Layout = initialLayout != null && OperatingSystem.IsLinux()
            ? new DesktopCapture.X11RecordingLayout() : null;
        var original = region;
        var previewSize = new PixelSize(frame.Width, frame.Height);
#if FLYPIN_DIAGNOSTICS
        bool fixture = (windowsPattern || RecordingHost.Fixture) && Environment.GetEnvironmentVariable("FLYPIN_XVFB_CAMERA") == "1";
#else
        bool fixture = false;
#endif
        // Mac window coordinates are points. Keep the unscaled region in
        // captured pixels for the worker and timeline, including Retina.
        if (OperatingSystem.IsMacOS()) scale = 1;
        var (target,actual,placement) = Layout(area,previewSize,region,scale);
        var windowsControls = cast == null ? RecordingControlsWin.Locate(owner,actual,windowsPattern) : null;
        if (windowsControls != null) placement = windowsControls.Placement;
        if (cast != null) placement = null;
        if (cast?.Monitor?.Match(owner.Screens.All.Select(s => (s.Bounds,s.Scaling))) is { } screen &&
            CastMonitor.Map(screen.Area,previewSize,region) is PixelRect mapped)
            placement = ScrollToolbar.Placement(screen.Area,mapped,screen.Scale,barWidth,barHeight);
        bool monitor = cast?.HideRecordingControls == true;
        bool compact = monitor || cast == null && placement == null;
        IDisposable? pauseKey = null;
        bool hasAudio = cast != null ? RecordingHost.PortalAudio :
            !RecordingHost.Fixture ? OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() || RecordingHost.LocalAudio :
            Environment.GetEnvironmentVariable("PULSE_SINK") == "flypin_test" &&
            Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is string runtime &&
            Environment.GetEnvironmentVariable("PULSE_SERVER") == $"unix:{runtime}/pulse/native";
        bool inspectAudioTools = hasAudio && OperatingSystem.IsLinux();
#if CLASSIC_NATIVE
        if (optionsOnly)
        {
            // Keep the normal audio controls, without querying physical devices.
            fixture = true;
            hasAudio = true;
            inspectAudioTools = false;
        }
#endif
        var issue = inspectAudioTools ? await Task.Run(() => RecordingHost.CheckAudioTools(true)) : null;
        if (issue != null && issue.Tool != "pacat") hasAudio = false;
        bool audioMissing = OperatingSystem.IsWindows() && availability.Audio != null;
        bool micMissing = OperatingSystem.IsMacOS() && availability.Audio != null;
        // The component repair dialog can enable more sources while the options are open.
        string[] labels = ["不录声音", "系统声音", "麦克风", "系统和麦克风"];
        string[] modes = ["", "--monitor", "--mic", "--mix"];
        string? compactNotice = !compact ? null : monitor ? "录制时隐藏工具栏，重新打开 FlyPin 即可暂停。" :
            OperatingSystem.IsWindows() && !windowsPattern && DesktopWindowPrivacy.Supported ?
            "若控制条自动隐藏，按 F8 暂停并调出控制条。" :
            "录制时隐藏工具栏，按 F8 暂停并调出控制条。";
        string? notice = issue?.Notice ?? (!hasAudio && OperatingSystem.IsLinux() ? "仅录画面 · 音频服务不可用" :
            audioMissing ? "录音组件缺失或损坏 · 可修复或静音录制" : micMissing ? "麦克风组件不可用 · 仍可录系统声" : compactNotice);
        bool canSample = cast == null && !windowsPattern && !RecordingHost.Fixture &&
            (OperatingSystem.IsMacOS() || OperatingSystem.IsWindows() || RecordingHost.LocalX11);
        async Task<RecordingOptions?> Configure(string? message, RecordingOptions? previous = null, RecordingOptions.AudioFailure? failure = null)
        {
            RecordingAudioDevice[] devices = [];
            string? queryProblem = null;
            // macOS lists microphones only. ScreenCaptureKit supplies system
            // sound independently, even without the microphone helper.
            if (hasAudio && !audioMissing && !micMissing && !windowsPattern && !fixture && !RecordingHost.Fixture)
            {
                try { devices = await RecordingAudioPicker.Query(); }
                catch (IOException error) { queryProblem = error.Message; }
            }
            var dialog = new RecordingOptions(availability,region,folder,windowsPattern,fixture,canSample,
                hasAudio && !audioMissing,hasAudio && !audioMissing && !micMissing && issue?.Tool != "pacat",message,devices,
#if FLYPIN_STARTUP_OBSERVER
                cameraQuery: WaylandAudioReconnect.CameraQuery,
#endif
                boardCues: DesktopCapture.UsesPortal && cast != null && !monitor, compactHint: compactNotice);
            if (OperatingSystem.IsMacOS() && MacRecordingWorkspace.Narrow(owner,area) is { } work)
                MacRecordingWorkspace.Fit(dialog,work);
            if (OperatingSystem.IsLinux() && !windowsPattern && !fixture && !RecordingHost.Fixture)
                dialog.EnableAudioRefresh(async () =>
                {
                    // Match initial eligibility. Never probe an unapproved or
                    // remote Pulse server from the refresh button.
                    bool local = cast != null ? RecordingHost.PortalAudio : RecordingHost.LocalAudio;
                    issue = local ? await Task.Run(() => RecordingHost.CheckAudioTools(true)) :
                        new RecordingHost.AudioIssue(null,false);
                    hasAudio = issue == null || issue.Tool == "pacat";
                    return issue;
                });
            if (previous != null) await dialog.RestoreAfterDeviceLoss(previous,devices);
            if (queryProblem != null) dialog.ReportAudioQueryFailure(queryProblem);
            if (failure != null) dialog.ReportAudioFailure(failure);
            using var cancel = cast?.Revoked.Register(() => Dispatcher.UIThread.Post(() => {
                if (dialog.IsVisible) dialog.Close(false);
            }));
            if (cast?.Revoked.IsCancellationRequested == true) throw new IOException("窗口共享已结束。");
            if (!await owner.ShowCapturableDialog<bool>(dialog,owner,null,cast?.Revoked ?? default)) return null;
            availability = dialog.Availability;
            audioMissing = OperatingSystem.IsWindows() && availability.Audio != null;
            micMissing = OperatingSystem.IsMacOS() && availability.Audio != null;
            return dialog;
        }
        var settings = await Configure(notice);
        if (settings == null) return null;
        bool bound = recordingAnchor != null || currentRecording != null;
        Task<PixelRect> ResolveBoundRegion(PixelRect? confirmed) => currentRecording != null
            ? currentRecording.Resolve(owner,area,previewSize,original,confirmed)
            : owner.RecordingRegion(recordingAnchor!,area,previewSize,original,confirmed);
        if (bound)
        {
            region = await ResolveBoundRegion(null);
            (target,actual,placement) = Layout(area,previewSize,region,scale);
            if (!actual.HasValue) throw new IOException("无法确认原截图的位置，请重新框选录屏区域。");
            windowsControls = RecordingControlsWin.Locate(owner,actual,windowsPattern);
            if (windowsControls != null) placement = windowsControls.Placement;
            compact = placement == null;
        }
        // A moved window's new position in the old desktop preview could
        // contain unrelated pixels. Keep the original crop for the ink board.
        var previewCrop = currentRecording != null ? original : region;
#if CLASSIC_NATIVE
        if (optionsOnly)
        {
            if (currentRecording == null || owner.TestRecordSnap is not { } inspect)
                throw new IOException("The isolated options test must never start a worker.");
            await inspect(target, previewCrop, frame);
            await ResolveBoundRegion(region);
            return null;
        }
#endif
        bool SameLayout() => initialLayout == null || initialLayout.SequenceEqual(RecordingControlsWin.LayoutOf(owner))
            && x11Layout?.Matches() != false;
        if (!SameLayout()) throw new IOException("屏幕布局已变化，请重新选择录屏区域。");
        var position = placement ?? windowsControls?.Position ?? area.Position;
        int source = settings.Source;
        var selectedAudio = settings.Audio;
        string? camera = settings.Camera;
        int corner = settings.Corner;
        string? fastPath = settings.FastPath;
        bool showClicks = settings.Clicks;
        bool showCommands = settings.SupportsCommands;
        var sound = new Button { Width = 138, IsVisible = false, Height = 30, Padding = new(3,0), FontSize = 12,
            HorizontalContentAlignment = HorizontalAlignment.Center };
        RecordingOptions.AudioFailure? denied = null;
        bool muted = false, micLost = false, outputLost = false, routing = false, inputUnavailable = false;
        // Only a definitive disconnect in the current segment counts.
        // Ordinary recordings pause for recovery. Quick MP4 seals the readable
        // track immediately. Retries and default-device changes do neither.
        object? mediaSegment = null;
        bool layoutLost = false, layoutInterrupted = false, startingSegment = false;
        bool lossPending = false, pausedForInput = false, encoderLost = false;
        bool emptyStart = false, pendingStart = false;
        var repaired = new List<FileInfo>();
        const string encoderNotice = "编码器中断 · 重连后点继续，也可停止并剪辑";
        const string unstableNotice = "本段没有可确认的画面，已保留此前片段。";
        const string audioNotice = "音频设备中断 · 重连后点继续，也可停止并剪辑";
        void UpdateAudio()
        {
            bool withMic = source >= 2;
            string action = muted ? "开启麦克风" : "关闭麦克风";
            string? warning = denied != null ? denied.Label : micLost ? (outputLost ? "双路断开" : "麦克风断开") :
                outputLost ? "系统声断开" : routing ? "重试系统声" : inputUnavailable ? "音源不可用" : null;
            sound.Content = warning != null ? warning + (!withMic ? "" : muted ? "·开麦" : "·关麦")
                : withMic ? action : labels[source];
            sound.Classes.Set("audioWarning", muted || warning != null);
            var details = new List<string>();
            if (denied != null) details.Add(denied.Help);
            if (routing) details.Add("暂时无法确认播放设备，正在重试。请检查系统声音。");
            if (outputLost) details.Add(selectedAudio.Output == null && !pausedForInput ? "系统声音断开，正在重试默认播放设备。"
                : "系统声音断开，请检查所选播放设备的连接。");
            if (micLost) details.Add(pausedForInput ? "检查麦克风连接，重连后点继续。"
                : OperatingSystem.IsMacOS() ? "检查麦克风连接，暂停后继续录制可重试。"
                : "麦克风断开，正在重试原设备。请检查连接和权限。");
            if (inputUnavailable && details.Count == 0) details.Add("所选音源不可用，重连后点继续。");
            if (withMic) details.Add("点击" + action + "。");
            ToolTip.SetTip(sound, details.Count > 0 ? string.Join("\n", details) : labels[source]);
        }
        var status = new TextBlock { Name = "recordingStatus", VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var cameraWarning = new TextBlock { Name = "recordingCamera", Text = "摄像头不可用", VerticalAlignment = VerticalAlignment.Center, IsVisible = false };
        var close = new Button { Content = "×", Width = 30, Height = 28, Padding = new(0),
            HorizontalContentAlignment = HorizontalAlignment.Center };
        Avalonia.Automation.AutomationProperties.SetName(close,"放弃本次录制");
        ToolTip.SetTip(close,"放弃本次录制");
        var grip = new Border { Background = Brushes.Transparent, Child = status };
        var header = new Grid { ColumnDefinitions = new("*,Auto,Auto"), ColumnSpacing = 5, Height = 28,
            Children = { grip,cameraWarning,close } };
        Grid.SetColumn(cameraWarning,1);
        Grid.SetColumn(close,2);
        static Button ActionButton(string title, int width, string? name = null) => new() { Name = name, Content = title, Height = 34, Width = width, Padding = new(4,0),
            HorizontalContentAlignment = HorizontalAlignment.Center };
        var toggle = ActionButton("暂停",80,"pause");
        // Register the tooltip before the protected Windows overlay is attached.
        CameraHint(cameraWarning,toggle,recording:false,blocked:true);
        var retake = ActionButton("重录",76,"restart");
        var finish = ActionButton("停止并剪辑",138,fastPath != null ? "save" : "stop");
        finish.Classes.Add("accent");
        var draw = ActionButton("标注",83);
        ToolTip.SetTip(draw,"画面参考、点击圈和按键提示");
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Children = { toggle,retake,finish,draw } };
        var tools = new Border { Margin = new(0,4,0,0), Height = 75 };
        var tips = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var footer = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 5, Children = { tips,sound } };
        Grid.SetColumn(sound,1);
        var content = new StackPanel { Margin = new(3,0), Children = { header,panel,tools,footer } };
        var bar = new Window { Title = "FlyPin · 录屏", Width = barWidth, Height = barHeight,
            WindowDecorations = WindowDecorations.None, CanResize = false, Topmost = true, Content = content };
        // Client coordinates of the two 1.0.1 action rows and ink tools.
        retake.Margin = new(2,0,0,0);
        draw.Margin = new(4,0,0,0);
        footer.Margin = new(4,5,4,0);
        bar.CanMinimize = bar.CanMaximize = false;
        windowsControls?.Attach(bar,content);
        StyleController(bar);
        if (cast!=null) FitSharedControls(bar);
        if (cast == null || placement.HasValue) bar.Position = position;
        if (windowsControls != null) windowsControls.MoveBy(bar,grip);
        else ScrollToolbar.EnableMove(bar,grip);
        string? boundWarning = null;
        string pauseHint = monitor ? "重新打开 FlyPin 可暂停" : "按 F8 可暂停";
        const string continueHint = "点继续录制，或停止并剪辑";
        const string editHint = "可停止并剪辑已录片段";
        void Hint(string message)
        {
            tips.Text = message;
            ToolTip.SetTip(tips,message);
        }
        void ArrangeActions(bool paused)
        {
            // Fast MP4 normally has only Stop. When the separate ink board
            // requires a pause, reserve room for Continue without moving Stop.
            bool fast = fastPath != null;
            toggle.IsVisible = !fast || compact || paused;
            finish.Margin = new(fast ? (toggle.IsVisible ? 72 : 152) : 4,0,0,0);
        }
        void SetMode()
        {
            bool fast = fastPath != null;
            bar.Title = fast ? "FlyPin · 快速 MP4" : "FlyPin · 录屏";
            ArrangeActions(false);
            retake.IsVisible = !fast;
            finish.Content = fast ? "停止并保存" : "停止并剪辑";
            finish.Width = fast ? 150 : 138;
            Hint(fast ? "快速 MP4 · " + Path.GetFileName(fastPath) : compact ? pauseHint :
                cast != null ? "点“标注”打开实时标注画布" : "按 Esc 返回操作桌面");
        }
        SetMode();
        var clock = new RecordingClock(TimeProvider.System);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(
            fastPath != null ? 200 : 180) };
        var completed = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        string NewSession() => RecordingRecovery.SessionForOutput(fastPath);
        string session = NewSession();
        void Failed(string message) => completed.TrySetException(new IOException(message +
            (Directory.Exists(session) ? $" 请从工作台的“恢复录屏”找回未完成的录屏。{session}" : "")));
        bool sealedRecording = false;
        bool ShareEnded() => cast?.Revoked.IsCancellationRequested == true;

        IDisposable? windowsJob = null;
        Process? child = null;
        bool busy = false, recording = false, pauseRequested = false;
        bool closeDuringSharedStart = false;
        // A live confirmation is modal, but the worker keeps capturing.
        // Release the modal before the ordinary interruption path seals it.
        CancellationTokenSource? liveQuestion = null;
        bool resized = false;
        int resizeGeneration = 0;
        Action? resizeCallback = null;
        WindowRecording? feed = null;
        await using var feedLifetime = cast == null ? null : new WindowRecording(cast, frame, region, Failed,
            () => {
                // The feed thread may detect a new size before its UI post
                // runs. Do not commit a retake based on the frozen old crop.
                Interlocked.Increment(ref resizeGeneration);
                Dispatcher.UIThread.Post(() => resizeCallback?.Invoke());
            });
        feed = feedLifetime;
        var reference = recordingAnchor?.ActiveWindow == null ? null : owner.RecordingReference(recordingAnchor);
        using var ink = new RecordingInkController(owner, session, clock, feed, monitor,
            windowsPattern || RecordingHost.Fixture, target, reference == null ? previewCrop : new PixelRect(region.Size),
            reference ?? frame);
        var monitorLayer = monitor ? await GnomeRecordingLayer.TryCreate(owner,cast,previewSize,region) : null;
        if (monitorLayer != null) monitorLayer.Identify(bar,true);
        // Mutter needs a mapped surface to place it. Keep its contents
        // transparent until it has moved off the default output.
        var pausedPanel = monitorLayer?.MultipleOutputs == true ? bar.Content as Control : null;
        if (pausedPanel != null)
        {
            // On remap, a fractional primary can round the previous surface
            // width up to 447. Mutter must see the fixed 1x controller size
            // before moving it to the granted output.
            bar.MinWidth = bar.MaxWidth = barWidth;
            bar.MinHeight = bar.MaxHeight = barHeight;
            bar.TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
            bar.Background = Brushes.Transparent;
        }
        RecordingInlineInk? inline = null;
        void AttachInline()
        {
            inline?.Dispose();
            inline = null;
            tools.Child = null;
            // Keep the tools, brush state and history across hidden periods.
            bool available = monitorLayer != null || cast == null && actual != null && !DesktopCapture.UsesPortal;
            tools.IsVisible = available;
            draw.Content = available && !windowsPattern ? "提示…" : "标注";
            if (!available) return;
            // The real desktop capture sees the transparent strokes, including
            // the in-progress stroke. A synthetic source has only the PNG track.
            inline = new RecordingInlineInk(bar,monitorLayer?.Area ?? actual!.Value,region.Size,
                monitorLayer==null ? scale : 1,
                pixels =>
                {
                    if (monitorLayer != null || windowsPattern || RecordingHost.Fixture || DesktopWindowPrivacy.State().Enabled)
                        ink.Timeline.Publish(clock.Frame,pixels);
                },
                message => { Hint(message); draw.Content = "标注"; });
            if (monitorLayer != null) inline.BindMonitor(monitorLayer);
            // 1.0.1 anchors the two rows at y=66 and y=103. Centering the
            // 70-unit canvas in the 75-unit slot moves both rows down.
            inline.Panel.VerticalAlignment = VerticalAlignment.Top;
            tools.Child = inline.Panel;
        }
        AttachInline();
        RecordingInkBoard? compactPrompts = null;
        void PresentCue(PixelPoint? point, bool right, string? command)
        {
            if (!recording || busy || layoutLost || completed.Task.IsCompleted) return;
            if (point is { } click && windowsControls?.IsControllerClick(click)==true) return;
            if (cast == null && !DesktopCapture.UsesPortal && !RecordingHost.Fixture &&
                !windowsPattern && actual is { } bounds)
            {
                bool shown = inline != null
                    ? inline.ShowLiveCue(point,right,command)
                    : (compactPrompts ??= new RecordingInkBoard(region.Width,region.Height,_=>{},bounds,scale))
                        .ShowLiveCue(bar,point,right,command);
                // A local desktop capture already contains the live surface.
                // Shared streams and unavailable overlays use the timeline.
                if (shown && !DesktopWindowPrivacy.State().Enabled) return;
            }
            ink.Timeline.Insert(clock.Frame,point,right,command);
        }
        using var sampler = new DesktopCapture.RecordingClicks(area, region, previewSize,
            (point, right) => PresentCue(point,right,null),
            label => PresentCue(null,false,label),
            message => { showClicks = false; Hint(message); });
        resizeCallback = StopForResize;
        frame.Dispose();
        bool CanWaitForSize() => DesktopCapture.UsesPortal && fastPath == null && clock.SealedCount > 0 &&
            cast != null && !cast.Revoked.IsCancellationRequested;
        // Session.Closed cancels the source and its socket immediately. Let
        // Pause seal the worker (or recover its interrupted file), then keep
        // the take accessible without reopening or reusing a revoked grant.
        void StopForRevocation()
        {
            if (completed.Task.IsCompleted || sealedRecording) return;
            if (busy) { liveQuestion?.Cancel(); return; }
            resized = false;
            if (recording) { Handle(false); return; }
            if (clock.SealedCount == 0) { Failed("窗口共享已结束。"); return; }
            if (fastPath != null) { Handle(true); return; }
            owner.PauseSharedScreen = null;
            if (!bar.IsVisible) { bar.Show(); bar.Activate(); }
            ink.Transition(true,false);
            inline?.Suspend(true);
            toggle.IsEnabled = retake.IsEnabled = sound.IsEnabled = draw.IsEnabled = tools.IsEnabled = false;
            Display();
            Hint("继续录屏需要重新选择共享来源。");
        }
        async void StopForResize()
        {
            if (completed.Task.IsCompleted || sealedRecording || ShareEnded()) return;
            resized = true;
            if (busy) { liveQuestion?.Cancel(); return; }
            if (recording) { Handle(false); return; }
            if (fastPath != null && clock.SealedCount > 0) { Handle(true); return; }
            if (!CanWaitForSize()) { Failed("共享画面尺寸已改变，请重新选择录制区域。"); return; }
            retake.IsEnabled = draw.IsEnabled = false;
            toggle.Content = "继续";
            Display();
            Hint("请恢复同一共享画面的原尺寸，再点继续。也可停止并剪辑已录片段。");
            if (!compact || bar.IsVisible) return;
            owner.PauseSharedScreen = null;
            pauseRequested = false;
            // A failed retry hid the toolbar. Map it on the granted monitor
            // just as for a normal pause, before accepting another retry.
            busy = true;
            content.IsEnabled = false;
            try { await ShowController(true); }
            catch (Exception ex) { Failed(ex.Message); }
            finally
            {
                busy = false;
                content.IsEnabled = true;
                if (!completed.Task.IsCompleted && ShareEnded()) StopForRevocation();
            }
        }
        void LayoutChanged(object? sender, EventArgs args) => OnLayout(!SameLayout());
        // Screens.Changed can miss monitor splits on X11. Keep observing
        // while paused so restoring the original layout enables Continue.
        DispatcherTimer? randr = null;
        void CheckRandR(object? sender, EventArgs args)
        {
            if (sealedRecording || completed.Task.IsCompleted) return;
            bool lost = !SameLayout();
            if (lost != layoutLost) OnLayout(lost);
        }
        void OnLayout(bool lost)
        {
            if (completed.Task.IsCompleted || sealedRecording || windowsControls == null) return;
            bool previous = layoutLost;
            layoutLost = lost;
            toggle.IsEnabled = retake.IsEnabled = draw.IsEnabled = !lost && !pendingStart;
            sound.IsEnabled = CanChangeMic();
            if (startingSegment)
            {
                // The worker may already be capturing before its acknowledgement.
                // Latch even a transient disconnect. Do not move the bar yet.
                layoutInterrupted |= lost;
                return;
            }
            if (lost && recording)
            {
                layoutInterrupted = true;
                if (!busy) Handle(false);
                else liveQuestion?.Cancel();
                return;
            }
            // The encoder may exit before the display change reaches the UI.
            if (lost && encoderLost) layoutInterrupted=true;
            if (!recording && (lost || previous))
            {
                windowsControls.RecoverPosition(bar,lost);
                if (!busy) inline?.Suspend(lost);
                if (clock.SealedCount > 0) Display();
            }
        }
        void ApplyCameraStatus(string state)
        {
            cameraWarning.Text = state switch
            {
                "CAMERA_WAITING" => "正在连接摄像头",
                "CAMERA_DENIED" => "摄像头未授权",
                "CAMERA_RESTRICTED" => "摄像头受限",
                _ => "摄像头不可用"
            };
            cameraWarning.IsVisible = state != "CAMERA_CONNECTED";
            UpdateCameraHint();
        }

        void UpdateCameraHint()
        {
            // Pausing closes the camera even if its first frame never arrived.
            // Do not invite the user to wait for an inactive capture session.
            if (!recording && !busy && cameraWarning.Text == "正在连接摄像头")
                cameraWarning.Text = "摄像头未连接";
            if (cameraWarning.IsVisible)
                CameraHint(cameraWarning,toggle,recording,busy || sealedRecording || completed.Task.IsCompleted ||
                    ShareEnded() || layoutLost || resized || boundWarning!=null || pausedForInput);
        }
        void Display()
        {
            UpdateCameraHint();
            // A hidden screen controller reappears after the pause shortcut
            // has been released. Preserve device, layout and recovery notices.
            if (compact && fastPath == null && (tips.Text == pauseHint || tips.Text is continueHint or editHint))
            {
                var hint = recording ? pauseHint : layoutLost || resized || ShareEnded() ? editHint : continueHint;
                if (tips.Text != hint) Hint(hint);
            }
            status.Text = !recording && ShareEnded() && fastPath == null ? "共享已结束，可停止并剪辑已录片段。" :
                !recording && resized && encoderLost && CanWaitForSize() ? "共享尺寸已改变 · 编码器中断，已暂停" :
                !recording && resized && CanWaitForSize() ? "共享尺寸已改变 · 已暂停" :
                !recording && pendingStart ? "续录未开始 · 可停止并剪辑此前片段" :
                !recording && layoutLost ? "屏幕布局已变化 · 恢复原布局后可继续，也可停止并剪辑" :
                !recording && emptyStart ? "续录未开始 · 点继续重试或停止并剪辑" :
                !recording && encoderLost && layoutInterrupted && fastPath==null
                    ? "屏幕布局已恢复 · 编码器已中断，点继续重试或停止并剪辑" :
                !recording && encoderLost ? (fastPath == null ? encoderNotice : "编码器中断 · 已恢复可保存的片段") :
                !recording && layoutInterrupted ? "屏幕布局已恢复 · 点继续录制，或停止并剪辑" :
                !recording && pausedForInput && denied != null ? denied.Label + " · 可重试或停止并剪辑" :
                !recording && pausedForInput ? (child == null ? "所选音源不可用 · 重连后点继续，也可停止并剪辑" : audioNotice) :
                (recording ? "录制中   " : "已暂停   ") + clock.Display() + $"     {region.Width} × {region.Height}";
        }
        timer.Tick += (_, _) =>
        {
            if (recording && compact && OperatingSystem.IsWindows()) windowsControls?.GuardProtection(bar);
            if (liveQuestion != null && child?.HasExited == true)
            {
                liveQuestion.Cancel();
                return; // The next tick will recover the interrupted encoder.
            }
            if (!busy && child?.HasExited == true)
            {
                if (recording && child.ExitCode == 4) Handle(false);
                else completed.TrySetException(new IOException($"录制中断，已保留工作目录 {session}"));
            }
            else Display();
        };

        // An endpoint can disappear after the user presses Pause, when the
        // capture routes no longer exist to send a disconnect event. A stopped
        // clock has positive frames only after the worker confirmed PAUSED.
        bool CanRetryAudio() => source > 0 && !recording &&
            clock.SealedCount > 0 && clock.Frame > 0;

        // An unavailable worker has no live stream. Keep the user's mute
        // preference locally and send it before the next worker starts.
        bool CanChangeMic() => source >= 2 && !encoderLost && !pendingStart && !layoutLost &&
            !ShareEnded() && (child != null || (fastPath == null && pausedForInput && CanRetryAudio()));

        async Task<string> Expect(string state, string? command = null)
        {
#if CLASSIC_NATIVE && FLYPIN_DIAGNOSTICS
            // A pattern worker re-creates both generators on every start.
            // Exit that worker as a failed WindowsAudio constructor would.
            bool refuse = windowsPattern && command == "start" && CanRetryAudio() && RefusePatternResume?.Invoke() == true;
            if (refuse) command = "quit";
#endif
            if (command != null)
            {
                try { await child!.StandardInput.WriteLineAsync(command); }
                catch (IOException) when (command == "pause" && child!.HasExited)
                {
                    // EOF may have won the race with Pause. Require the
                    // worker’s explicit interruption report below.
                }
            }
#if CLASSIC_NATIVE && FLYPIN_DIAGNOSTICS
            if (windowsPattern && command == "start") PatternLayoutRace?.Invoke("starting");
#endif
            string? reply;
            // Routing notifications may precede the acknowledgement of a command.
            do
            {
                var response = child!.StandardOutput.ReadLineAsync();
                reply = command is "export" or "export-ink" or "export-fast" or "export-ink-fast" or "pause" or "recover" ? await response :
                    await response.WaitAsync(TimeSpan.FromSeconds(command == "start" && OperatingSystem.IsMacOS() && source >= 2 ? 65 : 15));
            } while (reply?.StartsWith("MONITOR ", StringComparison.Ordinal) == true);
            bool audioReady = command is ("commit" or "start-audio") && reply == "AUDIO_READY";
            if (audioReady || (command == "start-camera" && reply == "CAMERA_READY"))
            {
#if FLYPIN_WAYLAND_CAMERA_OBSERVER
                if (audioReady && Environment.GetEnvironmentVariable("FLYPIN_REVOKE_AUDIO_UI")=="1")
                    await RegionPicker.ObserveAudioReady(cast!.Revoked);
#endif
                // Neither the camera nor Pulse has an encoder connection yet.
                // Check the same grant and crop after each slow input opens.
                if (!completed.Task.IsCompleted && !ShareEnded() && !resized)
                {
                    try { await feed!.CheckAfterWarmUp(); }
                    catch (WindowRecording.SizeChanged) { resized = true; }
                    catch (Exception ex) when (ShareEnded() && ex is IOException or OperationCanceledException) { }
                }
                if (completed.Task.IsCompleted || ShareEnded() || resized)
                    return await Expect(command == "start-audio" ? "AUDIO_CANCELLED" : "CAMERA_CANCELLED", "cancel");
                return await Expect("RECORDING", audioReady ? "encode" : "commit");
            }
            if (state == "PAUSED" &&
                (reply == "INTERRUPTED" || reply?.StartsWith("INTERRUPTED ",StringComparison.Ordinal) == true))
                return "INTERRUPTED";
            if (state == "PAUSED" && OperatingSystem.IsWindows() && reply == "NO_STABLE_SCREEN")
            {
                await child!.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));
                if (fastPath == null && clock.SealedCount > 0 && child.ExitCode is 3 or 4)
                    return reply;
                throw new IOException("屏幕布局已变化，本段没有可确认的画面。原始片段已保留，若有完整片段，可单独导出。");
            }
            if (reply == "INVALID_INK")
                throw new IOException("录屏标注图层损坏，请保留原始片段。" + session);
            if (state == "RECORDING" && !recording && clock.SealedCount > 0 &&
                reply is ("EMPTY_START" or "UNCONFIRMED_START")) return reply;
            if (reply == "NO_MAC_MEDIA")
                throw new IOException("无法开始有声录屏。请检查屏幕与系统音频录制权限及输出设备，或选择不录声音。");
            if (reply == "NO_MAC_SCREEN")
                throw new IOException("无法录制选中的显示器。请检查屏幕录制权限和显示器布局。");
            if (state == "READY" && (reply == "NO_AUDIO_DEVICE" || (source > 0 && reply == "NO_AUDIO_SERVICE"))) return reply;
            if (state == "READY" && CanRetryAudio() && reply is ("NO_AUDIO_SERVICE" or
                "MISSING_AUDIO pactl" or "MISSING_AUDIO pacat" or "BROKEN_AUDIO pactl" or "BROKEN_AUDIO pacat"))
                return "NO_AUDIO_DEVICE";
#if CLASSIC_NATIVE && FLYPIN_DIAGNOSTICS
            if (refuse && reply == null) reply = "NO_WINDOWS_AUDIO";
#endif
            // Only errors reported before opening the new clip can be
            // retried here. A started encoder requires the recovery protocol.
            if (state == "RECORDING" && !recording && RecordingOptions.AudioFailure.Permission(reply) != null)
                return reply!;
            if (state == "RECORDING" && CanRetryAudio() &&
                reply is ("NO_WINDOWS_AUDIO" or "NO_AUDIO_DEVICE" or "NO_MONITOR" or "NO_MICROPHONE"))
                return "NO_INPUT";
            // No clip exists yet. Both default and explicit devices can fail
            // between the initial inventory and opening their streams.
            if (state == "RECORDING" && !recording && !pausedForInput && clock.SealedCount == 0 &&
                ((reply == "NO_MONITOR" && (source & 1) != 0) ||
                 (reply == "NO_MICROPHONE" && (source & 2) != 0) ||
                 (reply == "NO_WINDOWS_AUDIO" && source != 0)))
                return reply;
            if (reply == "NO_WINDOWS_AUDIO")
                throw new IOException("无法打开所选音源。请检查播放设备和麦克风权限，或选择不录声音。");
            if (reply == "NO_AUDIO_SERVICE")
                throw new IOException("无法连接本地音频服务。请检查 PipeWire 或 PulseAudio 及访问权限，或重新框选并选择不录声音。");
            if (reply == "BROKEN_AUDIO pactl")
                throw new IOException("pactl 无法启动。请修复音频工具及依赖库，或选择不录声音。");
            if (reply == "BROKEN_AUDIO pacat")
                throw new IOException("pacat 无法启动。请修复音频工具及依赖库，或关闭麦克风。");
            if (reply == "MISSING_AUDIO pactl")
                throw new IOException("缺少 pactl。请安装音频工具，或重新选择区域并无声录制。");
            if (reply == "MISSING_AUDIO pacat")
                throw new IOException("缺少 pacat。请安装音频工具，或重新选择区域并关闭麦克风。");
            if (reply == "NO_MONITOR")
                throw new IOException("无法打开系统声音。请检查音频服务、输出设备和 pactl 组件。");
            if (reply == "NO_MICROPHONE")
                throw new IOException("无法打开麦克风。请检查输入设备和权限，或关闭麦克风重试。");
            if (reply == null || reply.Split(' ')[0] != state)
                throw new IOException($"录制未完成，已保留工作目录 {session}");
            return reply;
        }

        // The worker exits on missing input or encoder startup failure in a
        // new segment. Its previous clips are already sealed. Keep the same
        // session, clock and selections for another retry or Stop and edit.
        async Task StartUnavailable(string reason = "NO_INPUT")
        {
            emptyStart = reason == "EMPTY_START";
            pendingStart = reason == "UNCONFIRMED_START";
            pausedForInput = true;
            encoderLost = false;
            Volatile.Write(ref mediaSegment,null);
            await child!.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            if ((emptyStart || pendingStart || fastPath != null) && child.ExitCode != 3)
                throw new IOException("无法确认续录状态。");
            child.Dispose();
            child = null;
            windowsJob?.Dispose();
            windowsJob = null;
            pauseRequested = false;
            pauseKey?.Dispose();
            pauseKey = null;
            if (compact)
            {
                owner.PauseSharedScreen = null;
                // Failed retries also remap the controller. Mutter may have
                // selected the default output while the bar was hidden.
                await ShowController(true);
            }
            if (fastPath != null)
            {
                // No new frames were acknowledged. Export the sealed take
                // without opening the capture source or creating a new segment.
                status.Text = "续录中断，正在保存已录片段…";
                var ready = await OpenOfflineWorker(sealedOnly: pendingStart);
                if (ready != $"READY {clock.SealedCount} {clock.SealedFrames} {(pendingStart ? 1 : 0)}")
                    throw new IOException("已录片段发生变化，无法自动保存。");
                encoderLost = true;
                return;
            }
            denied = RecordingOptions.AudioFailure.Permission(reason);
            if (denied != null) micLost = outputLost = routing = false;
            inputUnavailable = reason == "NO_INPUT" || denied != null;
            Display();
            UpdateAudio();
            if (pendingStart)
            {
                toggle.IsEnabled = retake.IsEnabled = draw.IsEnabled = false;
                Hint("未确认片段已保留，可在工作台的“恢复录屏”中检查。");
            }
        }

        async Task<bool> RecheckBound()
        {
            try
            {
#if CLASSIC_NATIVE && FLYPIN_DIAGNOSTICS
                if (windowsPattern && encoderLost) PatternLayoutRace?.Invoke("resume-anchor");
#endif
                if (!bound) return true;
                await ResolveBoundRegion(region);
                return !completed.Task.IsCompleted;
            }
            catch (IOException error) when (fastPath == null && !recording && clock.SealedCount > 0)
            {
                // Keep the worker, sealed clips and confirmed crop. Retrying
                // must not record another window that moved into this area.
                if (compact)
                {
                    owner.PauseSharedScreen = null;
                    pauseRequested = false;
                    pauseKey?.Dispose();
                    pauseKey = null;
                    bar.Show();
                    bar.Activate();
                }
                toggle.Content = "继续";
                status.Text = "原窗口已变化 · 恢复后点继续，或停止并剪辑";
                boundWarning = error.Message;
                Hint(boundWarning);
                return false;
            }
        }

        async Task ReselectAudio(string reason, bool opened)
        {
            Volatile.Write(ref mediaSegment,null);
            windowsControls?.ReleaseProtection(bar);
            await child!.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
#if FLYPIN_STARTUP_OBSERVER
            WaylandAudioReconnect.RejectedWorker?.Invoke(child,reason);
#endif
            if (child.ExitCode != 3) throw new IOException("无法确认录屏组件退出状态。");
            child.Dispose();
            child = null;
            windowsJob?.Dispose();
            windowsJob = null;
            owner.PauseSharedScreen = null;
            pauseRequested = false;
            pauseKey?.Dispose();
            pauseKey = null;
            bar.Hide();
            if (opened)
            {
                // The input failed before store.Begin(). Never discard a
                // fragment if the worker and the UI disagree about that.
                if (Directory.EnumerateFileSystemEntries(session).Any(path =>
                    Path.GetFileName(path).EndsWith(".mkv",StringComparison.OrdinalIgnoreCase) ||
                    Path.GetFileName(path).EndsWith(".unconfirmed",StringComparison.OrdinalIgnoreCase)))
                    throw new IOException($"录制目录中已有片段，已保留工作目录 {session}");
                RecordingDraft.Cleanup(session,ink.Timeline);
            }
            if (ShareEnded() || completed.Task.IsCompleted) return;
            var retry = await Configure("请核对录音设备后重新开始。",settings,RecordingOptions.AudioFailure.AtStart(reason,source));
            if (retry == null) { completed.TrySetResult(null); return; }
            settings = retry;
            source = retry.Source;
            selectedAudio = retry.Audio;
            // Camera warm-up can already have failed before the first
            // audio stream opens. The new worker owns the next warning.
            cameraWarning.IsVisible = false;
            camera = retry.Camera;
            corner = retry.Corner;
            fastPath = retry.FastPath;
            // A new choice can change the recording mode and destination.
            session = NewSession();
            ink.Retake(session);
            showClicks = retry.Clicks;
            showCommands = retry.SupportsCommands;
            SetMode();
            if (!compact) bar.Show();
            await Start();
        }

        async Task Start(string? replacement = null)
        {
            // A camera can finish warming up before the replacement screen
            // grant is confirmed. Keep its state local until the take commits.
            string? pendingCameraState = null;
            int initialSizeGeneration = Volatile.Read(ref resizeGeneration);
            if (ShareEnded()) return;
            if (layoutLost || !SameLayout())
            {
                if (clock.SealedCount == 0) throw new IOException("屏幕布局已变化，请重新选择录屏区域。");
                OnLayout(true);
                return;
            }
            layoutInterrupted = false;
            if (compact)
            {
                if (monitor)
                {
                    owner.PauseSharedScreen = () => {
                        if (busy) pauseRequested = true;
                        else if (recording) Handle(false);
                    };
                }
                else pauseKey = owner.UseRecordingPause(bar, () => {
                    if (busy && !recording) pauseRequested = true;
                    else if (recording) Handle(false);
                });
                bar.Hide();
                await Task.Delay(250);
                if (completed.Task.IsCompleted) return;
                if (pauseRequested)
                {
                    pauseRequested = false;
                    owner.PauseSharedScreen = null;
                    pauseKey?.Dispose();
                    pauseKey = null;
                    if (child == null && !pausedForInput)
                    {
                        status.Text = monitor ? $"{region.Width} × {region.Height}" : "F8 暂停";
                        toggle.Content = "开始录制";
                        retake.IsVisible = false;
                    }
                    else Display();
                    await ShowController(true);
                    return;
                }
            }
            if (encoderLost && child != null) await QuitWorker();
            if (child == null)
            {
                var info = RecordingCommand(replacement ?? session,target,region,feed != null);
                if (replacement != null && source != 0) info.Environment["FLYPIN_REPLACING_AUDIO"]="1";
#if FLYPIN_WAYLAND_CAMERA_OBSERVER
                if (replacement != null && Environment.GetEnvironmentVariable("FLYPIN_RETAKE_RACE")=="1")
                    info.Environment["FLYPIN_TEST_DELAY_REPLACEMENT"]="1";
                if (replacement != null && Environment.GetEnvironmentVariable("FLYPIN_RETAKE_CAMERA")=="1")
                    info.Environment["FLYPIN_TEST_CAMERA_MISSING"]="1";
#endif
                if (camera != null)
                {
                    info.ArgumentList.Insert(2, "--pip");
                    info.ArgumentList.Insert(3, corner.ToString());
                    info.ArgumentList.Insert(4, "--camera");
                    info.ArgumentList.Insert(5, camera);
                    info.RedirectStandardError = true;
                }
                if (source > 0 && OperatingSystem.IsWindows())
                {
                    if (RecordingAvailability.Inspect(AppContext.BaseDirectory).Audio is string dll)
                        throw new IOException($"录音组件缺失，请修复 {dll} 或选择不录声音。");
                    info.RedirectStandardError = true;
                }
                if (source >= 2 || (source == 1 && OperatingSystem.IsLinux()))
                    info.RedirectStandardError = true;
                if (source > 0) info.ArgumentList.Insert(2, modes[source]);
                if (OperatingSystem.IsWindows())
                {
                    info.CreateNoWindow = true;
#if FLYPIN_DIAGNOSTICS
                    info.ArgumentList.Insert(2, windowsPattern ? "--windows-pattern" : "--windows");
#else
                    info.ArgumentList.Insert(2, "--windows");
#endif
                }
                else if (OperatingSystem.IsMacOS())
                {
                    int index = 2;
                    info.ArgumentList.Insert(index++, "--mac");
                    foreach (int number in new[] { area.X, area.Y, area.Width, area.Height, previewSize.Width, previewSize.Height })
                        info.ArgumentList.Insert(index++, number.ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
                else if (feed != null)
                {
                    info.ArgumentList.Insert(2, "--portal-window");
                    info.ArgumentList.Insert(3, feed.Address);
                }
                else if (!RecordingHost.Fixture) info.ArgumentList.Insert(2, "--x11");
                selectedAudio.Configure(info);
                sound.IsVisible = hasAudio && source > 0;
                if (muted) UpdateAudio();
                else
                {
                    sound.Content = source >= 2 ? "关闭麦克风" : labels[source];
                    ToolTip.SetTip(sound, labels[source]);
                }
                if (!await RecheckBound()) return;
                if (cast is WindowCast { CheckRecordingCrop:not null } shared)
                {
                    await feed!.VerifyRecordingBeforeLaunch();
                    if (completed.Task.IsCompleted || shared.Revoked.IsCancellationRequested) return;
                }
                windowsControls?.CheckBeforeRecording(bar);
#if FLYPIN_STARTUP_OBSERVER
                if (WaylandAudioReconnect.BeforeWorker is { } observe) await observe();
#endif
                child = Process.Start(info) ?? throw new IOException("录屏组件启动失败。");
                if (OperatingSystem.IsWindows()) windowsJob = WindowsRecordingJob.Attach(child);
                if (info.RedirectStandardError)
                {
#if FLYPIN_DIAGNOSTICS
                    bool peaks = OperatingSystem.IsMacOS() && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true"
                        && Environment.GetEnvironmentVariable("FLYPIN_TEST_PEAKS") == "1";
#else
                    bool peaks = false;
#endif
                    child.ErrorDataReceived += (sender, e) => {
                        if (peaks && (e.Data?.StartsWith("AUDIO_PEAKS ") == true ||
                            e.Data?.StartsWith("ScreenCaptureKit ") == true ||
                            e.Data?.StartsWith("Microphone underrun:") == true))
                            Console.Error.WriteLine(e.Data);
                        if (e.Data is "MONITOR_RETRY" or "MONITOR_DISCONNECTED" or "MONITOR_CONNECTED" or "MONITOR_CHANGED"
                            or "MIC_RETRY" or "MIC_DISCONNECTED" or "MIC_CONNECTED")
                        {
                            var segment = Volatile.Read(ref mediaSegment);
                            if (segment == null) return; // Late notification after sealing or cancelling a take.
                            Dispatcher.UIThread.Post(() => {
                                if (!ReferenceEquals(sender, child) || !ReferenceEquals(segment,mediaSegment) ||
                                    sealedRecording || completed.Task.IsCompleted) return;
                                if (e.Data.StartsWith("MONITOR_", StringComparison.Ordinal))
                                {
                                    routing = e.Data == "MONITOR_RETRY";
                                    outputLost = e.Data == "MONITOR_DISCONNECTED";
                                }
                                else micLost = e.Data is "MIC_DISCONNECTED" or "MIC_RETRY";
                                UpdateAudio();
                                // A live default stream can change routes without
                                // interruption. Losing PCM is different, even if
                                // the same default endpoint is already back.
                                if ((e.Data == "MIC_DISCONNECTED" && (source & 2) != 0) ||
                                    (e.Data == "MONITOR_DISCONNECTED" && (source & 1) != 0))
                                {
                                    lossPending = true;
#if FLYPIN_WAYLAND_CAMERA_OBSERVER
                                    if (e.Data=="MONITOR_DISCONNECTED") RegionPicker.ObserveMonitorLoss();
#endif
                                    if (recording && !busy) Handle(false);
                                    else liveQuestion?.Cancel();
                                }
                            });
                        }
                        if (e.Data is "CAMERA_LOST" or "CAMERA_CONNECTED" or "CAMERA_WAITING" or "CAMERA_DENIED" or "CAMERA_RESTRICTED")
                        {
                            var segment = Volatile.Read(ref mediaSegment);
                            if (segment == null) return;
                            Dispatcher.UIThread.Post(() => {
                                if (!ReferenceEquals(sender, child) || !ReferenceEquals(segment,mediaSegment) ||
                                    sealedRecording || completed.Task.IsCompleted) return;
                                if (replacement != null && session != replacement)
                                {
                                    pendingCameraState = e.Data;
#if FLYPIN_WAYLAND_CAMERA_OBSERVER
                                    if (Environment.GetEnvironmentVariable("FLYPIN_RETAKE_CAMERA")=="1")
                                        File.AppendAllText(Path.Combine(AppContext.BaseDirectory,"wayland-input.txt"),
                                            $"revoked candidate camera lost={e.Data == "CAMERA_LOST"} prior={cameraWarning.IsVisible}\n");
#endif
                                    return;
                                }
                                ApplyCameraStatus(e.Data);
                            });
                        }
                    };
                    child.BeginErrorReadLine();
                }
                child.StandardInput.AutoFlush = true;
                var welcome = await Expect("READY");
                if (welcome is "NO_AUDIO_DEVICE" or "NO_AUDIO_SERVICE")
                {
                    if (pausedForInput || CanRetryAudio()) { await StartUnavailable(); return; }
                    await ReselectAudio(welcome, false);
                    return;
                }
                if (replacement != null)
                {
                    if (welcome != "READY 0 0 0") throw new IOException("无法创建新的录制会话。");
                }
                else if (pausedForInput)
                {
                    if (welcome != $"READY {clock.SealedCount} {clock.SealedFrames} 0")
                        throw new IOException("已录片段发生变化，无法继续录制。");
                }
                // A new worker defaults to a live microphone. Restore the
                // user's mute before starting any audio source, including retakes.
                if (muted) await Expect("MUTED","mute");
                if (replacement == null) ink.Timeline.Attach();
            }
            if (!pausedForInput && hasAudio)
            {
                micLost = outputLost = false;
                UpdateAudio();
            }
            if (routing) { routing = false; UpdateAudio(); }
            if (feed != null)
            {
                bool verifyingSize = resized;
                try { await feed.PrepareClip(verifyingSize); }
                catch (WindowRecording.SizeChanged) when (CanWaitForSize())
                {
                    resized = true;
                    return;
                }
                catch (Exception ex) when (ShareEnded() && ex is IOException or OperationCanceledException) { return; }
                catch (IOException error) { Failed(error.Message); return; }
                if (completed.Task.IsCompleted || ShareEnded() || resized && !verifyingSize) return;
                if (verifyingSize)
                {
                    // Only an explicit retry can reach this point. The same
                    // live grant just yielded the original size and crop.
                    resized = false;
                    retake.IsEnabled = draw.IsEnabled = true;
                    SetMode();
                }
            }
            if (!await RecheckBound()) return;
            // Worker startup and anchor validation are asynchronous. Never
            // start a new segment on stale coordinates after either wait.
            if (ShareEnded()) return;
            if (layoutLost || !SameLayout())
            {
                if (clock.SealedCount == 0) throw new IOException("屏幕布局已变化，请重新选择录屏区域。");
                if (compact)
                {
                    owner.PauseSharedScreen = null;
                    pauseKey?.Dispose();
                    pauseKey = null;
                    bar.Show();
                }
                OnLayout(true);
                return;
            }
            windowsControls?.CheckBeforeRecording(bar);
            // Only after validating the source without any overlapping HWND.
            // F8 remains registered for the entire segment, visible or hidden.
            if (compact && OperatingSystem.IsWindows() && !windowsPattern && pauseKey!=null)
                windowsControls?.RevealProtected(bar);
            if (source != 0 || camera != null)
            {
                // A cancelled warm-up can report loss without ever reaching
                // Pause. Only failures of this new attempt should stop it.
                lossPending = false;
                Volatile.Write(ref mediaSegment,new object());
            }
            startingSegment = true;
            string reply;
            string startCommand = feed == null ? "start" : camera != null ? "start-camera" :
                source != 0 ? "start-audio" : "start";
#if FLYPIN_STARTUP_OBSERVER
            if (WaylandAudioReconnect.BeforeFirstStart is { } beforeStart) await beforeStart();
#endif
            try { reply = await Expect("RECORDING", startCommand); }
            finally { startingSegment = false; }
            bool permissionFailure = RecordingOptions.AudioFailure.Permission(reply) != null;
            if ((permissionFailure && !pausedForInput && clock.SealedCount == 0 && replacement == null) ||
                reply is "NO_MONITOR" or "NO_MICROPHONE" or "NO_WINDOWS_AUDIO")
            {
                await ReselectAudio(reply, true);
                return;
            }
            if (reply is "CAMERA_CANCELLED" or "AUDIO_CANCELLED")
            {
                Volatile.Write(ref mediaSegment,null);
                return; // Handle completes the normal grant-loss or resize path.
            }
            if (permissionFailure || reply is "NO_INPUT" or "EMPTY_START" or "UNCONFIRMED_START")
            {
                windowsControls?.ReleaseProtection(bar);
                await StartUnavailable(reply);
                if (layoutLost) OnLayout(true);
                return;
            }
            if (replacement != null)
            {
                // The first encoder frame can arrive after a grant has
                // ended, or contain cached pixels from before a resize.
                if (initialSizeGeneration != Volatile.Read(ref resizeGeneration)) resized = true;
                if (lossPending || resized || ShareEnded() || layoutInterrupted || layoutLost || completed.Task.IsCompleted)
                {
                    Volatile.Write(ref mediaSegment,null);
                    windowsControls?.ReleaseProtection(bar);
                    return;
                }
                // Commit only after the new worker acknowledged RECORDING.
                // Until then the clock, annotations and sealed clips still
                // describe the paused take and can go straight to the editor.
                RecordingDraft.Cleanup(session,ink.Timeline,repaired);
                repaired.Clear();
                session = replacement;
                clock.Reset();
                ink.Retake(session);
                ink.Timeline.Attach();
                pauseRequested = false;
                if (pendingCameraState != null) ApplyCameraStatus(pendingCameraState);
                AttachInline();
                SetMode();
            }
            if (pausedForInput)
            {
                denied = null;
                inputUnavailable = emptyStart = pausedForInput = encoderLost = false;
                if (!lossPending) { micLost = outputLost = false; UpdateAudio(); }
            }
            // Clear a stale reselect warning only after the worker accepted
            // the new segment. Keep any more recent, unrelated notice.
            if ((boundWarning != null && tips.Text == boundWarning) || tips.Text == unstableNotice) SetMode();
            boundWarning = null;
            clock.Start();
            recording = true;
            layoutInterrupted |= layoutLost;
            retake.IsVisible = fastPath == null;
            ArrangeActions(false);
            toggle.Content = "暂停";
            Display();
            timer.Start();
        }

        async Task<string> OpenOfflineWorker(bool sealedOnly = false)
        {
            var root = new DirectoryInfo(session);
            if (!root.Exists || root.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("无法访问原录制目录。");
            var info = RecordingCommand(session,target,region,true);
            // Keep the recovery worker off the desktop just like the live
            // worker. Its console must not take focus from Continue/Stop.
            info.CreateNoWindow = OperatingSystem.IsWindows();
            info.ArgumentList.Insert(2,sealedOnly ? "--export-sealed" : "--restore");
            info.Environment.Remove("FLYPIN_RESTORE_CAPABILITY");
            child = Process.Start(info) ?? throw new IOException("无法启动录屏恢复组件。");
            if (OperatingSystem.IsWindows()) windowsJob = WindowsRecordingJob.Attach(child);
            return await Expect("READY");
        }

        // Exit 4 means the encoder ended ahead of the pause protocol. Ask
        // the offline worker to inspect and rebuild just the current slot.
        // It acquires session.lock before inspection, keeps that lease through
        // editing/export and never opens the microphone or camera.
        async Task RepairEncoderExit()
        {
            status.Text = "编码器中断，正在恢复录制片段…";
            await child!.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));
            if (child.ExitCode != 4) throw new IOException("无法确认录制中断状态。");
            child.Dispose();
            child = null;
            windowsJob?.Dispose();
            windowsJob = null;
            var ready = await OpenOfflineWorker();
            var root = new DirectoryInfo(session);
            string slot = FormattableString.Invariant($"pending-{clock.SealedCount:D6}-");
            var files = root.GetFiles(slot+"*.part.mkv");
            if (ready != $"READY {clock.SealedCount} {clock.SealedFrames} 1" || files.Length != 1 ||
                files[0].Attributes.HasFlag(FileAttributes.ReparsePoint) || files[0].Length == 0)
                throw new IOException("无法唯一确认中断的片段。");
            var result = await Expect("RECOVERED","recover");
            // Use the actual repaired frame count. The last progress message
            // can predate a complete cluster and must not be used for timing.
            clock.Pause("PAUSED"+result["RECOVERED".Length..]);
            repaired.Add(files[0]);
        }
        bool recalling = false;
        async void RecallPausedController()
        {
            bool Available() => !busy && !recording && !sealedRecording && !completed.Task.IsCompleted &&
                bar.IsVisible && bar.IsEnabled && !bar.OwnedWindows.Any(w => w.IsVisible) && liveQuestion == null;
            if (recalling || !Available()) return;
            recalling = true;
            try
            {
                if (bar.WindowState == WindowState.Minimized) bar.WindowState = WindowState.Normal;
                bar.Activate();
                // A second process cannot pass an activation token on every
                // Wayland desktop. Remap the same paused surface if needed.
                await Task.Delay(150);
                if (!Available()) return;
                if (!bar.IsActive)
                {
                    bar.Hide();
                    await ShowController(true);
                }
                else if (pausedPanel != null)
                    await monitorLayer!.PositionControls(bar);
            }
            catch (InvalidOperationException ex)
            {
                if (!completed.Task.IsCompleted) owner.Report(ex.Message);
            }
            finally { recalling = false; }
        }
        async Task ShowController(bool activate)
        {
            if (pausedPanel != null) pausedPanel.Opacity = 0;
            try
            {
                bar.Show();
                if (activate) bar.Activate();
                if (pausedPanel != null) await monitorLayer!.PositionControls(bar);
            }
            finally
            {
                // Keep Stop and Save available even if the extension disappears.
                if (pausedPanel != null) pausedPanel.Opacity = 1;
            }
        }

        async Task Pause()
        {
            Volatile.Write(ref mediaSegment,null);
            pausedForInput = lossPending && fastPath == null;
            lossPending = false;
            timer.Stop();
            status.Text = "正在处理录制片段…";
            var reply = await Expect("PAUSED", child!.HasExited ? null : "pause");
            if (reply == "NO_STABLE_SCREEN")
            {
                child.Dispose();
                child = null;
                windowsJob?.Dispose();
                windowsJob = null;
                repaired.Add(RecordingDraft.KeepUnconfirmed(session,clock.SealedCount));
                clock.CancelUnconfirmedSegment();
                pausedForInput = layoutInterrupted = true;
                encoderLost = false;
                Hint(unstableNotice);
            }
            else if (reply == "INTERRUPTED")
            {
                await RepairEncoderExit();
                encoderLost = pausedForInput = true;
            }
            else clock.Pause(reply);
            recording = false;
            windowsControls?.ReleaseProtection(bar);
            ink.Timeline.Pause(clock.Frame);
            if (compact)
            {
                owner.PauseSharedScreen = null;
                pauseRequested = false;
                pauseKey?.Dispose();
                pauseKey = null;
                await ShowController(true);
            }
            if (layoutLost) windowsControls?.RecoverPosition(bar,true);
            toggle.Content = "继续";
            ArrangeActions(true);
            if (pausedForInput) UpdateAudio();
            Display();
        }

        Task QuitWorker() => CloseWorker(false);

        async Task CloseWorker(bool abandoning)
        {
            if (child == null) return;
            // Revocation also closes the feed socket. The temporary worker
            // may exit before the toolbar can send its quit command.
            try
            {
                if (!child.HasExited) await child.StandardInput.WriteLineAsync("quit");
            }
            catch (IOException) when (abandoning) { }
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            if (!abandoning && child.ExitCode != 0) throw new IOException("录制组件未正常退出，已有片段可从保存目录恢复。");
            child.Dispose();
            child = null;
            windowsJob?.Dispose();
            windowsJob = null;
        }

        async Task ConfirmChange(bool discard)
        {
            if (child == null && !pausedForInput)
            {
                if (discard) completed.TrySetResult(null);
                return;
            }
            if (resized && !(discard && CanWaitForSize())) return;
            string question = discard
                ? fastPath != null ? "放弃本次快速录制？" : "放弃本次录制及所有片段？"
                : "从头录制并放弃前面的片段？";
            var prompt = SaveWindow.RecordingQuestion(bar,discard ? "退出录屏" : "重新录制",question);
            // Keep the same live segment until Yes. A compact bar can cover
            // the captured area, so its separate dialog needs its own exclusion.
            // A paused Portal take still owns its grant. Invalidate an open
            // question on revocation, but let the user explicitly discard the
            // retained take in a new question after the grant has ended.
            bool watchGrant = cast != null && !ShareEnded();
            bool shieldPause = recording && compact && windowsControls?.ProtectQuestion(prompt) != true;
            bool saveOnCancel = shieldPause && lossPending && fastPath != null;
            if (shieldPause) await Pause();
            bool accepted;
            if (recording || watchGrant)
            {
                if (ShareEnded() || child?.HasExited == true ||
                    recording && (lossPending || layoutInterrupted || resized)) return;
                using var interrupted = new CancellationTokenSource();
                liveQuestion = interrupted;
                try
                {
                    accepted = await RecordingRetake.Confirm(bar,prompt,interrupted.Token);
                    if (interrupted.IsCancellationRequested || ShareEnded() || child?.HasExited == true) return;
                }
                finally { liveQuestion = null; }
            }
            else accepted = await RecordingRetake.Confirm(bar,prompt);
            if (completed.Task.IsCompleted || ShareEnded() && !discard || resized && !(discard && CanWaitForSize())) return;
            if (!accepted)
            {
                // Cancel keeps this take. A failed quick capture has no
                // resume button, so finish the recovered take as usual.
                if (saveOnCancel || ((encoderLost || layoutInterrupted) && fastPath != null)) await FinishAndReport(true);
                else if (shieldPause && !resized && !pausedForInput && !layoutInterrupted && !layoutLost)
                {
                    status.Text = "正在处理录制片段…";
                    await Start();
                }
                return;
            }
            if (recording) await Pause();
            if (completed.Task.IsCompleted || !discard && (ShareEnded() || resized)) return;
            if (!discard && (layoutLost || !SameLayout())) { OnLayout(true); return; }
            status.Text = "正在处理录制片段…";
            await QuitWorker();
#if CLASSIC_NATIVE && FLYPIN_DIAGNOSTICS
            if (windowsPattern && !discard) PatternLayoutRace?.Invoke("retake");
#endif
            if (!discard && ShareEnded()) { pausedForInput = true; return; }
            if (!discard && (layoutLost || !SameLayout()))
            {
                // A layout event during worker shutdown must not destroy
                // the take before a replacement can even be started.
                pausedForInput = layoutInterrupted = true;
                encoderLost = false;
                OnLayout(true);
                return;
            }
            if (discard)
            {
                RecordingDraft.Cleanup(session,ink.Timeline,repaired);
                repaired.Clear();
                completed.TrySetResult(null);
                return;
            }
            var replacement = NewSession();
            pausedForInput = true;
            encoderLost = lossPending = false;
            try { await Start(replacement); }
            catch (IOException) when (session != replacement && ShareEnded())
            {
                // The shared source can close before the worker replies.
                // Handle will expose Stop and edit for the previous take.
            }
            finally
            {
                if (session != replacement && !completed.Task.IsCompleted)
                {
                    // A retry cancelled by a resize, revoked share or failed
                    // input must not leave a worker bound to the empty take.
                    await CloseWorker(true);
                    RecordingDraft.RemoveUncommittedTake(replacement);
                    bool inputInterrupted = lossPending;
                    lossPending = false;
                    owner.PauseSharedScreen = null;
                    pauseRequested = false;
                    pauseKey?.Dispose();
                    pauseKey = null;
                    if (!bar.IsVisible) await ShowController(true);
                    if (inputInterrupted) Display();
                    if (layoutInterrupted || layoutLost)
                    {
                        // OnLayout deferred the move while the candidate was
                        // starting. The paused take now owns the toolbar again.
                        windowsControls?.RecoverPosition(bar,layoutLost);
                        Display();
                    }
                }
            }
        }

        async Task<string?> Finish()
        {
            sealedRecording = true;
            string? path;
            if (fastPath != null)
            {
                status.Text = "正在保存 MP4…";
                var reply = await Expect("EXPORTED",ink.Timeline.HasInk ? "export-ink-fast" : "export-fast");
                string label = reply.Split(' ').Last() switch
                {
                    "h264_nvenc" => "NVIDIA NVENC",
                    "h264_qsv" => "Intel Quick Sync",
                    "h264_amf" => "AMD AMF",
                    "h264_videotoolbox" => "Apple VideoToolbox",
                    "libx264" => "软件编码 x264",
                    _ => "MP4"
                };
                Hint(label);
                encoderSelected?.Invoke(label);
                path = fastPath;
                await QuitWorker();
                await Task.Run(() => File.Move(Path.Combine(session,"output.mp4"),path,overwrite:false));
                RecordingDraft.VerifyOutput(path);
            }
            else
            {
                var draft = new RecordingDraft(session,region.Size,clock.Frame,source > 0,ink.Timeline.HasInk,folder);
                bar.Hide();
                return await draft.FinishEditing(owner,ink.Timeline,QuitWorker,repaired);
            }
            if (!pendingStart) RecordingDraft.Cleanup(session,ink.Timeline,repaired);
            return path;
        }

        async Task FinishAndReport(bool interrupted)
        {
            var saved = await Finish();
            if (interrupted && saved != null)
            {
                // The file has already been published. A closing owner must
                // not turn a successful recovery into a failed export.
                // The quick path may seal before the layout callback.
                if (macDisplays != null && !layoutInterrupted)
                {
                    try
                    {
                        // Avalonia may still cache the removed display while the movie is sealed.
                        var active = MacPointer.ActiveDisplays();
                        layoutInterrupted = macDisplays.Any(d => d == area) && active.Length > 0 && !active.Contains(area)
                            || !SameLayout();
                    }
                    catch (InvalidOperationException) { /* Keep the confirmed encoder notice. */ }
                }
                string message = pendingStart ? "续录中断。已保存此前片段。未确认的续录原件已保留，请在工作台选择 MP4 所在目录，点击“恢复录屏”检查。"
                    : ShareEnded() ? "共享已结束。已保存仍可读取的画面和声音。"
                    : resized && encoderLost ? "共享画面尺寸已改变，编码器中断。已保存仍可读取的画面和声音。"
                    : resized ? "共享画面尺寸已改变。已保存仍可读取的画面和声音。"
                    : layoutInterrupted ? "屏幕布局已变化。已保存仍可读取的画面和声音。"
                    : "录制设备或编码器中断。已保存仍可读取的画面和声音。";
                try { await owner.ShowClassicMessage(bar,"快速 MP4",message); }
                catch (InvalidOperationException) { owner.Report(message); }
            }
            completed.TrySetResult(saved);
        }

        async void Handle(bool done, bool changeMic = false, bool drawAfterPause = false, bool restart = false, bool discard = false)
        {
            if (busy || completed.Task.IsCompleted || (pendingStart || layoutLost) && clock.SealedCount > 0 && !recording && !done && !discard) return;
            if (ShareEnded() && !done && !discard && (!recording || changeMic || restart || drawAfterPause)) return;
            busy = true;
            UpdateCameraHint();
            sampler.Stop();
            compactPrompts?.ClearLiveCues();
            content.IsEnabled = false;
            // A microphone command does not change the shared window or its
            // timeline. Keep the separate board and its pending gesture alive.
            if (!changeMic || cast == null || monitor)
                ink.Transition(true, recording);
            try
            {
                // The recorder sees desktop ink before RECORDING is acknowledged
                // and until PAUSED. Disable drawing without removing committed
                // strokes from these frames. Shared monitors use a separate track.
                inline?.Suspend(true,keepMarks: cast == null && !layoutLost && !restart && !discard &&
                    (recording || !done) && !windowsPattern && !RecordingHost.Fixture);
                if (restart || discard) { await ConfirmChange(discard); return; }
                if (changeMic)
                {
                    if (!CanChangeMic()) return;
                    if (child != null) await Expect(muted ? "UNMUTED" : "MUTED", muted ? "unmute" : "mute");
                    muted = !muted;
                    UpdateAudio();
                    return;
                }
                bool interrupted = recording && lossPending && fastPath != null;
                if (recording) await Pause();
                else if (!done)
                {
                    status.Text = clock.SealedCount > 0 ? "正在处理录制片段…" : "准备录制…";
                    await Start();
                }
                else status.Text = "正在处理录制片段…";
                interrupted |= !recording && (encoderLost || layoutInterrupted || (resized || ShareEnded()) && clock.SealedCount > 0) && fastPath != null;
                if (!done && !interrupted) return;
                inline?.Suspend(true);
                if (child == null && !pausedForInput) { completed.TrySetResult(null); return; }
                await FinishAndReport(interrupted);
            }
            catch (Exception ex) { Failed(ex.Message); }
            finally
            {
                busy = false;
                ink.Transition(false, recording);
                content.IsEnabled = true;
                UpdateCameraHint();
                // A shared monitor is composited with its time-stamped ink track.
                // Never capture the overlay a second time on the live stream.
                if (!completed.Task.IsCompleted) inline?.Suspend(layoutLost || ShareEnded() || monitorLayer!=null &&
                    (recording || resized || !monitorLayer.Matches(bar)));
                if (cast == null && recording && !layoutInterrupted && !ShareEnded() && showClicks && !completed.Task.IsCompleted)
                    sampler.Start(showCommands ? actual : null);
                sound.IsEnabled = CanChangeMic();
                bool closeRequested = closeDuringSharedStart;
                closeDuringSharedStart = false;
                if (ShareEnded() && !completed.Task.IsCompleted) StopForRevocation();
                else if (closeRequested && !completed.Task.IsCompleted)
                    Dispatcher.UIThread.Post(() => Handle(false, discard:true));
                else if (resized && !completed.Task.IsCompleted)
                    Dispatcher.UIThread.Post(() => { if (resized) StopForResize(); });
                else if (recording && (pauseRequested || lossPending || layoutInterrupted) && !completed.Task.IsCompleted)
                    Dispatcher.UIThread.Post(() => { if (recording && (pauseRequested || lossPending || layoutInterrupted)) Handle(false); });
                else if (drawAfterPause && !recording && !completed.Task.IsCompleted) OpenBoard();
            }
        }
        void OpenBoard()
        {
            if (busy || completed.Task.IsCompleted || ShareEnded()) return;
            try
            {
                if (recording && !ink.CanDrawLive(bar)) { Handle(false, drawAfterPause: true); return; }
                ink.Open(bar, showClicks && !ShareEnded() && !layoutInterrupted,
                    monitorLayer != null ? inline?.Overlay : null);
            }
            catch (Exception e)
            {
                status.Text = "无法打开标注";
                ToolTip.SetTip(draw, e.Message);
            }
        }
        using var revocation = cast?.Revoked.Register(() => Dispatcher.UIThread.Post(StopForRevocation));
        retake.Click += (_, _) => Handle(false, restart: true);
        draw.Click += (_, _) => OpenBoard();
        sound.Click += (_, _) => Handle(false, true);
        toggle.Click += (_, _) => Handle(false);
        finish.Click += (_, _) => Handle(true);
        close.Click += (_,_) => Handle(false, discard:true);
        bar.Closing += (_, e) =>
        {
            if (completed.Task.IsCompleted) return;
            e.Cancel = true;
            if (startingSegment && feed != null && (camera != null || source != 0))
            {
                closeDuringSharedStart = true;
                return;
            }
            Dispatcher.UIThread.Post(() => Handle(false, discard:true));
        };
        try
        {
            if (monitor) owner.RecallRecordingControls = RecallPausedController;
            if (windowsControls != null) owner.Screens.Changed += LayoutChanged;
            if (windowsControls != null && x11Layout?.Supported == true)
            {
                randr = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
                randr.Tick += CheckRandR;
                randr.Start();
            }
            status.Text = "准备录制…";
            await ShowController(false);
            if (windowsControls != null) bar.Position = position;
            // Pattern fixtures can prepare a cue at frame zero just as the
            // prior toolbar did. No input devices are opened in this mode.
            if (windowsPattern && settings.PreparePattern != null) await settings.PreparePattern();
#if CLASSIC_NATIVE && FLYPIN_DIAGNOSTICS
            if (windowsPattern) PatternDisplayLost = OnLayout;
            if (windowsPattern) EndPatternEncoder = async discardAtExit =>
            {
                if (!recording || busy || child == null) throw new IOException("Pattern worker is not recording");
                busy = true;
                try
                {
                    await Expect("ENDING","test-end-encoder");
                    if (discardAtExit) await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                }
                finally { busy = false; }
                if (discardAtExit) Handle(false, discard:true);
            };
            if (windowsPattern) DropPatternInput = async microphone =>
            {
                if (!recording || busy || child == null) throw new IOException("Pattern worker is not recording");
                busy = true;
                var stopped = Environment.GetEnvironmentVariable("FLYPIN_TEST_STOPPED_STREAM") == "1";
                var command = (microphone ? "test-mic-" : "test-output-") + (stopped ? "stopped" : "off");
                if (!microphone && Environment.GetEnvironmentVariable("FLYPIN_RECORD_LOSS") is "output-fallback" or "quick-fallback")
                    command = "test-output-stopped-B";
                try { await Expect("ROUTE", command); }
                finally
                {
                    busy = false;
                    if (recording && lossPending) Handle(false);
                }
            };
#endif
            Handle(false);
            return await completed.Task;
        }
        finally
        {
#if CLASSIC_NATIVE && FLYPIN_DIAGNOSTICS
            if (windowsPattern) { DropPatternInput = null; EndPatternEncoder = null; PatternDisplayLost = null; PatternLayoutRace = null; }
#endif
            if (monitor) owner.RecallRecordingControls = null;
            randr?.Stop();
            if (windowsControls != null) owner.Screens.Changed -= LayoutChanged;
            sampler.Stop();
            timer.Stop();
            owner.PauseSharedScreen = null;
            pauseKey?.Dispose();
            windowsJob?.Dispose();
            if (child != null)
            {
                if (!child.HasExited)
                {
                    if (windowsJob == null) child.Kill();
                    await child.WaitForExitAsync();
                }
                child.Dispose();
            }
            compactPrompts?.ReleaseOverlay();
            inline?.Dispose();
            bar.Close();
        }
    }

#if CLASSIC_NATIVE && FLYPIN_DIAGNOSTICS
    internal static Action<string>? PatternLayoutRace { get; set; }
    internal static Action<bool>? PatternDisplayLost { get; private set; }
    internal static Func<bool,Task>? EndPatternEncoder { get; private set; }
    internal static Func<bool,Task>? DropPatternInput { get; private set; }
    internal static Func<bool>? RefusePatternResume { get; set; }
#endif
}
