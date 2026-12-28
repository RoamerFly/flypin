using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace FlyPin.Desktop;

internal static class RecordingToolbar
{
    internal static string Backend => Path.Combine(AppContext.BaseDirectory, "env", "recorder",
        OperatingSystem.IsWindows() ? "FlyPin.Recording.exe" : "FlyPin.Recording");
    internal static string? MissingWindowsComponent() => OperatingSystem.IsWindows()
        ? RecordingAvailability.Inspect(AppContext.BaseDirectory).Missing : null;

    internal static bool Available => RecordingAvailability.Inspect(AppContext.BaseDirectory).CanRecord;

    internal static async Task<string?> Run(SaveWindow owner, PixelRect area, PixelRect region, double scale, string folder,
        IRecordingCast? cast, SkiaSharp.SKBitmap frame, bool windowsPattern, Action<string>? encoderSelected = null)
    {
        var availability = await RecordingAvailability.InspectForRecordingAsync(AppContext.BaseDirectory);
        if (availability.Missing is string missing)
            throw new IOException($"录屏组件缺失或不可用 {missing}，请检查与修复组件。");
        if (!availability.CanRecord || DesktopCapture.UsesPortal != (cast != null) || region.Width < 2 || region.Height < 2)
            throw new IOException("请重新选择录屏区域。");
        var target = new PixelRect(area.X + region.X, area.Y + region.Y, region.Width, region.Height);
        var previewSize = new PixelSize(frame.Width, frame.Height);
        bool fixture = RecordingHost.Fixture && Environment.GetEnvironmentVariable("FLYPIN_XVFB_CAMERA") == "1";
        var namedDevices = windowsPattern ? null : OperatingSystem.IsWindows() && !fixture && region.Width >= 64 && region.Height >= 48
            ? await CameraDevices.WindowsList(Path.Combine(AppContext.BaseDirectory, "env", "bin", "ffmpeg.exe"))
            : OperatingSystem.IsMacOS() && availability.Camera == null && !fixture && region.Width >= 64 && region.Height >= 48
            ? await CameraDevices.MacList(Path.Combine(AppContext.BaseDirectory, "env", "recorder", "FlyPin.Camera"))
            : null;
        string[] cameras = windowsPattern ? [] : fixture ? ["fixture"] : namedDevices?.Keys.ToArray() ?? CameraDevices.List();
        bool hasCamera = cameras.Length > 0 && region.Width >= 64 && region.Height >= 48;
        var choices = new List<string> { "关闭画中画" };
        foreach (var camera in cameras)
        {
            string label = fixture ? "测试视频" : namedDevices?[camera] ?? Path.GetFileName(camera).Replace("-video-index0", "");
            if (namedDevices != null && namedDevices.Values.Count(value => value == label) > 1)
                label += $" ({Array.IndexOf(cameras, camera) + 1})";
            foreach (string corner in new[] { "右下", "左下", "右上", "左上" })
                choices.Add($"{corner} · {label}");
        }
        int barWidth = hasCamera ? 746 : 596;
        int barHeight = cast?.HideRecordingControls == true ? 130 : 100;
        var placement = cast == null ? ScrollToolbar.Placement(area,target,scale,barWidth,barHeight) : null;
        if (cast?.Monitor?.Match(owner.Screens.All.Select(s => (s.Bounds,s.Scaling))) is { } monitorScreen &&
            CastMonitor.Map(monitorScreen.Area,previewSize,region) is PixelRect mapped)
            placement = ScrollToolbar.Placement(monitorScreen.Area,mapped,monitorScreen.Scale,barWidth,barHeight);
        var pip = new ComboBox { Width = 138, IsVisible = hasCamera, SelectedIndex = 0,
            Background = Brushes.White, Foreground = Brush.Parse("#153631"),
            ItemsSource = choices };
        pip.SelectedIndex = 0;
        ToolTip.SetTip(pip, fixture ? "测试视频位置 · 不访问摄像头" : "选择摄像头与位置，开始录制时打开，暂停时关闭");
        bool monitor = cast?.HideRecordingControls == true;
        bool compact = OperatingSystem.IsMacOS() || monitor || (cast == null && placement == null);
        var position = placement ?? area.Position;
        GlobalShortcut? pauseKey = null;
        bool hasAudio = cast != null ? RecordingHost.PortalAudio :
            !RecordingHost.Fixture ? OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() || RecordingHost.LocalAudio :
            Environment.GetEnvironmentVariable("PULSE_SINK") == "flypin_test" &&
            Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is string runtime &&
            Environment.GetEnvironmentVariable("PULSE_SERVER") == $"unix:{runtime}/pulse/native";
        var issue = hasAudio && OperatingSystem.IsLinux()
            ? await Task.Run(() => RecordingHost.CheckAudioTools(true)) : null;
        if (issue != null && issue.Tool != "pacat") hasAudio = false;
        bool audioMissing = OperatingSystem.IsWindows() && availability.Audio != null;
        bool micMissing = OperatingSystem.IsMacOS() && availability.Audio != null;
        string[] labels = audioMissing ? ["不录声音"] : issue?.Tool == "pacat" || micMissing ? ["不录声音", "系统声音"] :
            ["不录声音", "系统声音", "麦克风", "系统和麦克风"];
        string[] modes = ["", "--monitor", "--mic", "--mix"];
        var source = new ComboBox { Width = 138, ItemsSource = labels, SelectedIndex = 0,
            Background = Brushes.White, Foreground = Brush.Parse("#153631"), IsVisible = hasAudio, IsEnabled = !audioMissing };
        ToolTip.SetTip(source, OperatingSystem.IsWindows() ? "系统声音默认跟随播放设备。选择声源后，可点“声音设备”指定输出或麦克风。" :
            OperatingSystem.IsMacOS() ? "系统声音包括其他应用播放的声音。按 F8 暂停后可切换麦克风静音。" : cast == null ? "录音来源 · 开始后可切换麦克风静音" :
            "系统声音包含默认输出设备播放的所有应用声音。麦克风可在录制时静音。");
        var sound = new Button { Width = 138, IsVisible = false, HorizontalContentAlignment = HorizontalAlignment.Center };
        var selectedAudio = new RecordingAudioSelection();
        bool muted = false, micLost = false, outputLost = false, routing = false;
        void UpdateAudio()
        {
            bool withMic = source.SelectedIndex >= 2;
            string action = muted ? "开启麦克风" : "关闭麦克风";
            sound.Content = routing && !micLost
                ? !withMic ? "重试系统声" : muted ? "重试系统声·开麦" : "重试系统声·关麦"
                : outputLost
                ? micLost ? "双路断开" : !withMic ? "系统声断开" : muted ? "系统声断开·开麦" : "系统声断开·关麦"
                : micLost ? "麦克风断开" : withMic ? action : labels[source.SelectedIndex];
            sound.Background = Brush.Parse(muted || micLost || outputLost || routing ? "#FFDDD2" : "#EDF3F2");
            var details = new List<string>();
            if (routing) details.Add("暂时无法确认播放设备，正在重试。请检查系统声音。");
            if (outputLost) details.Add(selectedAudio.Output == null ? "系统声音断开，正在重试默认播放设备。"
                : "系统声音断开，请检查所选播放设备的连接。");
            if (micLost) details.Add(OperatingSystem.IsMacOS()
                ? "检查麦克风连接，暂停后继续录制可重试。"
                : "麦克风断开，正在重试原设备。请检查连接和权限。");
            if (withMic) details.Add("点击" + action + "。");
            ToolTip.SetTip(sound, details.Count > 0 ? string.Join("\n", details) : labels[source.SelectedIndex]);
        }
        var status = new TextBlock { Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center,
            FontSize = 14, Width = hasAudio ? 92 : 242, Text = compact && !monitor ? "F8 暂停" : $"{region.Width} × {region.Height}" };
        string? audioNotice = issue != null ? (hasAudio ? "" : "仅录画面 · ") + issue.Notice :
            !hasAudio && OperatingSystem.IsLinux() ? "仅录画面 · 音频服务不可用" : null;
        var statusArea = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { status } };
        if (audioNotice != null)
        {
            statusArea.Children.Add(new TextBlock { Text = audioNotice, FontSize = 12,
                Foreground = Brush.Parse("#FFE0A3") });
            ToolTip.SetTip(statusArea, issue?.Tool == null
                ? "请检查本地 PulseAudio 或 PipeWire 音频服务，然后重新打开录屏工具栏。"
                : $"请安装或修复 {issue.Tool} 及其依赖库，然后重新打开录屏工具栏。" +
                  (issue?.Tool == "pacat" ? "当前可以录制系统声音，麦克风暂不可用。" : "当前可以无声录制。"));
        }
        bool canSample = cast == null && !windowsPattern && !RecordingHost.Fixture &&
            (OperatingSystem.IsMacOS() || OperatingSystem.IsWindows() || RecordingHost.LocalX11);
        var clicks = new Button { Content = "点击圈 · 关", FontSize = 12, Width = 90, Height = 21, MinHeight = 0,
            Padding = new(0), HorizontalAlignment = HorizontalAlignment.Left,
            HorizontalContentAlignment = HorizontalAlignment.Center, IsVisible = canSample };
        const string clickHelp = "在成片中标出选区内的鼠标点击，仅本次录制生效。快捷键提示可在标注面板手动插入。";
        ToolTip.SetTip(clicks, clickHelp);
        var fast = new CheckBox { Content = new TextBlock { Text = "快速 MP4", Foreground = Brushes.White } };
        ToolTip.SetTip(fast, "保存时优先使用硬件编码，失败后用软件编码。录制片段仍可恢复。");
        var retake = new Button { Content = "重录…", IsVisible = false, MinHeight = 0,
            Padding = new Thickness(12, 3), VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(retake, "保留已有片段并重新设置录制选项");
        var devices = new Button { Content = "声音设备…", IsVisible = false, MinHeight = 0,
            Padding = new Thickness(10, 3), VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(devices, "为本次录制选择声音设备，默认沿用系统设置");
        string? audioWarning = availability.Audio == null ? null :
            (availability.AudioManifestUnavailable ? "清单缺失或损坏" : audioMissing ? "录音组件缺失或损坏" : "麦克风组件缺失或损坏") +
            (audioMissing ? " · 可修复或静音录制" : " · 仍可录系统声");
        var guide = new TextBlock { Text = audioWarning ?? (availability.Camera != null ? "画中画组件不可用" :
            canSample ? "点击圈仅本次有效" : "点击和按键提示可从标注插入"),
            VerticalAlignment = VerticalAlignment.Center, FontSize = 12,
            Foreground = Brush.Parse(audioWarning == null ? "#C5E4DB" : "#FFE0A3") };
        if (availability.Audio != null)
        {
            string repair = micMissing ? "请重新安装完整的 FlyPin.app 以修复麦克风录制。" :
                availability.AudioManifestUnavailable ? "请重新完整解压便携包或修复安装。" :
                "请返回主窗口使用“检查与修复组件”，修复后重新打开录屏工具栏。";
            ToolTip.SetTip(guide, $"{availability.Audio} 缺失或损坏。{repair}");
        }
        else if (availability.Camera != null)
            ToolTip.SetTip(guide, $"请返回主窗口检查与修复组件 {availability.Camera}。");
        var options = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14,
            Height = 34, Margin = new Thickness(16, 0, 16, 6), Children = { fast, clicks, devices, retake, guide } };
        var toggle = new Button { Content = "开始录制", Width = 112, HorizontalContentAlignment = HorizontalAlignment.Center,
            Background = Brush.Parse("#A1F0D4"), Foreground = Brush.Parse("#0A4037") };
        var finish = new Button { Content = "取消", Width = 100, HorizontalContentAlignment = HorizontalAlignment.Center };
        var draw = new Button { Content = "标注", Width = 70, HorizontalContentAlignment = HorizontalAlignment.Center };
        ToolTip.SetTip(draw, "画笔、形状、序号、点击圈和快捷键提示。没有空位时会先暂停录制。");
        var cameraWarning = new TextBlock { Text = "摄像头不可用", Foreground = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center, IsVisible = false };
        ToolTip.SetTip(cameraWarning, "主画面继续录制。检查权限和连接，暂停后继续录制可重试。");
        var grip = new Border { Background = Brushes.Transparent, Child = statusArea };
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12,
            Margin = new Thickness(16,0), VerticalAlignment = VerticalAlignment.Center,
            Children = { grip, source, sound, toggle, finish, pip, cameraWarning, draw } };
        panel.Height = 60;
        var hint = new TextBlock {
            Text = "录制时控制栏将隐藏。再次打开 FlyPin 或用截图快捷键暂停后，可标注或保存。",
            Foreground = Brushes.White, FontSize = 12, Margin = new Thickness(16, 0, 12, 10)
        };
        var bar = new Window { Title = audioNotice == null ? "FlyPin 区域录屏" : "FlyPin 区域录屏 · " + audioNotice, Width = barWidth, Height = barHeight,
            WindowDecorations = WindowDecorations.None, CanResize = false,
            Topmost = true, Background = Brush.Parse("#173E3B"), Content = new StackPanel { Children = { panel, options, hint } } };
        hint.IsVisible = monitor;
        if (cast == null || placement.HasValue) bar.Position = position;
        if (cast != null) ScrollToolbar.EnableMove(bar,grip);
        var clock = new RecordingClock(TimeProvider.System);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        var completed = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        string NewSession() => Path.Combine(folder, ".FlyPin-" + Guid.NewGuid().ToString("N"));
        string session = NewSession();
        void Failed(string message) => completed.TrySetException(new IOException(message +
            (Directory.Exists(session) ? $" 未完成的录屏可从保存目录恢复。{session}" : "")));
        using var revocation = cast?.Revoked.Register(() => Failed("窗口共享已结束。"));

        IDisposable? windowsJob = null;
        Process? child = null;
        bool busy = false, recording = false, pauseRequested = false;
        bool CanSelectOutput() => source.SelectedIndex is 1 or 3 && !OperatingSystem.IsMacOS();
        bool CanSelectMic() => source.SelectedIndex is 2 or 3;
        void RefreshDevices()
        {
            devices.IsVisible = child == null && hasAudio && !audioMissing && !windowsPattern && !RecordingHost.Fixture &&
                (CanSelectOutput() || CanSelectMic());
            var choice = selectedAudio.ForMode(CanSelectOutput(), CanSelectMic());
            devices.Content = choice.Output == null && choice.Mic == null ? "声音设备…" : "已选设备…";
        }
        source.SelectionChanged += (_, _) => RefreshDevices();
        devices.Click += async (_, _) =>
        {
            if (busy || child != null || completed.Task.IsCompleted) return;
            busy = true;
            panel.IsEnabled = options.IsEnabled = false;
            devices.Content = "正在读取…";
            try
            {
                selectedAudio = await RecordingAudioPicker.Choose(owner, bar, selectedAudio,
                    CanSelectOutput(), CanSelectMic()) ?? selectedAudio;
            }
            catch (Exception error)
            {
                guide.Text = "无法列出声音设备";
                ToolTip.SetTip(guide, error.Message);
            }
            finally
            {
                busy = false;
                panel.IsEnabled = options.IsEnabled = true;
                RefreshDevices();
            }
        };
        bool resized = false;
        Action? resizeCallback = null;
        WindowRecording? feed = null;
        await using var feedLifetime = cast == null ? null : new WindowRecording(cast, frame, region, Failed,
            () => Dispatcher.UIThread.Post(() => resizeCallback?.Invoke()));
        feed = feedLifetime;
        using var ink = new RecordingInkController(owner, session, clock, feed, monitor,
            windowsPattern || RecordingHost.Fixture, target, region, frame);
        bool showClicks = false;
        using var sampler = new DesktopCapture.RecordingClicks(area, region, previewSize,
            (point, right) => ink.Timeline.Insert(clock.Frame, point, right, null),
            message => {
                showClicks = false;
                clicks.Content = "点击圈 · 异常";
                clicks.Background = Brush.Parse("#FFE0A3");
                ToolTip.SetTip(clicks, message + " 点击重试。");
            });
        clicks.Click += (_, _) =>
        {
            if (busy || !canSample) return;
            showClicks = !showClicks;
            clicks.Content = showClicks ? "点击圈 · 开" : "点击圈 · 关";
            clicks.Background = Brush.Parse(showClicks ? "#A1F0D4" : "#EDF3F2");
            clicks.Foreground = Brush.Parse("#0A4037");
            ToolTip.SetTip(clicks, clickHelp);
            if (showClicks && recording) sampler.Start();
            else sampler.Stop();
        };
        resizeCallback = StopForResize;
        frame.Dispose();
        void StopForResize()
        {
            if (completed.Task.IsCompleted) return;
            resized = true;
            if (busy) return;
            if (recording) Handle(false);
            else Failed("共享画面尺寸已改变，请重新选择录制区域。");
        }
        void Display()
        {
            status.Text = (recording ? "● " : "Ⅱ ") + clock.Display();
        }
        timer.Tick += (_, _) =>
        {
            if (!busy && child?.HasExited == true)
                completed.TrySetException(new IOException($"录制中断，已保留工作目录 {session}"));
            else Display();
        };

        async Task<string> Expect(string state, string? command = null)
        {
            if (command != null) await child!.StandardInput.WriteLineAsync(command);
            string? reply;
            // Routing notifications may precede the acknowledgement of a command.
            do
            {
                var response = child!.StandardOutput.ReadLineAsync();
                reply = command is "export" or "export-ink" or "export-fast" or "export-ink-fast" or "pause" ? await response :
                    await response.WaitAsync(TimeSpan.FromSeconds(command == "start" && OperatingSystem.IsMacOS() && source.SelectedIndex >= 2 ? 65 : 15));
            } while (reply?.StartsWith("MONITOR ", StringComparison.Ordinal) == true);
            if (reply == "INVALID_INK")
                throw new IOException("录屏标注图层损坏，请保留原始片段。" + session);
            if (reply == "NO_MAC_MEDIA")
                throw new IOException("无法开始有声录屏。请检查屏幕与系统音频录制权限及输出设备，或选择不录声音。");
            if (reply == "NO_MAC_SCREEN")
                throw new IOException("无法录制选中的显示器。请检查屏幕录制权限和显示器布局。");
            if (state == "READY" && reply == "NO_AUDIO_DEVICE") return reply;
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

        async Task Start()
        {
            if (compact)
            {
                if (monitor)
                {
                    owner.PauseSharedScreen = () => {
                        if (busy) pauseRequested = true;
                        else if (recording) Handle(false);
                    };
                }
                else pauseKey = GlobalShortcut.RegisterRecordingPause(bar, () => {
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
                    if (child == null) status.Text = monitor ? $"{region.Width} × {region.Height}" : "F8 暂停";
                    else Display();
                    bar.Show();
                    bar.Activate();
                    return;
                }
            }
            if (child == null)
            {
                var info = new ProcessStartInfo(Backend)
                {
                    UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
                    ArgumentList = { session, "False", "--region", target.X.ToString(), target.Y.ToString(),
                        target.Width.ToString(), target.Height.ToString() }
                };
                if (pip.SelectedIndex > 0)
                {
                    info.ArgumentList.Insert(2, "--pip");
                    int selected = pip.SelectedIndex - 1;
                    info.ArgumentList.Insert(3, (selected % 4).ToString());
                    info.ArgumentList.Insert(4, "--camera");
                    info.ArgumentList.Insert(5, cameras[selected / 4]);
                    info.RedirectStandardError = true;
                }
                if (source.SelectedIndex > 0 && OperatingSystem.IsWindows())
                {
                    if (RecordingAvailability.Inspect(AppContext.BaseDirectory).Audio is string dll)
                        throw new IOException($"录音组件缺失，请修复 {dll} 或选择不录声音。");
                    info.RedirectStandardError = true;
                }
                if (source.SelectedIndex >= 2 || (source.SelectedIndex == 1 && OperatingSystem.IsLinux()))
                    info.RedirectStandardError = true;
                if (source.SelectedIndex > 0) info.ArgumentList.Insert(2, modes[source.SelectedIndex]);
                if (OperatingSystem.IsWindows())
                {
                    info.CreateNoWindow = true;
                    info.ArgumentList.Insert(2, windowsPattern ? "--windows-pattern" : "--windows");
                }
                else if (OperatingSystem.IsMacOS())
                {
                    info.ArgumentList[^4] = region.X.ToString();
                    info.ArgumentList[^3] = region.Y.ToString();
                    int index = 2;
                    info.ArgumentList.Insert(index++, "--mac");
                    foreach (int number in new[] { area.X, area.Y, area.Width, area.Height, previewSize.Width, previewSize.Height })
                        info.ArgumentList.Insert(index++, number.ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
                else if (feed != null)
                {
                    info.ArgumentList[^4] = info.ArgumentList[^3] = "0";
                    info.ArgumentList.Insert(2, "--portal-window");
                    info.ArgumentList.Insert(3, feed.Address);
                }
                else if (!RecordingHost.Fixture) info.ArgumentList.Insert(2, "--x11");
                selectedAudio = selectedAudio.ForMode(CanSelectOutput(), CanSelectMic());
                selectedAudio.Configure(info);
                source.IsVisible = false;
                devices.IsVisible = false;
                sound.IsVisible = hasAudio;
                sound.Content = source.SelectedIndex >= 2 ? "关闭麦克风" : labels[source.SelectedIndex];
                ToolTip.SetTip(sound, labels[source.SelectedIndex]);
                child = Process.Start(info) ?? throw new IOException("录屏组件启动失败。");
                if (OperatingSystem.IsWindows()) windowsJob = WindowsRecordingJob.Attach(child);
                if (info.RedirectStandardError)
                {
                    bool peaks = OperatingSystem.IsMacOS() && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true"
                        && Environment.GetEnvironmentVariable("FLYPIN_TEST_PEAKS") == "1";
                    child.ErrorDataReceived += (sender, e) => {
                        if (peaks && (e.Data?.StartsWith("AUDIO_PEAKS ") == true ||
                            e.Data?.StartsWith("ScreenCaptureKit ") == true ||
                            e.Data?.StartsWith("Microphone underrun:") == true))
                            Console.Error.WriteLine(e.Data);
                        if (e.Data is "MONITOR_RETRY" or "MONITOR_DISCONNECTED" or "MONITOR_CONNECTED" or "MONITOR_CHANGED"
                            or "MIC_RETRY" or "MIC_DISCONNECTED" or "MIC_CONNECTED")
                            Dispatcher.UIThread.Post(() => {
                                if (!ReferenceEquals(sender, child)) return;
                                if (e.Data.StartsWith("MONITOR_", StringComparison.Ordinal))
                                {
                                    routing = e.Data == "MONITOR_RETRY";
                                    outputLost = e.Data == "MONITOR_DISCONNECTED";
                                }
                                else micLost = e.Data is "MIC_DISCONNECTED" or "MIC_RETRY";
                                UpdateAudio();
                            });
                        if (e.Data is "CAMERA_LOST" or "CAMERA_CONNECTED")
                            Dispatcher.UIThread.Post(() => {
                                if (!ReferenceEquals(sender, child)) return;
                                bool lost = e.Data == "CAMERA_LOST";
                                pip.IsVisible = !lost;
                                cameraWarning.IsVisible = lost;
                            });
                    };
                    child.BeginErrorReadLine();
                }
                child.StandardInput.AutoFlush = true;
                if (await Expect("READY") == "NO_AUDIO_DEVICE")
                {
                    // The recorder checks explicit IDs before creating a session.
                    // Keep the original capture area and let the user choose again.
                    await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                    child.Dispose();
                    child = null;
                    windowsJob?.Dispose();
                    windowsJob = null;
                    owner.PauseSharedScreen = null;
                    pauseRequested = false;
                    pauseKey?.Dispose();
                    pauseKey = null;
                    source.IsVisible = hasAudio;
                    sound.IsVisible = false;
                    RefreshDevices();
                    guide.Text = "所选声音设备不可用，请重新选择";
                    status.Text = compact && !monitor ? "F8 暂停" : $"{region.Width} × {region.Height}";
                    if (compact) { bar.Show(); bar.Activate(); }
                    return;
                }
                ink.Timeline.Attach();
            }
            if ((OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()) && hasAudio)
            {
                micLost = outputLost = false;
                UpdateAudio();
            }
            if (routing) { routing = false; UpdateAudio(); }
            if (feed != null)
            {
                try { await feed.PrepareClip(); }
                catch (IOException error) { Failed(error.Message); return; }
                if (completed.Task.IsCompleted) return;
            }
            await Expect("RECORDING", "start");
            clock.Start();
            recording = true;
            retake.IsVisible = false;
            toggle.Content = "暂停";
            finish.Content = "保存";
            Display();
            timer.Start();
        }

        async Task Pause()
        {
            timer.Stop();
            status.Text = "正在保存片段…";
            clock.Pause(await Expect("PAUSED", "pause"));
            recording = false;
            ink.Timeline.Pause(clock.Frame);
            if (compact)
            {
                owner.PauseSharedScreen = null;
                pauseRequested = false;
                pauseKey?.Dispose();
                pauseKey = null;
                bar.Show();
                bar.Activate();
            }
            retake.IsVisible = true;
            toggle.Content = "继续录制";
            Display();
        }

        async Task PrepareRetake()
        {
            if (child == null || recording || resized) return;
            if (!await RecordingRetake.Confirm(bar, session) || completed.Task.IsCompleted || resized) return;
            await child.StandardInput.WriteLineAsync("quit");
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            if (child.ExitCode != 0)
                throw new IOException("录制组件未正常退出，已有片段可在恢复录屏中找回。");
            child.Dispose();
            child = null;
            windowsJob?.Dispose();
            windowsJob = null;
            session = NewSession();
            clock.Reset();
            ink.Retake(session);
            muted = micLost = outputLost = routing = pauseRequested = false;
            source.IsVisible = hasAudio;
            RefreshDevices();
            sound.IsVisible = cameraWarning.IsVisible = retake.IsVisible = false;
            pip.IsVisible = hasCamera;
            toggle.Content = "开始录制";
            finish.Content = "取消";
            status.Text = compact && !monitor ? "F8 暂停" : $"{region.Width} × {region.Height}";
            guide.Text = audioWarning ?? "上一次录制可从“恢复录屏”找回";
        }

        async void Handle(bool done, bool changeMic = false, bool drawAfterPause = false, bool restart = false)
        {
            if (busy || completed.Task.IsCompleted) return;
            busy = true;
            sampler.Stop();
            options.IsEnabled = false;
            ink.Transition(true, recording);
            draw.IsEnabled = pip.IsEnabled = source.IsEnabled = sound.IsEnabled = toggle.IsEnabled = finish.IsEnabled = false;
            try
            {
                if (restart) { await PrepareRetake(); return; }
                if (changeMic)
                {
                    if (child == null || source.SelectedIndex < 2) return;
                    await Expect(muted ? "UNMUTED" : "MUTED", muted ? "unmute" : "mute");
                    muted = !muted;
                    UpdateAudio();
                    return;
                }
                if (recording) await Pause();
                else if (!done) { status.Text = "准备录制…"; await Start(); }
                if (!done) return;
                if (child == null) { completed.TrySetResult(null); return; }
                status.Text = "正在导出 MP4…";
                string command = ink.Timeline.HasInk ? "export-ink" : "export";
                bool accelerate = fast.IsChecked == true;
                if (accelerate) status.Text = "快速导出…";
                string reply = await Expect("EXPORTED", accelerate ? command + "-fast" : command);
                if (accelerate) encoderSelected?.Invoke(reply.Split(' ').Last() switch
                {
                    "h264_nvenc" => "NVIDIA NVENC",
                    "h264_qsv" => "Intel Quick Sync",
                    "h264_amf" => "AMD AMF",
                    "h264_videotoolbox" => "Apple VideoToolbox",
                    "libx264" => "软件编码 x264",
                    _ => "MP4"
                });
                await child.StandardInput.WriteLineAsync("quit");
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                var path = Path.Combine(folder, $"FlyPin_{DateTime.Now:yyyy-MM-dd_HH-mm-ss_fff}.mp4");
                File.Move(Path.Combine(session, "output.mp4"), path);
                // Only remove files belonging to this successful export.
                ink.Timeline.RemoveWrittenFiles();
                foreach (var item in Directory.EnumerateFiles(session))
                    if (Path.GetFileName(item) is "session.lock" or "session.ffconcat" or "size.txt" or "format.txt"
                        || System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(item), @"^clip-\d{6}-\d{10}\.mkv$"))
                        File.Delete(item);
                if (!Directory.EnumerateFileSystemEntries(session).Any()) Directory.Delete(session);
                completed.TrySetResult(path);
            }
            catch (Exception ex) { completed.TrySetException(ex); }
            finally
            {
                busy = false;
                ink.Transition(false, recording);
                options.IsEnabled = true;
                pip.IsEnabled = child == null;
                if (recording && showClicks && !completed.Task.IsCompleted) sampler.Start();
                draw.IsEnabled = toggle.IsEnabled = finish.IsEnabled = true;
                source.IsEnabled = !audioMissing;
                sound.IsEnabled = source.SelectedIndex >= 2;
                if (resized && !completed.Task.IsCompleted)
                    Dispatcher.UIThread.Post(StopForResize);
                else if (recording && pauseRequested && !completed.Task.IsCompleted)
                    Dispatcher.UIThread.Post(() => Handle(false));
                else if (drawAfterPause && !recording && !completed.Task.IsCompleted) OpenBoard();
            }
        }
        void OpenBoard()
        {
            if (busy || completed.Task.IsCompleted) return;
            try
            {
                if (recording && !ink.CanDrawLive(bar)) { Handle(false, drawAfterPause: true); return; }
                ink.Open(bar);
            }
            catch (Exception e)
            {
                status.Text = "无法打开标注";
                ToolTip.SetTip(draw, e.Message);
            }
        }
        retake.Click += (_, _) => Handle(false, restart: true);
        draw.Click += (_, _) => OpenBoard();
        sound.Click += (_, _) => Handle(false, true);
        toggle.Click += (_, _) => Handle(false);
        finish.Click += (_, _) => Handle(true);
        bar.KeyDown += (_, e) => {
            if (e.Key == Key.Escape && child == null) { e.Handled = true; Handle(true); }
        };
        bar.Closing += (_, e) => {
            if (completed.Task.IsCompleted) return;
            e.Cancel = true;
            Dispatcher.UIThread.Post(() => Handle(true));
        };
        try
        {
            bar.Show();
            if (OperatingSystem.IsWindows()) bar.Position = position;
            return await completed.Task;
        }
        finally
        {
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
            bar.Close();
        }
    }
}
