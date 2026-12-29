using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FlyPin.Core;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private static string ComponentDetails(string root, string[] damaged)
    {
        static string Feature(string path) => path switch
        {
            "env/bin/node" or "env/bin/node.exe" => "文字识别与表格提取",
            "env/bin/ffmpeg" or "env/bin/ffmpeg.exe" => "录屏与视频导出",
            "env/bin/libflypin-portal.so" => "Wayland 屏幕共享",
            "env/bin/flypin-capture-guard" => "Linux 录屏",
            "env/bin/wl-copy" => "GNOME Wayland 剪贴板",
            "env/recorder/FlyPin.Camera" => "画中画",
            "env/recorder/FlyPin.Microphone" => "麦克风",
            _ when path.StartsWith("env/ocr/", StringComparison.Ordinal) => "文字识别与表格提取",
            _ when path.StartsWith("env/recorder/", StringComparison.Ordinal) => "录屏与音频",
            _ => "运行组件"
        };
        var lines = new List<string>();
        foreach (var group in damaged.GroupBy(Feature))
        {
            lines.Add($"{group.Key}  ·  {group.Count()} 项");
            foreach (var path in group)
                lines.Add((File.Exists(Path.Combine(root, path)) ? "校验不符  " : "缺失或不可读  ") + path);
        }
        return string.Join(Environment.NewLine, lines);
    }

#if CLASSIC_NATIVE
    private string? repairFixtureRoot;
    private Func<FilePickerOpenOptions,string?>? repairZipPicker;
    private HttpMessageHandler? repairLinkTransport;
#endif
    internal Task ShowRuntimeRepair(Window owner) => RepairToContinue(owner, null);

    internal async Task<bool> RepairToContinue(Window owner, string? nextAction, CancellationToken cancel = default)
    {
        string root = AppContext.BaseDirectory;
#if CLASSIC_NATIVE
        root = repairFixtureRoot ?? root;
#endif
        cancel.ThrowIfCancellationRequested();
        var installation = ComponentInstallation.Detect(root);
        var dialog = new Window { Title = "FlyPin 组件检查与修复", Width = 610, Height = 460,
            MinWidth = 390, MinHeight = 300, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        static TextBlock Note() => new() { TextWrapping = TextWrapping.Wrap };
        var heading = Note();
        var status = Note();
        status.FontSize = 17;
        status.FontWeight = FontWeight.SemiBold;
        var progress = new ProgressBar { IsIndeterminate = true, Height = 3, IsVisible = false };
        var details = new TextBox { IsReadOnly = true, AcceptsReturn = true, Height = 128,
            TextWrapping = TextWrapping.Wrap, IsVisible = false };
        var hint = Note();
        var feedback = Note();
        var scan = new Button { Content = "重新检查" };
        var repair = new Button { Content = "选择离线 ZIP 修复" };
        var fromLink = new Button { Content = "从链接修复…" };
        repair.Classes.Add("accent");
        var close = new Button { Content = "关闭", IsCancel = true };
        var resume = new Button { Content = nextAction, IsVisible = false, Classes = { "accent" } };
        var copy = new Button { Content = "复制检查报告" };
        var location = new Button { Content = "打开程序所在目录" };
        var data = new Button { Content = "打开数据目录" };
        var tools = new WrapPanel { Children = { copy, location, data } };
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right,
            Children = { scan, repair, fromLink, close, resume } };
        foreach (var button in tools.Children.Concat(actions.Children)) button.Margin = new(0, 0, 8, 6);
        var body = new ScrollViewer { Content = new StackPanel { Spacing = 12, Margin = new(0, 0, 12, 0),
            Children = { heading, status, progress, details, hint, tools, feedback } } };
        Grid.SetRow(actions, 1);
        dialog.Content = new Grid { Margin = new(20, 18, 12, 12), RowDefinitions = new("*,Auto"),
            RowSpacing = 12, Children = { body, actions } };
        CancellationTokenSource? running = null;
        string[] repairable = [];
        string report = "";
        bool ready = false;

        void Refresh()
        {
            bool busy = running != null;
            scan.IsEnabled = tools.IsEnabled = !busy;
            copy.IsEnabled = report.Length > 0;
            location.IsEnabled = installation.Folder != null;
            repair.IsVisible = fromLink.IsVisible = repairable.Length > 0;
            repair.IsEnabled = fromLink.IsEnabled = !busy;
            resume.IsVisible = !busy && ready && nextAction != null;
            close.Content = busy ? "停止" : "关闭";
            progress.IsVisible = busy;
        }
        void Present(string summary, string advice, string list = "")
        {
            heading.Text = installation.Label;
            status.Text = summary;
            hint.Text = advice;
            details.Text = list;
            details.IsVisible = list.Length > 0;
            // Only fixed messages and validated component-relative names go into
            // the clipboard. Keep local paths, errors and user-supplied URLs out.
            report = string.Join(Environment.NewLine, installation.Label, summary, list, advice);
        }
        string Recovery(string reason) =>
            reason + "先结束录制，打开数据目录定位资料。退出 FlyPin 后备份该目录。\n" + installation.Recovery;
        void Completed(string result)
        {
            repairable = [];
            RefreshRecordingAvailability();
            ready = true;
            Present("组件修复已完成", nextAction != null ? $"点击“{nextAction}”继续原操作，关闭则不继续。" :
                owner is OcrWindow ? "返回识别窗口即可用原图重试。" : "录屏和恢复入口已刷新。可以重新打开受影响的功能。");
            feedback.Text = result;
            Refresh();
        }
        async Task Run(bool replace)
        {
            if (running != null || replace && repairable.Length == 0) return;
            using var stop = running = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            ready = false;
            feedback.Text = "";
            Refresh();
            try
            {
                if (replace)
                {
                    var options = new FilePickerOpenOptions {
                        Title = "选择 " + installation.RepairZip,
                        FileTypeFilter = [new("FlyPin ZIP") { Patterns = ["*.zip"] }]
                    };
#if CLASSIC_NATIVE
                    if (repairFixtureRoot == null || repairZipPicker == null)
                        throw new IOException("Missing isolated ZIP fixture.");
                    string? path = repairZipPicker(options);
#else
                    var files = await dialog.StorageProvider.OpenFilePickerAsync(options);
                    string? path;
                    try { path = files.FirstOrDefault()?.TryGetLocalPath(); }
                    finally { foreach (var item in files) item.Dispose(); }
#endif
                    if (path == null) return;
                    stop.Token.ThrowIfCancellationRequested();
                    ComponentInstallation.RequireWritable(root, repairable);
                    feedback.Text = "正在核对离线包并修复…";
                    int count = await Task.Run(() => RuntimeRepair.Repair(root, path, stop.Token), stop.Token);
                    Completed(count == 0 ? "组件已经完整。" : $"已修复 {count} 个组件。");
                    return;
                }
                installation = ComponentInstallation.Detect(root);
                repairable = [];
                Present("正在核对组件…", "检查应用依赖 DLL、文字识别、Node、录屏和 FFmpeg 的文件大小、SHA-256 和必要的执行权限。");
                if (!File.Exists(Path.Combine(root, "env", "runtime-manifest.json")))
                {
                    Present("找不到可读取的组件清单", Recovery("缺少可信的本机清单，无法使用 ZIP 修复。"));
                    return;
                }
                var result = await Task.Run(() =>
                {
                    var scanResult = RuntimeRepair.ScanDesktop(root, stop.Token);
                    var lines = new List<string>();
                    if (scanResult.Application.Length != 0)
                        lines.Add("程序依赖缺失或无效\n" + string.Join("\n", scanResult.Application));
                    if (scanResult.Unlisted.Length != 0)
                        lines.Add("组件清单未覆盖\n" + string.Join("\n", scanResult.Unlisted));
                    if (scanResult.Damaged.Length != 0) lines.Add(ComponentDetails(root, scanResult.Damaged));
                    return (Files: scanResult.Damaged, Details: string.Join("\n\n", lines), scanResult.RequiresFullPackage,
                        Blocked: installation.Blocked(root, scanResult.Damaged));
                }, stop.Token);
                stop.Token.ThrowIfCancellationRequested();
                RefreshRecordingAvailability();
                if (result.RequiresFullPackage)
                {
                    Present("程序依赖或组件清单不完整", Recovery("请使用完整包恢复，组件 ZIP 只能替换已登记的文件。"), result.Details);
                    return;
                }
                if (result.Files.Length == 0)
                {
                    ready = true;
                    Present("组件完整。", "已核对程序依赖路径、第三方 DLL 和清单内的组件。此检查不测试摄像头、麦克风和屏幕共享授权。" +
                        (result.Blocked == null ? "" : "\n" + result.Blocked));
                    return;
                }
                string summary = $"检测到 {result.Files.Length} 个组件缺失或校验不符。";
                if (result.Blocked != null) Present(summary, Recovery(result.Blocked), result.Details);
                else
                {
                    repairable = result.Files;
                    Present(summary, "请先结束录制。仅修复清单中的组件，保留设置和截图。\n选择同版文件 " +
                        installation.RepairZip + "，无需解压。", result.Details);
                }
            }
            catch (OperationCanceledException)
            {
                if (replace) feedback.Text = "修复已停止。";
                else Present("检查已停止", "可随时重新检查。");
            }
            catch (Exception error)
            {
                if (!replace || error is UnauthorizedAccessException ||
                    ComponentInstallation.Detect(root).Blocked(root, repairable) != null)
                {
                    repairable = [];
                    Present(replace ? "无法写入组件目录" : "未能完成组件检查",
                        Recovery("请先确认安装文件可读取且清单与当前系统、架构相符。"), replace ? details.Text ?? "" : "");
                }
                feedback.Text = error.Message;
            }
            finally
            {
                running = null;
                Refresh();
                if (cancel.IsCancellationRequested && dialog.IsVisible) dialog.Close(false);
            }
        }

        async Task OpenFolder(string? path)
        {
            try
            {
                if (path == null || !Directory.Exists(path)) throw new IOException("目录不存在或不可访问。");
                using var folder = await dialog.StorageProvider.TryGetFolderFromPathAsync(new Uri(Path.GetFullPath(path)));
                if (folder == null || !await dialog.Launcher.LaunchFileAsync(folder))
                    throw new IOException("请在文件管理器中打开目录。");
                feedback.Text = path;
            }
            catch (Exception error) { feedback.Text = error.Message + "\n" + path; }
        }
        location.Click += async (_, _) => await OpenFolder(installation.Folder);
        data.Click += async (_, _) => await OpenFolder(Portable.Data);
        copy.Click += async (_, _) =>
        {
            try
            {
                await (dialog.Clipboard ?? throw new IOException("剪贴板不可用。")).SetTextAsync(report);
                feedback.Text = "已复制检查报告，未包含本机绝对路径或下载链接。";
            }
            catch (Exception error) { feedback.Text = error.Message; }
        };
        dialog.Opened += async (_, _) => await Run(false);
        scan.Click += async (_, _) => await Run(false);
        repair.Click += async (_, _) => await Run(true);
        fromLink.Click += async (_, _) =>
        {
            if (running != null || repairable.Length == 0 || installation.RepairZip == null) return;
            try
            {
                var result = await DownloadComponents(dialog, root, installation.RepairZip, repairable, cancel);
                if (result != null) Completed(result);
            }
            catch (Exception error) { feedback.Text = error.Message; }
            finally { if (cancel.IsCancellationRequested && dialog.IsVisible) dialog.Close(false); }
        };
        close.Click += (_, _) => dialog.Close();
        resume.Click += (_, _) =>
        {
            if (running == null && ready && nextAction != null && !cancel.IsCancellationRequested) dialog.Close(true);
        };
        dialog.Closing += (_, e) => { if (running != null) { e.Cancel = true; running.Cancel(); } };
        Refresh();
        using var cancellation = cancel.Register(() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (dialog.IsVisible && !HasCaptureChild(dialog)) dialog.Close(false);
        }));
        return await ShowCapturableDialog<bool>(dialog, owner, cancel:cancel) && !closed && !cancel.IsCancellationRequested;
    }

    // ComponentDownload validates each parent on creation. Recheck before the
    // separate repair and cleanup steps in case a folder has since been replaced.
    private static void CheckComponentZip(string cache, string file)
    {
        if (!Path.IsPathFullyQualified(file) || !FolderComparer.Equals(Path.GetDirectoryName(file), cache) ||
            !file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            throw new IOException("修复包不在指定的缓存目录中。");
        for (DirectoryInfo? dir = new(cache); dir != null; dir = dir.Parent)
            if (!dir.Exists || (dir.Attributes & FileAttributes.ReparsePoint) != 0 || dir.LinkTarget != null)
                throw new IOException("安装目录和修复缓存不能使用链接或目录联接。");
        var zip = new FileInfo(file);
        if (!zip.Exists || zip.LinkTarget != null || (zip.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("无法读取修复包，缓存文件不能是链接。");
    }

    private async Task<string?> DownloadComponents(Window owner, string root, string package, string[] damaged,
        CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        ComponentInstallation.RequireWritable(root, damaged);
        var link = new TextBox { PlaceholderText = "https://…", MaxLength = 8192 };
        var mode = new ComboBox { ItemsSource = new[] { "使用系统代理", "直接连接", "指定代理" },
            SelectedIndex = 0, MinWidth = 150 };
        var proxy = new TextBox { IsVisible = false, PlaceholderText = "http://主机:端口", MaxLength = 1024 };
        var route = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 10, Children = { mode, proxy } };
        Grid.SetColumn(proxy, 1);
        var target = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var consent = new CheckBox { Content = "我已确认来源可信、版本和系统架构相同，允许下载并修复。" };
        var fields = new StackPanel { Spacing = 10, Children = {
            new TextBlock { TextWrapping = TextWrapping.Wrap,
                Text = $"请输入 {package} 的 HTTPS 下载直链。请先结束录制。链接和代理设置仅用于本次操作。" },
            link, route, target, consent
        }};
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap,
            Text = "下载后按本机组件清单校验。中断时保留可续传的部分，下次请重新输入同一链接。" };
        var progress = new ProgressBar { IsIndeterminate = true, Height = 4, IsVisible = false };
        var start = new Button { Content = "下载并修复", IsEnabled = false };
        start.Classes.Add("accent");
        var close = new Button { Content = "取消", IsCancel = true };
        var dialog = new Window {
            Title = "从链接修复组件", Width = 552, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel { Margin = new(22), Spacing = 12, Children = {
                fields, progress, status,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 10, Children = { close, start } }
            } }
        };
        CancellationTokenSource? active = null;
        string? result = null;
        (Uri Source, string? Proxy) Addresses()
        {
            string raw = link.Text?.Trim() ?? "";
            if (!Uri.TryCreate(raw, UriKind.Absolute, out var source) || source.Scheme != Uri.UriSchemeHttps ||
                source.Host.Length == 0 || source.UserInfo.Length != 0 || source.Fragment.Length != 0 ||
                raw.Any(char.IsControl) || raw.Contains('\\'))
                throw new ArgumentException("请输入不含账号、密码或片段标识的 HTTPS 直链。");
            if (mode.SelectedIndex == 0) return (source, null);
            if (mode.SelectedIndex == 1) return (source, "");
            string server = proxy.Text?.Trim() ?? "";
            if (!Uri.TryCreate(server, UriKind.Absolute, out var address) ||
                address.Scheme is not ("http" or "https") || address.Host.Length == 0 ||
                address.UserInfo.Length != 0 || address.AbsolutePath != "/" || address.Query.Length != 0 ||
                address.Fragment.Length != 0 || server.Any(char.IsControl) || server.Contains('\\'))
                throw new ArgumentException("请输入 HTTP 或 HTTPS 代理地址，只填写主机和端口。");
            return (source, address.AbsoluteUri);
        }
        void Changed()
        {
            consent.IsChecked = false;
            start.IsEnabled = false;
            start.Content = "下载并修复";
            try
            {
                var (source, _) = Addresses();
                target.Text = $"下载服务器  {source.IdnHost} · 端口 {source.Port}    最多允许 5 次 HTTPS 跳转";
                consent.IsEnabled = true;
            }
            catch (Exception error) when (error is ArgumentException or UriFormatException)
            {
                target.Text = error is UriFormatException ? "服务器地址无效。" : error.Message;
                consent.IsEnabled = false;
            }
        }
        void Stop()
        {
            if (active == null || active.IsCancellationRequested) return;
            close.IsEnabled = false;
            status.Text = "正在停止…";
            active.Cancel();
        }
        link.TextChanging += (_, _) => Changed();
        proxy.TextChanging += (_, _) => Changed();
        mode.SelectionChanged += (_, _) => { proxy.IsVisible = mode.SelectedIndex == 2; Changed(); };
        consent.IsCheckedChanged += (_, _) => start.IsEnabled = consent.IsChecked == true && active == null;
        close.Click += (_, _) => { if (active == null) dialog.Close(); else Stop(); };
        dialog.Closing += (_, args) => { if (active != null) { args.Cancel = true; Stop(); } };
        start.Click += async (_, _) =>
        {
            if (active != null || consent.IsChecked != true || result != null || cancel.IsCancellationRequested) return;
            using var request = active = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            fields.IsEnabled = start.IsEnabled = false;
            close.Content = "停止";
            progress.IsVisible = true;
            bool downloading = false;
            string cache = Path.Combine(root, "env", "temp", "ComponentRepair");
            string? archive = null;
            try
            {
                var (source, server) = Addresses();
                ComponentInstallation.RequireWritable(root, damaged);
                status.Text = "正在连接并检查续传条件…";
                downloading = true;
                var bytes = new Progress<long>(received =>
                {
                    if (downloading && active == request && !request.IsCancellationRequested)
                        status.Text = $"已下载 {received / 1048576d:F1} MB";
                });
#if CLASSIC_NATIVE
                if (repairLinkTransport == null || repairFixtureRoot != root)
                    throw new IOException("Missing isolated component transport.");
                archive = await ComponentDownload.FetchAsync(source, cache, repairLinkTransport, request.Token, bytes);
#else
                archive = await ComponentDownload.FetchAsync(source, cache, server, request.Token, bytes);
#endif
                downloading = false;
                request.Token.ThrowIfCancellationRequested();
                status.Text = "正在校验完整 ZIP 和本地组件…";
                CheckComponentZip(cache, archive);
                ComponentInstallation.RequireWritable(root, damaged);
                int count = await Task.Run(() => RuntimeRepair.Repair(root, archive, request.Token), request.Token);
                result = count == 0 ? "组件已经完整。" : $"已修复 {count} 个组件。";
                status.Text = result;
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested)
            {
                status.Text = downloading ? "下载已停止。若服务器支持续传，可用相同链接继续。" : "修复已停止。";
            }
            catch (Exception error)
            {
                // Network errors may contain signed URLs or proxy details.
                status.Text = downloading && error is not InvalidDataException
                    ? "下载未完成。请检查网络、代理、HTTPS 链接和安装目录的写入权限。若服务器支持续传，可用相同链接继续。" : error.Message;
            }
            finally
            {
                downloading = false;
                // Only complete ZIPs reach this point. Interrupted transfers
                // retain ComponentDownload's validated .part and .etag pair.
                if (archive != null)
                {
                    try
                    {
                        CheckComponentZip(cache, archive);
                        File.Delete(archive);
                        if (!Directory.EnumerateFileSystemEntries(cache).Any()) Directory.Delete(cache);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        status.Text += "修复缓存未能清理，请检查 env/temp/ComponentRepair。";
                        if (result != null) result = status.Text;
                    }
                }
                active = null;
                progress.IsVisible = false;
                close.Content = "关闭";
                close.IsEnabled = true;
                fields.IsEnabled = result == null;
                start.IsEnabled = result == null && consent.IsChecked == true;
                start.IsVisible = result == null;
                if (result == null) start.Content = "重试下载并修复";
                if (cancel.IsCancellationRequested && dialog.IsVisible) dialog.Close();
            }
        };
        dialog.Opened += (_, _) => { Changed(); link.Focus(); };
        using var cancellation = cancel.Register(() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (dialog.IsVisible && active == null) dialog.Close();
        }));
        try { await ShowCapturableDialog<bool>(dialog, owner, cancel:cancel); }
        finally { link.Clear(); proxy.Clear(); }
        return result;
    }
}
