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
    private static string Backend => Path.Combine(AppContext.BaseDirectory, "env", "recorder", "FlyPin.Recording");
    internal static bool Available => OperatingSystem.IsLinux() && !DesktopCapture.UsesPortal &&
        Environment.GetEnvironmentVariable("FLYPIN_XVFB_TEST") == "1" && File.Exists(Backend);

    internal static async Task<string?> Run(PixelRect area, PixelRect region, double scale, string folder)
    {
        if (!Available || region.Width < 2 || region.Height < 2)
            throw new IOException("请重新选择录屏区域。");
        var target = new PixelRect(area.X + region.X, area.Y + region.Y, region.Width, region.Height);
        var placement = ScrollToolbar.Placement(area, target, scale);
        bool compact = placement == null;
        var position = placement ?? area.Position;
        GlobalShortcut? pauseKey = null;
        var status = new TextBlock { Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center,
            FontSize = 15, Width = 242, Text = compact ? "全屏录制时按 F8 暂停" : $"区域录屏    {region.Width} × {region.Height}" };
        var toggle = new Button { Content = "开始录制", Width = 112, HorizontalContentAlignment = HorizontalAlignment.Center,
            Background = Brush.Parse("#A1F0D4"), Foreground = Brush.Parse("#0A4037") };
        var finish = new Button { Content = "取消", Width = 100, HorizontalContentAlignment = HorizontalAlignment.Center };
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12,
            Margin = new Thickness(16,0), VerticalAlignment = VerticalAlignment.Center,
            Children = { status, toggle, finish } };
        var bar = new Window { Title = "FlyPin 区域录屏", Width = 514, Height = 60,
            Position = position, WindowDecorations = WindowDecorations.None, CanResize = false,
            Topmost = true, Background = Brush.Parse("#173E3B"), Content = panel };
        var clock = new Stopwatch();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        var completed = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        string session = Path.Combine(folder, ".FlyPin-" + Guid.NewGuid().ToString("N"));
        Process? child = null;
        bool busy = false, recording = false;
        void Display()
        {
            status.Text = (recording ? "●  录制中   " : "Ⅱ  已暂停   ") + clock.Elapsed.ToString(@"hh\:mm\:ss");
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
            var response = child!.StandardOutput.ReadLineAsync();
            string? reply = command is "export" or "pause" ? await response :
                await response.WaitAsync(TimeSpan.FromSeconds(15));
            if (reply?.Split(' ')[0] != state)
                throw new IOException($"录制未完成，已保留工作目录 {session}");
        }

        async Task Start()
        {
            if (compact)
            {
                pauseKey = GlobalShortcut.RegisterRecordingPause(() => {
                    if (recording) Handle(false);
                });
                bar.Hide();
                await Task.Delay(250);
            }
            if (child == null)
            {
                var info = new ProcessStartInfo(Backend)
                {
                    UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
                    ArgumentList = { session, "False", "--region", target.X.ToString(), target.Y.ToString(),
                        target.Width.ToString(), target.Height.ToString() }
                };
                child = Process.Start(info) ?? throw new IOException("录屏组件启动失败。");
                child.StandardInput.AutoFlush = true;
                await Expect("READY");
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
                pauseKey?.Dispose();
                pauseKey = null;
                bar.Show();
                bar.Activate();
            }
            toggle.Content = "继续录制";
            Display();
        }

        async void Handle(bool done)
        {
            if (busy || completed.Task.IsCompleted) return;
            busy = true;
            toggle.IsEnabled = finish.IsEnabled = false;
            try
            {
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
                toggle.IsEnabled = finish.IsEnabled = true;
            }
        }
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
            return await completed.Task;
        }
        finally
        {
            timer.Stop();
            pauseKey?.Dispose();
            if (child != null)
            {
                if (!child.HasExited) { child.Kill(); await child.WaitForExitAsync(); }
                child.Dispose();
            }
            bar.Close();
        }
    }
}
