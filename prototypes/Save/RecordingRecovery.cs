using System.Diagnostics;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private async void RecoverRecording(object? sender, RoutedEventArgs e)
    {
        if (closed || capturing || !RecordingRecovery.Available) return;
        capturing = true;
        try
        {
            var folder = (Folder.Text ?? "").Trim();
            if (!Directory.Exists(folder)) throw new IOException("请先选择录屏的保存目录。");
            var entries = await Task.Run(() => RecordingRecovery.Find(folder));
            if (entries.Length == 0) { Report("当前保存目录没有可恢复的录屏。"); return; }
            var result = await RecordingRecovery.Choose(this, entries);
            if (result != null) Report("已保存   " + Path.GetFileName(result));
        }
        catch (Exception ex) { Report(ex.Message); }
        finally { capturing = false; }
    }
}

internal static class RecordingRecovery
{
    internal static bool Available => RecordingToolbar.Available ||
        (File.Exists(RecordingToolbar.Backend) && File.Exists(Path.Combine(AppContext.BaseDirectory,
            "env", "bin", OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg")));

    private const string VolumeFull = "保存目录空间不足。请释放空间后重试，原始片段已保留。";
    internal const string InvalidClip = "录屏片段未通过校验，原件已保留。请检查片段是否完整和磁盘空间，必要时换回完整备份后重试。";

    internal sealed record Session(string Path, DateTime Date, int Complete, int Pending, long Bytes)
    {
        public override string ToString() =>
            $"{Date:yyyy-MM-dd  HH:mm:ss}    {Complete} 段完整 · {Pending} 段待恢复    {Bytes / 1048576.0:0.00} MB    {Path[^6..]}";
    }

    internal static Session[] Find(string folder)
    {
        var results = new List<Session>();
        foreach (var dir in new DirectoryInfo(folder).EnumerateDirectories(".FlyPin-*"))
        {
            if (!Regex.IsMatch(dir.Name, @"^\.FlyPin-[0-9a-f]{32}\z") || dir.LinkTarget != null) continue;
            try
            {
                var files = dir.GetFiles("*.mkv");
                int complete = files.Count(f => f.Name.StartsWith("clip-", StringComparison.Ordinal));
                int pending = files.Count(f => f.Name.EndsWith(".part.mkv", StringComparison.Ordinal));
                if (complete + pending > 0)
                    results.Add(new(dir.FullName, files.Max(f => f.LastWriteTime), complete, pending, files.Sum(f => f.Length)));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { continue; }
        }
        return results.OrderByDescending(s => s.Date).ToArray();
    }

    internal static async Task<string?> Choose(SaveWindow owner, Session[] entries)
    {
        var list = new ComboBox { ItemsSource = entries, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var complete = new CheckBox { Content = "只导出完整片段，跳过中断部分" };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brush.Parse("#43605B"),
            Text = "将在当前目录另存为 MP4，原始片段会保留。" };
        var cancel = new Button { Content = "取消", IsCancel = true };
        var save = new Button { Content = "恢复并保存", IsDefault = true, Foreground = Brushes.White,
            Background = Brush.Parse("#007563") };
        var dialog = new Window { Title = "恢复录屏 · F1 截图并复制", Width = 540, SizeToContent = SizeToContent.Height,
            CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel { Margin = new Thickness(22), Spacing = 12, Children = {
                new TextBlock { Text = "选择未完成的录屏", FontSize = 18, FontWeight = FontWeight.SemiBold },
                list, complete, status,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 10, Children = { cancel, save } }
            } } };
        bool busy = false;
        void Update()
        {
            complete.IsChecked = false;
            complete.IsVisible = list.SelectedItem is Session { Complete: > 0, Pending: > 0 };
        }
        Update();
        list.SelectionChanged += (_, _) => Update();
        bool selecting = false;
        async void Snapshot()
        {
            if (selecting || busy || !dialog.IsVisible) return;
            selecting = true;
            string title = dialog.Title ?? "恢复录屏";
            try
            {
                // Keep the failing dialog on screen. The editor and its source
                // must remain untouched until the recovery flow finishes.
                var screen = dialog.Screens.ScreenFromWindow(dialog) ?? dialog.Screens.Primary
                    ?? throw new IOException("找不到弹窗所在屏幕。");
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(90));
                using var frame = await DesktopCapture.Grab(screen.Bounds,
                    OperatingSystem.IsMacOS() && !screen.IsPrimary, limit.Token);
                if (frame == null || !dialog.IsVisible) return;
                var region = await RegionPicker.Select(frame, screen.Bounds);
                if (region is not PixelRect r || !dialog.IsVisible) return;
                using var part = new SkiaSharp.SKBitmap();
                if (!frame.ExtractSubset(part, new SkiaSharp.SKRectI(r.X, r.Y, r.Right, r.Bottom)))
                    throw new IOException("截图选区不可用。");
                using var png = part.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
                await PinWindow.PublishBitmap(dialog, png.ToArray());
                dialog.Title = title.Split("  |  ")[0] + "  |  已复制截图";
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { dialog.Title = title.Split("  |  ")[0] + "  |  " + error.Message; }
            finally
            {
                selecting = false;
                if (dialog.IsVisible) dialog.Activate();
            }
        }
        dialog.Closing += (_, e) => e.Cancel = busy || selecting;
        cancel.Click += (_, _) => { if (!busy) dialog.Close(); };
        dialog.KeyDown += (_, e) => {
            if (e.Key == Key.F1) { e.Handled = true; Snapshot(); return; }
            if (e.Key == Key.Escape && !busy && !selecting) { e.Handled = true; dialog.Close(); }
        };
        save.Click += async (_, _) =>
        {
            if (busy || selecting || list.SelectedItem is not Session entry) return;
            bool sealedOnly = complete.IsVisible && complete.IsChecked == true;
            busy = true;
            list.IsEnabled = cancel.IsEnabled = complete.IsEnabled = save.IsEnabled = false;
            dialog.Title = "恢复录屏 · F1 截图并复制";
            status.Foreground = Brush.Parse("#43605B");
            status.Text = "正在检查片段并导出，请稍候…";
            try
            {
                string path = await Task.Run(() => Export(entry, sealedOnly));
                busy = false;
                dialog.Close(path);
            }
            catch (Exception ex)
            {
                status.Foreground = Brush.Parse("#97371B");
                status.Text = ex.Message;
                dialog.Title = "恢复录屏 · 未完成 · F1 截图并复制";
                busy = false;
                list.IsEnabled = cancel.IsEnabled = complete.IsEnabled = save.IsEnabled = true;
                if (complete.IsVisible) complete.Focus();
            }
        };
        owner.CaptureDialog = Snapshot;
        try { return await dialog.ShowDialog<string?>(owner); }
        finally { owner.CaptureDialog = null; }
    }

    internal static async Task<string> Export(Session entry, bool sealedOnly)
    {
        try { return await ExportCopy(entry, sealedOnly); }
        catch (IOException e) when (OperatingSystem.IsWindows()
            ? (e.HResult & 0xffff) is 39 or 112 : e.HResult == 28)
        {
            throw new IOException(VolumeFull, e);
        }
    }

    private static async Task<string> ExportCopy(Session entry, bool sealedOnly)
    {
        var root = new DirectoryInfo(entry.Path);
        if (!root.Exists || root.LinkTarget != null) throw new IOException("录屏目录已移动，请重新查找。");
        var lease = new FileInfo(Path.Combine(root.FullName, "session.lock"));
        if (!lease.Exists || lease.LinkTarget != null) throw new IOException("录屏目录不完整。");
        using var locked = OpenLease(lease);
        var target = root.Parent!.FullName;
        string work = Directory.CreateDirectory(Path.Combine(target, ".recover-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            // Never let a repair modify the original clips or trust a saved manifest.
            foreach (var file in root.GetFiles())
            {
                bool metadata = file.Name is "size.txt" or "format.txt";
                if (!metadata && !file.Name.StartsWith("clip-", StringComparison.Ordinal) &&
                    (sealedOnly || !file.Name.EndsWith(".part.mkv", StringComparison.Ordinal))) continue;
                if (file.LinkTarget != null || (metadata && file.Length > 64))
                    throw new IOException("录制片段或配置无效，原件已保留。");
                file.CopyTo(Path.Combine(work, file.Name));
            }
            var size = Path.Combine(work, "size.txt");
            string[] dims = (File.Exists(size) ? File.ReadAllText(size) : "320x160").Split('x');
            if (dims.Length != 2) throw new IOException("无法识别原片段尺寸。");
            var info = new ProcessStartInfo(RecordingToolbar.Backend)
            {
                UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
                ArgumentList = { work, "False", "--restore", "--region", "0", "0", dims[0], dims[1] }
            };
            using var worker = Process.Start(info) ?? throw new IOException("录屏组件启动失败。");
            try
            {
                worker.StandardInput.AutoFlush = true;
                string[] ready = (await worker.StandardOutput.ReadLineAsync() ?? "").Split(' ');
                if (ready[0] == "INVALID_STREAMS")
                    throw new IOException("无法核对录屏尺寸或音轨，原件已保留。请检查片段和配置是否匹配。");
                if (ready.Length != 4 || ready[0] != "READY" || !int.TryParse(ready[3], out var pending))
                    throw new IOException("录屏配置或片段序号异常，原件已保留。");
                if (pending > 1) throw new IOException("发现多个中断片段，无法确定顺序。可仅导出完整片段。");
                if (pending == 1)
                {
                    await worker.StandardInput.WriteLineAsync("recover");
                    var restored = await worker.StandardOutput.ReadLineAsync();
                    if (restored == "VOLUME_FULL") throw new IOException(VolumeFull);
                    if (restored?.StartsWith("RECOVERED ", StringComparison.Ordinal) != true)
                        throw new IOException("中断片段无法解码，原件已保留。可尝试只导出完整片段。");
                }
                await worker.StandardInput.WriteLineAsync("export");
                var response = await worker.StandardOutput.ReadLineAsync();
                if (response == "VOLUME_FULL") throw new IOException(VolumeFull);
                if (response == "INVALID_CLIP")
                {
                    await worker.WaitForExitAsync();
                    throw new IOException(InvalidClip);
                }
                if (response?.StartsWith("EXPORTED ", StringComparison.Ordinal) != true)
                    throw new IOException("导出失败，请检查片段和目标目录剩余空间。");
                await worker.StandardInput.WriteLineAsync("quit");
                await worker.WaitForExitAsync();
                if (worker.ExitCode != 0) throw new IOException("录制恢复进程异常退出。");
                string output = Path.Combine(target, $"FlyPin_恢复_{DateTime.Now:yyyy-MM-dd_HH-mm-ss_fff}.mp4");
                File.Move(Path.Combine(work, "output.mp4"), output);
                return output;
            }
            finally { if (!worker.HasExited) { worker.Kill(entireProcessTree: true); worker.WaitForExit(); } }
        }
        finally
        {
            foreach (var file in Directory.EnumerateFiles(work)) File.Delete(file);
            Directory.Delete(work);
        }
    }

    private static FileStream OpenLease(FileInfo lease)
    {
        try { return lease.Open(FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new IOException("此录屏仍在使用，请结束录制后重试。"); }
    }
}
