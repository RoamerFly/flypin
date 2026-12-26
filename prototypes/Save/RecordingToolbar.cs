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
    internal static bool Available => OperatingSystem.IsWindows()
        ? File.Exists(Backend) && File.Exists(Path.Combine(AppContext.BaseDirectory, "env", "bin", "ffmpeg.exe"))
        : OperatingSystem.IsMacOS()
        ? File.Exists(Backend) && File.Exists(Path.Combine(AppContext.BaseDirectory, "env", "bin", "ffmpeg")) &&
            File.Exists(Path.Combine(AppContext.BaseDirectory, "env", "recorder", "FlyPin.Capture"))
        : OperatingSystem.IsLinux() &&
        File.Exists(Backend) && (RecordingHost.Fixture || ((RecordingHost.LocalX11 || DesktopCapture.UsesPortal) &&
            File.Exists(Path.Combine(AppContext.BaseDirectory, "env", "bin", "ffmpeg"))));

    internal static async Task<string?> Run(SaveWindow owner, PixelRect area, PixelRect region, double scale, string folder,
        WindowCast? cast, SkiaSharp.SKBitmap frame)
    {
        if (!Available || DesktopCapture.UsesPortal != (cast != null) || region.Width < 2 || region.Height < 2)
            throw new IOException("请重新选择录屏区域。");
        var target = new PixelRect(area.X + region.X, area.Y + region.Y, region.Width, region.Height);
        var previewSize = new PixelSize(frame.Width, frame.Height);
        bool fixture = RecordingHost.Fixture && Environment.GetEnvironmentVariable("FLYPIN_XVFB_CAMERA") == "1";
        var namedDevices = OperatingSystem.IsWindows() && !fixture && region.Width >= 64 && region.Height >= 48
            ? await CameraDevices.WindowsList(Path.Combine(AppContext.BaseDirectory, "env", "bin", "ffmpeg.exe"))
            : OperatingSystem.IsMacOS() && !fixture && region.Width >= 64 && region.Height >= 48
            ? await CameraDevices.MacList(Path.Combine(AppContext.BaseDirectory, "env", "recorder", "FlyPin.Camera"))
            : null;
        string[] cameras = fixture ? ["fixture"] : namedDevices?.Keys.ToArray() ?? CameraDevices.List();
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
        int barWidth = hasCamera ? 664 : 514;
        var placement = ScrollToolbar.Placement(area, target, scale, barWidth);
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
        string[] labels = ["不录声音", "系统声音", "麦克风", "系统和麦克风"];
        string[] modes = ["", "--monitor", "--mic", "--mix"];
        var source = new ComboBox { Width = 138, ItemsSource = labels, SelectedIndex = 0,
            Background = Brushes.White, Foreground = Brush.Parse("#153631"), IsVisible = hasAudio };
        ToolTip.SetTip(source, OperatingSystem.IsMacOS() ? "系统声音包括其他应用播放的声音。按 F8 暂停后可切换麦克风静音。" : cast == null ? "录音来源 · 开始后可切换麦克风静音" :
            "系统声音包含默认输出设备播放的所有应用声音。麦克风可在录制时静音。");
        var sound = new Button { Width = 138, IsVisible = false, HorizontalContentAlignment = HorizontalAlignment.Center };
        bool muted = false, micLost = false;
        void UpdateMic()
        {
            sound.Content = muted ? "开启麦克风" : micLost ? "麦克风断开" : "关闭麦克风";
            sound.Background = Brush.Parse(muted || micLost ? "#FFDDD2" : "#EDF3F2");
            if ((OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()) && micLost)
                ToolTip.SetTip(sound, "检查麦克风连接，暂停后继续录制可重试。");
            else ToolTip.SetTip(sound, micLost ? "无法读取输入。请检查麦克风权限与连接，正在重试原设备。" : labels[source.SelectedIndex]);
        }
        var status = new TextBlock { Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center,
            FontSize = 14, Width = hasAudio ? 92 : 242, Text = compact && !monitor ? "F8 暂停" : $"{region.Width} × {region.Height}" };
        var toggle = new Button { Content = "开始录制", Width = 112, HorizontalContentAlignment = HorizontalAlignment.Center,
            Background = Brush.Parse("#A1F0D4"), Foreground = Brush.Parse("#0A4037") };
        var finish = new Button { Content = "取消", Width = 100, HorizontalContentAlignment = HorizontalAlignment.Center };
        var cameraWarning = new TextBlock { Text = "摄像头不可用", Foreground = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center, IsVisible = false };
        ToolTip.SetTip(cameraWarning, "主画面继续录制。检查权限和连接，暂停后继续录制可重试。");
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12,
            Margin = new Thickness(16,0), VerticalAlignment = VerticalAlignment.Center,
            Children = { status, source, sound, toggle, finish, pip, cameraWarning } };
        panel.Height = 60;
        var hint = new TextBlock {
            Text = "录制时控制栏将隐藏。再次打开 FlyPin 或使用已绑定的截图快捷键可暂停并保存。",
            Foreground = Brushes.White, FontSize = 12, Margin = new Thickness(16, 0, 12, 10)
        };
        var bar = new Window { Title = "FlyPin 区域录屏", Width = barWidth, Height = monitor ? 90 : 60,
            Position = position, WindowDecorations = WindowDecorations.None, CanResize = false,
            Topmost = true, Background = Brush.Parse("#173E3B"), Content = monitor ? new StackPanel { Children = { panel, hint } } : panel };
        var clock = new Stopwatch();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        var completed = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        string session = Path.Combine(folder, ".FlyPin-" + Guid.NewGuid().ToString("N"));
        void Failed(string message) => completed.TrySetException(new IOException(message +
            (Directory.Exists(session) ? $" 未完成的录屏可从保存目录恢复。{session}" : "")));
        using var revocation = cast?.Revoked.Register(() => Failed("窗口共享已结束。"));
        await using var feed = cast == null ? null : new WindowRecording(cast, frame, region, Failed);
        frame.Dispose();
        IDisposable? windowsJob = null;
        Process? child = null;
        bool busy = false, recording = false, pauseRequested = false;
        void Display()
        {
            status.Text = (recording ? "● " : "Ⅱ ") + clock.Elapsed.ToString(@"hh\:mm\:ss");
        }
        timer.Tick += (_, _) =>
        {
            if (!busy && child?.HasExited == true)
                completed.TrySetException(new IOException($"录制中断，已保留工作目录 {session}"));
            else Display();
        };

        async Task Expect(string state, string? command = null)
        {
            if (command != null) await child!.StandardInput.WriteLineAsync(command);
            string? reply;
            // Routing notifications may precede the acknowledgement of a command.
            do
            {
                var response = child!.StandardOutput.ReadLineAsync();
                reply = command is "export" or "pause" ? await response :
                    await response.WaitAsync(TimeSpan.FromSeconds(command == "start" && OperatingSystem.IsMacOS() && source.SelectedIndex >= 2 ? 65 : 15));
            } while (reply?.StartsWith("MONITOR ", StringComparison.Ordinal) == true);
            if (reply == "NO_MAC_MEDIA")
                throw new IOException("无法开始有声录屏。请检查屏幕与系统音频录制权限及输出设备，或选择不录声音。");
            if (reply == "NO_MAC_SCREEN")
                throw new IOException("无法录制选中的显示器。请检查屏幕录制权限和显示器布局。");
            if (reply == "NO_WINDOWS_AUDIO")
                throw new IOException("无法打开所选音源。请检查默认播放设备、麦克风权限，或选择不录声音。");
            if (reply == "NO_MONITOR")
                throw new IOException("无法打开系统声音。请检查音频服务、输出设备和 pactl 组件。");
            if (reply == "NO_MICROPHONE")
                throw new IOException("无法打开默认麦克风。请检查输入设备和权限，或关闭麦克风重试。");
            if (reply?.Split(' ')[0] != state)
                throw new IOException($"录制未完成，已保留工作目录 {session}");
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
                    foreach (string dll in new[] { "NAudio.Core.dll", "NAudio.Wasapi.dll" })
                        if (!File.Exists(Path.Combine(Path.GetDirectoryName(Backend)!, dll)))
                            throw new IOException($"录音组件缺失，请修复 env/recorder/{dll} 或选择不录声音。");
                    info.RedirectStandardError = true;
                }
                if (source.SelectedIndex >= 2) info.RedirectStandardError = true;
                if (source.SelectedIndex > 0) info.ArgumentList.Insert(2, modes[source.SelectedIndex]);
                if (OperatingSystem.IsWindows())
                {
                    info.CreateNoWindow = true;
                    info.ArgumentList.Insert(2, "--windows");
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
                source.IsVisible = false;
                sound.IsVisible = hasAudio;
                sound.Content = source.SelectedIndex >= 2 ? "关闭麦克风" : labels[source.SelectedIndex];
                ToolTip.SetTip(sound, labels[source.SelectedIndex]);
                child = Process.Start(info) ?? throw new IOException("录屏组件启动失败。");
                if (OperatingSystem.IsWindows()) windowsJob = WindowsRecordingJob.Attach(child);
                if (info.RedirectStandardError)
                {
                    bool peaks = OperatingSystem.IsMacOS() && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true"
                        && Environment.GetEnvironmentVariable("FLYPIN_TEST_PEAKS") == "1";
                    child.ErrorDataReceived += (_, e) => {
                        if (peaks && (e.Data?.StartsWith("AUDIO_PEAKS ") == true ||
                            e.Data?.StartsWith("ScreenCaptureKit ") == true ||
                            e.Data?.StartsWith("Microphone underrun:") == true))
                            Console.Error.WriteLine(e.Data);
                        if (e.Data == "MONITOR_DISCONNECTED")
                            Dispatcher.UIThread.Post(() => {
                                sound.Content = "系统声断开";
                                ToolTip.SetTip(sound, "恢复输出设备后暂停并继续录制可重试。");
                            });
                        if (e.Data is "MIC_DISCONNECTED" or "MIC_CONNECTED")
                            Dispatcher.UIThread.Post(() => {
                                micLost = e.Data == "MIC_DISCONNECTED";
                                UpdateMic();
                            });
                        if (e.Data is "CAMERA_LOST" or "CAMERA_CONNECTED")
                            Dispatcher.UIThread.Post(() => {
                                bool lost = e.Data == "CAMERA_LOST";
                                pip.IsVisible = !lost;
                                cameraWarning.IsVisible = lost;
                            });
                    };
                    child.BeginErrorReadLine();
                }
                child.StandardInput.AutoFlush = true;
                await Expect("READY");
            }
            if ((OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()) && hasAudio)
            {
                micLost = false;
                if (source.SelectedIndex >= 2) UpdateMic();
                else sound.Content = labels[source.SelectedIndex];
            }
            await Expect("RECORDING", "start");
            clock.Start();
            recording = true;
            toggle.Content = "暂停";
            finish.Content = "保存";
            Display();
            timer.Start();
        }

        async Task Pause()
        {
            clock.Stop();
            timer.Stop();
            status.Text = "正在保存片段…";
            await Expect("PAUSED", "pause");
            recording = false;
            if (compact)
            {
                owner.PauseSharedScreen = null;
                pauseRequested = false;
                pauseKey?.Dispose();
                pauseKey = null;
                bar.Show();
                bar.Activate();
            }
            toggle.Content = "继续录制";
            Display();
        }

        async void Handle(bool done, bool changeMic = false)
        {
            if (busy || completed.Task.IsCompleted) return;
            busy = true;
            pip.IsEnabled = source.IsEnabled = sound.IsEnabled = toggle.IsEnabled = finish.IsEnabled = false;
            try
            {
                if (changeMic)
                {
                    if (child == null || source.SelectedIndex < 2) return;
                    await Expect(muted ? "UNMUTED" : "MUTED", muted ? "unmute" : "mute");
                    muted = !muted;
                    UpdateMic();
                    return;
                }
                if (recording) await Pause();
                else if (!done) { status.Text = "准备录制…"; await Start(); }
                if (!done) return;
                if (child == null) { completed.TrySetResult(null); return; }
                status.Text = "正在导出 MP4…";
                await Expect("EXPORTED", "export");
                await child.StandardInput.WriteLineAsync("quit");
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                var path = Path.Combine(folder, $"FlyPin_{DateTime.Now:yyyy-MM-dd_HH-mm-ss_fff}.mp4");
                File.Move(Path.Combine(session, "output.mp4"), path);
                // Only remove files belonging to this successful export.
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
                source.IsEnabled = toggle.IsEnabled = finish.IsEnabled = true;
                sound.IsEnabled = source.SelectedIndex >= 2;
                if (recording && pauseRequested && !completed.Task.IsCompleted)
                    Dispatcher.UIThread.Post(() => Handle(false));
            }
        }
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
