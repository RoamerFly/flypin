using System.Diagnostics;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
#if CLASSIC_NATIVE
    internal bool TestRecordingRecovery { get; set; }
#endif
    private async void RecoverRecording(object? sender, RoutedEventArgs e)
    {
        if (closed || capturing) return;
        var availability = UpdateRecordingAvailability();
#if CLASSIC_NATIVE
        if (TestRecordingRecovery) availability = availability with { Recovery=null };
#endif
        if (availability.Recovery is string file)
        {
            Report(RecordingRepairHint(file) + " 原始录屏片段已保留。");
            return;
        }
        capturing = true;
        try
        {
            var folder = (Folder.Text ?? "").Trim();
            if (!Directory.Exists(folder)) throw new IOException("请先选择录屏的保存目录。");
            var entries = await Task.Run(() => RecordingRecovery.FindAvailable(folder));
            if (entries.Length == 0) { Report("暂存目录和当前保存目录均无可恢复的录屏。"); return; }
            var result = await RecordingRecovery.Choose(this, entries);
            if (result != null) RecordingSaved(result);
        }
        catch (Exception ex) { Report(ex.Message); }
        finally { capturing = false; }
    }
}

internal static partial class RecordingRecovery
{
    internal static bool Available => RecordingAvailability.Inspect(AppContext.BaseDirectory).Recovery == null;

    internal const string VolumeFull = "保存目录空间不足。请释放空间后重试，原始片段已保留。";
    internal const string InvalidClip = "录屏片段未通过校验，原件已保留。请检查片段是否完整和磁盘空间，必要时换回完整备份后重试。";

    internal sealed record Session(string Path, DateTime Date, int Complete, int Pending, long Bytes)
    {
        internal long TotalBytes { get; init; } = Bytes;
        internal string? Destination { get; init; }
        public override string ToString() =>
            $"{Date:yyyy-MM-dd  HH:mm:ss}    {Complete} 段完整 · {Pending} 段待恢复    {Bytes / 1048576.0:0.00} MB    {Path[^6..]}";
    }

    private const string SessionName = @"^\.FlyPin-[0-9a-f]{32}\z";

    private static bool Linked(FileSystemInfo entry) =>
        (entry.Attributes & FileAttributes.ReparsePoint) != 0 || entry.LinkTarget != null;

    private static void CheckLocation(string path)
    {
        var root = new DirectoryInfo(path);
        if (!Path.IsPathFullyQualified(path) || !Regex.IsMatch(root.Name, SessionName))
            throw new IOException("录屏目录无效，请重新查找。");
        for (DirectoryInfo? entry = root; entry != null; entry = entry.Parent)
            if (!entry.Exists || Linked(entry))
                throw new IOException("目录已移动或包含链接，无法直接打开。");
    }

    private static async Task OpenLocation(Window window, Session session)
    {
        CheckLocation(session.Path);
        using var folder = await window.StorageProvider.TryGetFolderFromPathAsync(session.Path);
        if (!window.IsVisible) return;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (folder?.TryGetLocalPath() is not string resolved ||
            !Path.TrimEndingDirectorySeparator(Path.GetFullPath(resolved)).Equals(session.Path, comparison))
            throw new IOException("无法确认录屏目录，请重新查找。");
        // The folder may have been replaced while the provider was resolving it.
        CheckLocation(session.Path);
        if (!await window.Launcher.LaunchFileAsync(folder))
            throw new IOException("未能打开录屏所在文件夹。");
    }

    private static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1048576 => $"{bytes / 1024d:0.##} KiB",
        < 1073741824 => $"{bytes / 1048576d:0.##} MiB",
        _ => $"{bytes / 1073741824d:0.##} GiB"
    };

    // Keep ordinary drafts in the application workspace. Quick exports use
    // the volume the user just selected, so completion is a local rename.
    internal static string SessionForOutput(string? quickPath)
    {
        if (quickPath == null) return NewSession(string.Empty,false);
        string output = RecordingDestination.Validate(quickPath,true)!;
        return NewSession(Path.GetDirectoryName(output)!,true);
    }
    internal static string NewSession(string destination, bool quick) =>
        Path.Combine(quick ? destination : Portable.Workspace("temp"), ".FlyPin-" + Guid.NewGuid().ToString("N"));

    internal static Session[] FindAvailable(string destination)
    {
        // Also find interrupted recordings made by builds which used the
        // output folder. Recovery must never export the MP4 into env/temp.
        var output = Path.GetFullPath(destination);
        string temp = Portable.Workspace("temp",create:false);
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        return new[] { temp,output }.Where(Directory.Exists)
            .DistinctBy(Path.TrimEndingDirectorySeparator,comparer)
            .SelectMany(Find).OrderByDescending(s=>s.Date)
            .Select(s=>s with { Destination=output }).ToArray();
    }

    internal static Session[] Find(string folder)
    {
        var results = new List<Session>();
        foreach (var dir in new DirectoryInfo(folder).EnumerateDirectories(".FlyPin-*"))
        {
            try
            {
                if (!Regex.IsMatch(dir.Name, SessionName) || Linked(dir)) continue;
                // Session media, drawing snapshots and sidecars all live at
                // this level. Do not follow links or walk unrelated subtrees.
                var all = dir.GetFiles().Where(file => !Linked(file)).ToArray();
                var files = all.Where(file => file.Extension.Equals(".mkv", StringComparison.OrdinalIgnoreCase)).ToArray();
                int complete = files.Count(f => f.Name.StartsWith("clip-", StringComparison.Ordinal));
                int pending = files.Count(f => f.Name.EndsWith(".part.mkv", StringComparison.Ordinal));
                if (complete + pending > 0)
                    results.Add(new(dir.FullName, files.Max(f => f.LastWriteTime), complete, pending, files.Sum(f => f.Length))
                        { TotalBytes = all.Sum(f => f.Length) });
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { continue; }
        }
        return results.OrderByDescending(s => s.Date).ToArray();
    }

    internal static async Task<string?> Choose(SaveWindow owner, Session[] entries)
    {
        var list = new ComboBox { ItemsSource = entries, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var usage = new TextBlock { FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var location = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        var open = new Button { Content = "打开所在文件夹" };
        var details = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 10,
            Children = { new StackPanel { Spacing = 4, Children = { usage, location } }, open } };
        Grid.SetColumn(open, 1);
        var complete = new CheckBox { Content = "只导出完整片段，跳过中断部分" };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brush.Parse("#43605B"),
            Text = "将在当前目录另存为 MP4，原始片段会保留。" };
        var cancel = new Button { Content = "取消" };
        var save = new Button { Content = "恢复并保存", IsDefault = true, Foreground = Brushes.White,
            Background = Brush.Parse("#007563") };
        var dialog = new Window { Title = "恢复录屏 · F1 截图并复制", Width = 540, SizeToContent = SizeToContent.Height,
            CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel { Margin = new Thickness(22), Spacing = 12, Children = {
                new TextBlock { Text = "选择未完成的录屏", FontSize = 18, FontWeight = FontWeight.SemiBold },
                list, details, complete, status,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 10, Children = { cancel, save } }
            } } };
        bool busy = false;
        bool opening = false;
        CancellationTokenSource? operation = null;
        void CancelExport()
        {
            if (operation == null || operation.IsCancellationRequested) return;
            cancel.IsEnabled = false;
            status.Text = "正在取消并清理临时文件…";
            operation.Cancel();
        }
        void Update()
        {
            complete.IsChecked = false;
            complete.IsVisible = list.SelectedItem is Session { Complete: > 0, Pending: > 0 };
            var entry = list.SelectedItem as Session;
            open.IsEnabled = entry != null && !busy && !opening;
            usage.Text = entry == null ? "" : $"所选素材共占用 {Size(entry.TotalBytes)}";
            location.Text = entry?.Path;
            ToolTip.SetTip(location, entry?.Path);
        }
        if (entries.FirstOrDefault()?.Destination is string destination)
            status.Text = "恢复后另存 MP4，原始片段会保留。保存到 " + destination;
        Update();
        list.SelectionChanged += (_, _) => Update();
        bool selecting = false;
        async void Snapshot()
        {
            if (selecting || busy || opening || !dialog.IsVisible) return;
            selecting = true;
            string title = dialog.Title ?? "恢复录屏";
            try
            {
                if (await SaveWindow.CopyDialogRegion(dialog))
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
        dialog.Closing += (_, e) =>
        {
            e.Cancel = busy || selecting;
            if (busy) CancelExport();
        };
        cancel.Click += (_, _) => { if (busy) CancelExport(); else dialog.Close(); };
        open.Click += async (_, _) =>
        {
            if (busy || selecting || opening || list.SelectedItem is not Session entry) return;
            opening = true;
            list.IsEnabled = open.IsEnabled = save.IsEnabled = false;
            try { await OpenLocation(dialog, entry); }
            catch (Exception error)
            {
                status.Foreground = Brush.Parse("#97371B");
                status.Text = error.Message;
            }
            finally
            {
                opening = false;
                list.IsEnabled = open.IsEnabled = save.IsEnabled = true;
            }
        };
        dialog.KeyDown += (_, e) => {
            if (e.Key == Key.F1) { e.Handled = true; Snapshot(); return; }
            if (e.Key == Key.Escape && !selecting)
            {
                e.Handled = true;
                if (busy) CancelExport(); else dialog.Close();
            }
        };
        save.Click += async (_, _) =>
        {
            if (busy || selecting || opening || list.SelectedItem is not Session entry) return;
            bool sealedOnly = complete.IsVisible && complete.IsChecked == true;
            busy = true;
            list.IsEnabled = open.IsEnabled = complete.IsEnabled = save.IsEnabled = false;
            using var source = new CancellationTokenSource();
            operation = source;
            cancel.Content = "取消导出";
            dialog.Title = "恢复录屏 · F1 截图并复制";
            status.Foreground = Brush.Parse("#43605B");
            status.Text = "正在检查片段并导出，请稍候…";
            try
            {
                string path = await Task.Run(() => Export(entry, sealedOnly, source.Token));
                busy = false;
                dialog.Close(path);
            }
            catch (OperationCanceledException) when (source.IsCancellationRequested)
            {
                status.Text = "已取消导出，原始片段已保留。可重新恢复。";
                dialog.Title = "恢复录屏 · 已取消 · F1 截图并复制";
            }
            catch (Exception ex)
            {
                status.Foreground = Brush.Parse("#97371B");
                status.Text = ex.Message;
                dialog.Title = "恢复录屏 · 未完成 · F1 截图并复制";
            }
            finally
            {
                operation = null;
                busy = false;
                cancel.Content = "取消";
                list.IsEnabled = open.IsEnabled = cancel.IsEnabled = complete.IsEnabled = save.IsEnabled = true;
                if (dialog.IsVisible && complete.IsVisible) complete.Focus();
            }
        };
        owner.CaptureDialog = Snapshot;
        try { return await dialog.ShowDialog<string?>(owner); }
        finally { owner.CaptureDialog = null; }
    }

    internal static async Task<string> Export(Session entry, bool sealedOnly, CancellationToken token = default)
    {
        try { return await ExportCopy(entry, sealedOnly, token); }
        catch (IOException e) when (OperatingSystem.IsWindows()
            ? (e.HResult & 0xffff) is 39 or 112 : e.HResult == 28)
        {
            throw new IOException(VolumeFull, e);
        }
    }

    private static async Task<string> ExportCopy(Session entry, bool sealedOnly, CancellationToken token)
    {
        var root = new DirectoryInfo(entry.Path);
        if (!root.Exists || root.LinkTarget != null) throw new IOException("录屏目录已移动，请重新查找。");
        var lease = new FileInfo(Path.Combine(root.FullName, "session.lock"));
        if (!lease.Exists || lease.LinkTarget != null) throw new IOException("录屏目录不完整。");
        using var locked = OpenLease(lease);
        var target = entry.Destination ?? root.Parent!.FullName;
        var ink = FlyPin.Core.RecordingInkTimeline.RecoveryInputs(root);
        var inputs = root.GetFiles().Where(file => file.Name is "size.txt" or "format.txt" ||
            file.Name.StartsWith("clip-", StringComparison.Ordinal) ||
            (!sealedOnly && file.Name.EndsWith(".part.mkv", StringComparison.Ordinal))).Concat(ink).ToArray();
        foreach (var file in inputs)
            if (file.LinkTarget != null || (file.Name is "size.txt" or "format.txt" && file.Length > 64))
                throw new IOException("录制片段或配置无效，原件已保留。");
        using (var workspace = new RecoveryWorkspace(root, inputs, token))
        {
            var work = workspace.Location;
            // Never let a repair modify the original clips or trust a saved manifest.
            foreach (var file in inputs)
            {
                token.ThrowIfCancellationRequested();
                await using var input = file.OpenRead();
                await using var output = new FileStream(Path.Combine(work, file.Name),
                    FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                await input.CopyToAsync(output, token);
            }
            var size = Path.Combine(work, "size.txt");
            string[] dims = (File.Exists(size) ? File.ReadAllText(size) : "320x160").Split('x');
            if (dims.Length != 2) throw new IOException("无法识别原片段尺寸。");
            var info = new ProcessStartInfo(RecordingToolbar.Backend)
            {
                UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
                CreateNoWindow = OperatingSystem.IsWindows(),
                ArgumentList = { work, "False", "--restore", "--region", "0", "0", dims[0], dims[1] }
            };
            token.ThrowIfCancellationRequested();
            // An older bundled recorder ignores this request and keeps its original protocol.
            info.Environment["FLYPIN_RESTORE_CAPABILITY"] = "COPY_SEAL_V1";
            using var worker = Process.Start(info) ?? throw new IOException("录屏组件启动失败。");
            IDisposable? windowsJob = null;
            try
            {
                // Bind before sending recover/export. A closed input pipe alone
                // cannot interrupt an encoder that is already writing a long MP4.
                if (OperatingSystem.IsWindows()) windowsJob = WindowsRecordingJob.Attach(worker);
                // A redirected pipe can be backed by synchronous Windows I/O.
                // Stop waiting even if the pending read itself cannot be cancelled.
                Task<string?> ReadReply() => worker.StandardOutput.ReadLineAsync().WaitAsync(token);
                worker.StandardInput.AutoFlush = true;
                string[] ready = (await ReadReply() ?? "").Split(' ');
                if (ready[0] == "INVALID_STREAMS")
                    throw new IOException("无法核对录屏尺寸或音轨，原件已保留。请检查片段和配置是否匹配。");
                bool copySeal = ready.Length == 5 && ready[4] == "COPY_SEAL_V1";
                if ((ready.Length != 4 && !copySeal) || ready[0] != "READY" ||
                    !int.TryParse(ready[3], out var pending) || pending < 0)
                    throw new IOException("录屏配置或片段序号异常，原件已保留。");
                if (pending > 1) throw new IOException("发现多个中断片段，无法确定顺序。可仅导出完整片段。");
                if (pending == 1)
                {
                    await worker.StandardInput.WriteLineAsync(copySeal ? "recover-copy" : "recover");
                    var restored = await ReadReply();
                    if (copySeal && restored == "REBUILT")
                    {
                        // FFmpeg closed the input. Release only the pending copies
                        // made above, before audio alignment and normalization.
                        foreach (var file in inputs)
                            if (file.Name.EndsWith(".part.mkv", StringComparison.Ordinal))
                                File.Delete(Path.Combine(work, file.Name));
                        token.ThrowIfCancellationRequested();
                        await worker.StandardInput.WriteLineAsync("seal");
                        restored = await ReadReply();
                    }
                    if (restored == "VOLUME_FULL") throw new IOException(VolumeFull);
                    if (restored == "NO_STABLE_SCREEN")
                        throw new IOException("屏幕布局变化前没有可确认的画面，已保留原始片段。若有完整片段，可单独导出。");
                    if (restored?.StartsWith("RECOVERED ", StringComparison.Ordinal) != true)
                        throw new IOException("中断片段恢复失败，原件已保留。请检查保存目录的可用空间和单个文件大小限制后重试。如有完整片段，也可单独导出。");
                }
                await worker.StandardInput.WriteLineAsync(ink.Length == 0 ? "export" : "export-ink");
                var response = await ReadReply();
                if (response == "VOLUME_FULL") throw new IOException(VolumeFull);
                if (response == "INVALID_INK") throw new IOException("标注图层无法读取，录屏原件已保留。");
                if (response == "INVALID_CLIP")
                {
                    await worker.WaitForExitAsync(token);
                    throw new IOException(InvalidClip);
                }
                if (response?.StartsWith("EXPORTED ", StringComparison.Ordinal) != true)
                    throw new IOException("导出失败，请检查片段和目标目录剩余空间。");
                await worker.StandardInput.WriteLineAsync("quit");
                await worker.WaitForExitAsync(token);
                if (worker.ExitCode != 0) throw new IOException("录制恢复进程异常退出。");
                string output = Path.Combine(target, $"FlyPin_恢复_{DateTime.Now:yyyy-MM-dd_HH-mm-ss_fff}.mp4");
                token.ThrowIfCancellationRequested();
                File.Move(Path.Combine(work, "output.mp4"), output);
                return output;
            }
            finally
            {
                try
                {
                    if (!worker.HasExited) { worker.Kill(entireProcessTree: true); worker.WaitForExit(); }
                }
                finally { windowsJob?.Dispose(); }
            }
        }
    }

    private static FileStream OpenLease(FileInfo lease)
    {
        try { return lease.Open(FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new IOException("此录屏仍在使用，请结束录制后重试。"); }
    }
}
