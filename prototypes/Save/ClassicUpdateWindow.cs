using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FlyPin.Updates;

namespace FlyPin.Desktop;

// Version checks, downloads and the final restart are separate user actions.
// A local catalog has no transfer delegate. The host must revalidate its
// package and the reviewed version before asking to restart.
internal enum UpdateOrigin { ManagedInbox, LocalPackage, LinkedCatalog }

internal sealed record UpdatePreview(string Version, string Minimum, string Notes, string Instructions,
    string Asset, long Bytes, UpdateAction Action,
    Func<string?, string?, IProgress<long>, CancellationToken, Task<string>>? Download,
    UpdateOrigin Origin = UpdateOrigin.ManagedInbox, string? Format = null)
{
    internal static UpdatePreview Create(PackageCatalog catalog, PackageCatalog.Selection item, string root,
        Func<string?, string?, IProgress<long>, CancellationToken, Task<string>>? download = null)
    {
        var action = item.Action;
        if (action == UpdateAction.Stage && item.IsDesktop && FlyPin.Core.RuntimeRepair.WindowsRuntimeMissing(root))
            action = UpdateAction.FullMigration;
        string instructions = action switch
        {
            UpdateAction.FullMigration when item.IsDesktop => item.Format == "zip"
                ? "请备份 env/data，将完整便携 ZIP 解压到新目录。用新版迁移资料，保留原目录。"
                : "请备份 env/data，退出 FlyPin 后运行完整安装包。安装时选择原目录，保留用户资料。",
            UpdateAction.Stage when download == null => "已核对本地签名清单。继续后会核对完整包并再次确认重启。",
            _ => OfflinePackage.Describe(item)
        };
        return new(catalog.Version.ToString(), catalog.MinimumVersion.ToString(), catalog.Notes,
            instructions, item.Asset, item.Length, action, download,
            download == null ? UpdateOrigin.ManagedInbox : UpdateOrigin.LinkedCatalog, item.Format);
    }
}

internal sealed class ClassicUpdateWindow : Window
{
    private readonly TextBlock state = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBox notes = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true };
    private readonly TextBox link = new() { PlaceholderText = "https://…/catalog.json", MaxLength = 8192 };
    private readonly ComboBox formats = new() { MinWidth = 88 };
    private readonly ProgressBar progress = new() { Height = 6, IsVisible = false };
    private readonly Button primary = new() { Content = "检查版本", MinWidth = 132, IsDefault = true };
    private readonly Button close = new() { Content = "关闭", Width = 100 };
    private readonly Button skip = new() { Content = "跳过此版本", Width = 120, IsVisible = false };
    private readonly Grid address = new() { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 6 };
#if CLASSIC_NATIVE
    internal Func<CancellationToken, Task<string?>>? PickDownloadFolder { get; init; }
#endif
    private readonly Button offline = new() { Content = "离线更新…" };
    private readonly Func<string, string, CancellationToken, Task<UpdatePreview?>> check;
    private readonly Action<string> skipVersion;
    private readonly Action<string> failed;
    private readonly bool fromSettings;
    private readonly bool ordinaryLocal;
    private readonly string? inbox;
    private readonly string version = typeof(SaveWindow).Assembly.GetName().Version!.ToString(3);
    private readonly string initial;
    private UpdatePreview? offer;
    private string? destination, completed;
    private bool closeWhenStopped, closed;
    private CancellationTokenSource? running;
    internal string? AcceptedVersion { get; private set; }
    internal string? ImportedVersion { get; private set; }
    internal string? SkippedVersion { get; private set; }

    internal ClassicUpdateWindow(ComponentInstallation installation, string? managedInbox, bool settings,
        string history, Func<string, string, CancellationToken, Task<UpdatePreview?>> read,
        Action<string> skipAction, Action<string> failure, Func<Window, Task> showOffline,
        bool ordinaryLocal = false, UpdatePreview? startupOffer = null)
    {
        inbox = managedInbox;
        this.ordinaryLocal = ordinaryLocal;
        fromSettings = settings;
        check = read;
        skipVersion = skipAction;
        failed = failure;
        Width = 540;
        Height = 330 + 41;
        Title = "FlyPin 更新";
        CanResize = CanMaximize = CanMinimize = ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ClassicCaptureFields.Apply(this);
        string localFolder = OperatingSystem.IsWindows() ? "程序目录 incoming" : Path.Combine(Portable.Data, "incoming");
        initial = installation.Label + "\n" + (ordinaryLocal
            ? $"手动检查默认读取{localFolder} 中的签名清单和完整包。粘贴的清单链接仅用于本次检查。"
            : inbox == null
            ? "粘贴签名清单链接，点击“检查版本”后读取。也可以使用完整离线包。"
            : "优先检查已导入的本地更新。粘贴签名清单链接后，可手动检查其他版本。")
            + (history.Length == 0 ? "" : "\n\n" + history);
        AutomationProperties.SetName(link, "签名清单链接");
        AutomationProperties.SetName(notes, "更新内容");
        AutomationProperties.SetName(formats, "更新包格式");
        AutomationProperties.SetName(progress, "下载进度");
        SaveWindow.ConfigureEditor(link);
        SaveWindow.ConfigureEditor(notes);
        // Manual checks reopen independently of a dismissed startup notice.
        // A ZIP-only Mac catalog must still work with DMG first in the list.
        string[] choices = ordinaryLocal && installation.UpdateFormats.Length > 1
            ? ["自动", .. installation.UpdateFormats] : installation.UpdateFormats;
        formats.ItemsSource = choices;
        formats.SelectedIndex = Math.Max(0, Array.IndexOf(choices, startupOffer?.Format));
        formats.IsVisible = installation.UpdateFormats.Length > 1;
        address.Children.Add(link);
        address.Children.Add(formats);
        Grid.SetColumn(formats, 1);
        state.VerticalAlignment = VerticalAlignment.Center;
        state.Margin = new Thickness(3, 0);
        notes.Margin = new Thickness(3);
        notes.CornerRadius = link.CornerRadius = new CornerRadius(10);
        notes.Padding = new Thickness(9, 6);
        ScrollViewer.SetVerticalScrollBarVisibility(notes, ScrollBarVisibility.Visible);
        progress.Height = 24;
        progress.Margin = new Thickness(3, 0);
        progress.VerticalAlignment = VerticalAlignment.Center;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 6, Margin = new Thickness(3, 0), Children = { offline, skip, close, primary } };
        foreach (var button in new[] { offline, skip, close, primary })
        {
            button.Height = 34;
            button.CornerRadius = new CornerRadius(11);
            button.VerticalAlignment = button.VerticalContentAlignment = VerticalAlignment.Center;
            button.HorizontalContentAlignment = HorizontalAlignment.Center;
            button.Padding = new Thickness(8, 3);
            button.Bind(Button.BackgroundProperty, button.GetResourceObservable(button == primary ? "FlyPinMint" : "FlyPinPanel"));
            button.Bind(Button.ForegroundProperty, button.GetResourceObservable(button == primary ? "FlyPinAccentText" : "FlyPinLight"));
            button.Bind(Button.BorderBrushProperty, button.GetResourceObservable(button == primary ? "FlyPinMint" : "FlyPinEdge"));
        }
        var body = new Grid { Margin = new Thickness(16, 5, 16, 12), RowDefinitions = new("Auto,48,*,30,42") };
        foreach (var control in new Control[] { address, state, notes, progress, buttons })
        {
            Grid.SetRow(control, body.Children.Count);
            body.Children.Add(control);
        }
        Grid.SetRow(body, 1);
        Content = new Grid { RowDefinitions = new("41,*"), Children = { SaveWindow.ClassicTitleStrip("版本更新"), body } };
        link.TextChanging += (_, _) => Reset();
        formats.SelectionChanged += (_, _) => Reset();
        primary.Click += async (_, _) => await Next();
        close.Click += (_, _) => CancelOrClose();
        skip.Click += (_, _) =>
        {
            if (running != null || offer == null || closed) return;
            try { skipVersion(offer.Version); SkippedVersion = offer.Version; Close(false); }
            catch (Exception ex) { state.Text = "无法保存跳过设置。" + ex.Message; }
        };
        offline.Click += async (_, _) =>
        {
            if (running != null || closed) return;
            try
            {
                if (offer != null)
                {
                    Reset();
                    link.Focus();
                    return;
                }
                await showOffline(this);
                if (inbox != null && !closed && string.IsNullOrWhiteSpace(link.Text)) await Check();
            }
            catch (Exception ex) { if (!closed) state.Text = ex.Message; }
        };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; CancelOrClose(); } };
        Closing += (_, e) =>
        {
            if (running == null) return;
            e.Cancel = closeWhenStopped = true;
            CancelOrClose();
        };
        Closed += (_, _) => { closed = true; running?.Cancel(); };
        Opened += async (_, _) =>
        {
            if (inbox != null || ordinaryLocal) await Check(startupOffer);
            else link.Focus();
        };
        Reset();
    }

    private void CancelOrClose()
    {
        if (running == null) { Close(false); return; }
        if (running.IsCancellationRequested) return;
        state.Text = "正在取消…";
        close.IsEnabled = false;
        running.Cancel();
    }

    private void Reset()
    {
        if (running != null || closed) return;
        offer = null;
        destination = completed = null;
        address.IsVisible = true;
        offline.Content = "离线更新…";
        progress.IsVisible = false;
        notes.Text = initial;
        state.Text = $"当前版本 {version}";
        primary.Content = "检查版本";
        skip.IsVisible = false;
        Refresh();
    }

    private void Refresh()
    {
        bool idle = running == null;
        link.IsEnabled = formats.IsEnabled = offline.IsEnabled = skip.IsEnabled = idle;
        primary.IsEnabled = idle && (inbox != null || ordinaryLocal || !string.IsNullOrWhiteSpace(link.Text));
        if (idle) { close.Content = "关闭"; close.IsEnabled = true; }
    }

    private async Task Run(string action, Func<CancellationToken, Task> work)
    {
        if (running != null || closed) return;
        using var stop = running = new CancellationTokenSource();
        close.Content = "取消" + action;
        Refresh();
        try { await work(stop.Token); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            if (!closed) state.Text = "已取消" + action + "。可重试。";
        }
        catch (Exception error)
        {
            if (closed) return;
            state.Text = error switch
            {
                TimeoutException or OperationCanceledException => action + "超时，请重试。",
                HttpRequestException => action + "失败。请检查网络或清单链接后重试。",
                UnauthorizedAccessException => "没有写入权限，请重新选择目录。",
                _ => action + "失败。" + error.Message
            };
            failed(state.Text);
            if (offer != null && completed == null) destination = null;
        }
        finally
        {
            running = null;
            progress.IsVisible = completed != null;
            if (!closed)
            {
                Refresh();
                if (closeWhenStopped) Close(false);
            }
        }
    }

    private Task Check(UpdatePreview? startupOffer = null)
    {
        if (running != null || closed) return Task.CompletedTask;
        Reset();
        return Run("检查", async token =>
        {
            if (formats.SelectedItem is not string format) throw new IOException("请选择更新包格式。");
            string source = link.Text?.Trim() ?? "";
            bool local = startupOffer != null ? startupOffer.Origin == UpdateOrigin.LocalPackage :
                ordinaryLocal && source.Length == 0;
            state.Text = local ? "正在检查本地更新…" : "正在检查更新…";
            primary.Content = "重新检查";
            progress.IsVisible = progress.IsIndeterminate = true;
            var result = startupOffer ?? await check(source, format == "自动" ? "" : format, token);
            token.ThrowIfCancellationRequested();
            if (closed) return;
            if (result == null)
            {
                state.Text = "暂未发现可用的本地更新。";
                return;
            }
            // A startup preview has no text in the address field. Its origin
            // tells us whether the entire local package was verified.
            local = result.Origin == UpdateOrigin.LocalPackage;
            string instruction = CanStage(result) && result.Download != null
                ? "下载并校验完成后，可选择安装并重启。关闭窗口会保留已下载的更新。"
                : result.Instructions;
            notes.Text = result.Notes + "\n\n" + result.Asset + "　" + Size(result.Bytes) + "\n" + instruction;
            notes.CaretIndex = 0;
            if (result.Action is UpdateAction.Current or UpdateAction.Skip)
            {
                state.Text = local ? $"本地没有高于当前版本 {version} 的更新。" :
                    result.Action == UpdateAction.Current ? $"已是最新版（{version}）。" : $"已跳过版本 {result.Version}。";
                return;
            }
            state.Text = local ? $"当前版本 {version}    ·    本地候选 {result.Version}（完整包已校验）" :
                result.Action == UpdateAction.FullMigration
                ? System.Version.TryParse(result.Minimum, out var minimum) && minimum > System.Version.Parse(version)
                    ? $"更新至 {result.Version} 需要至少 {result.Minimum}，请使用完整包迁移。"
                    : $"新版 {result.Version} 需要更新运行组件，请下载完整包。"
                : $"当前版本 {version}    ·    可更新至 {result.Version}";
            offer = result;
            address.IsVisible = false;
            offline.Content = "更改来源…";
            skip.IsVisible = inbox != null || ordinaryLocal;
            if (local) primary.Content = "重新检查";
            else if (result.Download != null)
                primary.Content = result.Action == UpdateAction.FullMigration ? "下载完整包…" : "下载更新";
            else if (CanStage(result)) ShowRestart();
            else
            {
                offer = null;
                address.IsVisible = true;
                offline.Content = "离线更新…";
                skip.IsVisible = false;
                primary.Content = "重新检查";
            }
        });
    }

    private static string Size(long value) => value >= 1048576 ? $"{value / 1048576d:0.##} MiB" : $"{value:N0} 字节";
    private bool CanStage(UpdatePreview review) => inbox != null && review.Action == UpdateAction.Stage;
    private void ShowRestart()
    {
        primary.Content = fromSettings ? "应用设置并继续…" : "确认安装…";
    }

    private async Task<string?> PickFolder(CancellationToken token)
    {
#if CLASSIC_NATIVE
        if (PickDownloadFolder != null) return await PickDownloadFolder(token);
#endif
        const string title = "选择更新包保存目录";
        if (DesktopCapture.UsesPortal)
        {
            var (available, path) = await FolderPortal.Choose(this, title, destination, token);
            if (available) return path;
        }
        token.ThrowIfCancellationRequested();
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title });
        using var item = folders.FirstOrDefault();
        token.ThrowIfCancellationRequested();
        return item == null ? null : item.TryGetLocalPath() ?? throw new IOException("请选择本地保存目录。");
    }

    private async Task Next()
    {
        if (running != null || closed) return;
        if (offer is not { } review || review.Origin == UpdateOrigin.LocalPackage) { await Check(); return; }
        if (CanStage(review) && (review.Download == null || completed != null))
        {
            AcceptedVersion = review.Version;
            Close(true);
            return;
        }
        if (completed != null)
        {
            await Run("打开", async token =>
            {
                using var folder = await StorageProvider.TryGetFolderFromPathAsync(new Uri(completed));
                token.ThrowIfCancellationRequested();
                if (folder == null || !await Launcher.LaunchFileAsync(folder))
                    throw new IOException("请使用文件管理器打开 " + completed);
            });
            return;
        }
        if (review.Download == null) return;
        await Run("下载", async token =>
        {
            bool staged = CanStage(review);
            if (!staged)
            {
                destination ??= await PickFolder(token);
                token.ThrowIfCancellationRequested();
                if (destination == null) return;
            }
            state.Text = "正在下载 " + review.Version + "…";
            primary.Content = "重试下载";
            progress.IsIndeterminate = false;
            progress.Maximum = review.Bytes;
            progress.Value = 0;
            progress.IsVisible = true;
            var report = new Progress<long>(value =>
            {
                if (running?.Token != token || token.IsCancellationRequested || closed || completed != null) return;
                progress.Value = Math.Clamp(value, 0L, review.Bytes);
                state.Text = $"正在下载并核对　{Size(value)} / {Size(review.Bytes)}";
            });
            var saved = await review.Download(staged ? null : destination, staged ? inbox : null, report, token);
            if (closed) return;
            // DownloadAsync only returns after publishing the verified file.
            // A cancellation racing with that point must not hide the saved path.
            completed = saved;
            progress.Value = progress.Maximum;
            skip.IsVisible = false;
            if (staged)
            {
                ImportedVersion = review.Version;
                state.Text = "更新校验通过。安装后 FlyPin 将重新启动。";
                primary.Content = fromSettings ? "应用设置并安装" : "安装并重启";
            }
            else
            {
                state.Text = "更新包校验通过。请按下方说明安装。";
                notes.Text = review.Instructions + "\n\n" + saved;
                primary.Content = "打开文件夹";
            }
        });
    }
}
