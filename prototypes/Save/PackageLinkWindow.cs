using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FlyPin.Updates;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private async Task ShowPackageLink(Window owner)
    {
        var installation = ComponentInstallation.Detect(AppContext.BaseDirectory);
        if (installation.UpdateFormats.Length == 0) throw new IOException(installation.Recovery);
        var dialog = new Window
        {
            Title = "从链接更新", Width = 608, Height = 568, MinWidth = 430, MinHeight = 360,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        static TextBlock Note(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };
        static string Size(long bytes) => bytes >= 1048576 ? $"{bytes / 1048576d:0.##} MiB" : $"{bytes:N0} 字节";
        var heading = Note(installation.Label);
        heading.FontSize = 16;
        heading.FontWeight = FontWeight.SemiBold;
        var link = new TextBox { PlaceholderText = "https://…/catalog.json", MaxLength = 8192 };
        ConfigureEditor(link);
        AutomationProperties.SetName(link, "签名清单链接");
        var formats = new ComboBox { ItemsSource = installation.UpdateFormats, SelectedIndex = 0,
            IsVisible = installation.UpdateFormats.Length > 1, MinWidth = 106 };
        AutomationProperties.SetName(formats, "更新包格式");
        var check = new Button { Content = "检查版本" };
        var summary = Note("");
        summary.FontWeight = FontWeight.SemiBold;
        var notes = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = true, MinHeight = 62, MaxHeight = 104 };
        AutomationProperties.SetName(notes, "版本说明");
        var instructions = Note("");
        var choose = new Button { Content = "选择目录…" };
        var folder = new TextBox { IsReadOnly = true, PlaceholderText = "选择存放更新包的父目录" };
        AutomationProperties.SetName(folder, "下载位置");
        Grid.SetColumn(choose, 1);
        var location = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8, Children = { folder, choose } };
        var reviewPanel = new StackPanel { Spacing = 10, IsVisible = false,
            Children = { summary, notes, instructions, location } };
        var progress = new ProgressBar { Height = 5, IsVisible = false };
        var status = Note("");
        var download = new Button { IsVisible = false, Content = "下载并核对" };
        download.Classes.Add("accent");
        var locate = new Button { Content = "打开文件夹", IsVisible = false };
        var close = new Button { Content = "关闭", IsCancel = true };
        var body = new StackPanel { Margin = new(0, 0, 12, 0), Spacing = 12, Children = {
            heading, Note("粘贴可信来源的 HTTPS 清单链接，不含账号或查询参数。点击“检查版本”才联网读取清单，核对签名后再由你决定是否下载。"),
            link, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { formats, check } },
            reviewPanel
        }};
        var footer = new StackPanel { Spacing = 10, Children = { progress, status,
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right,
                Children = { locate, download, close } }
        }};
        Grid.SetRow(footer, 1);
        dialog.Content = new Grid { RowDefinitions = new("*,Auto"), RowSpacing = 12, Margin = new(20),
            Children = { new ScrollViewer { Content = body }, footer } };

        LinkedPackage? package = null;
        string? destination = null, inbox = null, result = null;
        CancellationTokenSource? running = null;
        bool done = false, closeAfterStop = false;
        void Refresh()
        {
            bool idle = running == null;
            link.IsEnabled = formats.IsEnabled = choose.IsEnabled = locate.IsEnabled = idle;
            check.IsEnabled = idle && !string.IsNullOrWhiteSpace(link.Text) && formats.SelectedIndex >= 0;
            download.IsEnabled = idle && (inbox != null || destination != null);
            close.Content = idle ? "关闭" : "取消";
            close.IsEnabled = running?.IsCancellationRequested != true;
        }

        void Reset()
        {
            package = null;
            destination = inbox = result = null;
            choose.IsVisible = true;
            reviewPanel.IsVisible = download.IsVisible = locate.IsVisible = false;
            folder.Text = notes.Text = status.Text = summary.Text = instructions.Text = "";
            Refresh();
        }

        void Cancel()
        {
            if (running is not { IsCancellationRequested: false } active) return;
            close.IsEnabled = false;
            status.Text = "正在取消…";
            active.Cancel();
        }

        async Task Run(Func<CancellationToken, Task> action)
        {
            if (done || running != null) return;
            using var stop = running = new CancellationTokenSource();
            Refresh();
            try { await action(stop.Token); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                status.Text = "已取消，未安装更新。服务器支持续传时，可用原链接和目录继续下载。";
            }
            catch (Exception error) when (error is HttpRequestException or OperationCanceledException or TimeoutException)
            {
                status.Text = "无法完成下载。请检查网络和清单链接，或从原渠道取得完整更新包。";
            }
            catch (Exception error) { status.Text = error.Message; }
            finally
            {
                running = null;
                progress.IsVisible = false;
                Refresh();
                if (closeAfterStop && !done) dialog.Close(false);
            }
        }

        link.TextChanging += (_, _) => Reset();
        formats.SelectionChanged += (_, _) => Reset();
        check.Click += async (_, _) => await Run(async token =>
        {
            Reset();
            string address = link.Text?.Trim() ?? "";
            if (formats.SelectedItem is not string format) throw new IOException("请选择更新包格式。");
            progress.IsVisible = progress.IsIndeterminate = true;
            status.Text = "正在读取清单并核对签名…";
            var review = await LinkedPackage.CheckAsync(address, format, token);
            token.ThrowIfCancellationRequested();
            if (done || link.Text?.Trim() != address || formats.SelectedItem as string != format) return;
            package = review;
            summary.Text = $"签名有效　版本 {review.Catalog.Version}　{Size(review.Item.Length)}\n{review.Item.Asset}";
            notes.Text = review.Catalog.Notes;
            instructions.Text = review.Instructions;
            reviewPanel.IsVisible = true;
            location.IsVisible = false;
            status.Text = "";
            if (review.Item.Action == UpdateAction.Current) return;
            if (PortableLaunch.Managed)
            {
                if (review.Item.Action != UpdateAction.Stage) return;
                if (installation.Folder == null)
                {
                    status.Text = "无法确定托管更新目录，请通过原安装渠道更新。";
                    return;
                }
                inbox = Path.Combine(installation.Folder, "incoming");
                instructions.Text = "核对完整包后导入受管更新目录。关闭设置后可确认安装，不会自动退出或安装。";
                download.Content = "下载并导入";
            }
            else
            {
                location.IsVisible = true;
                status.Text = "请选择父目录。下载后会新建子目录，存放完整包和签名清单，不会自动运行。";
            }
            download.IsVisible = true;
        });

        choose.Click += async (_, _) => await Run(async token =>
        {
            if (package == null || PortableLaunch.Managed) return;
            const string title = "选择更新包保存目录";
            string? path = null;
            bool portal = false;
            if (DesktopCapture.UsesPortal)
                (portal, path) = await FolderPortal.Choose(dialog, title, destination, token);
            token.ThrowIfCancellationRequested();
            if (!portal)
            {
                var picked = await dialog.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title });
                using var selected = picked.FirstOrDefault();
                token.ThrowIfCancellationRequested();
                if (selected == null) return;
                path = selected.TryGetLocalPath() ?? throw new IOException("请选择本地目录。");
            }
            if (path == null) return;
            folder.Text = destination = path;
            status.Text = "下载后将核对长度和 SHA-256。服务器支持续传时，可用相同链接和目录继续下载。";
        });
        download.Click += async (_, _) => await Run(async token =>
        {
            if (package is not { } review || result != null || (destination == null) == (inbox == null)) return;
            progress.IsIndeterminate = false;
            progress.Maximum = review.Item.Length;
            progress.Value = 0;
            progress.IsVisible = true;
            status.Text = "正在连接…";
            var report = new Progress<long>(bytes =>
            {
                if (running?.Token != token || token.IsCancellationRequested || done) return;
                progress.Value = Math.Clamp(bytes, 0L, review.Item.Length);
                status.Text = $"正在下载并核对　{Size(bytes)} / {Size(review.Item.Length)}";
            });
            string saved = await review.DownloadAsync(destination, inbox, report, token);
            if (done || closed) return;
            result = saved;
            download.IsVisible = choose.IsVisible = false;
            locate.IsVisible = location.IsVisible = true;
            folder.Text = result;
            if (inbox == null) status.Text = "下载完成，文件与签名清单一致。可按上方步骤安装。";
            else
            {
                ++offerGeneration;
                offeredVersion = review.Catalog.Version.ToString();
                UpdateLabel.Text = "已导入本地更新 " + offeredVersion;
                UpdateNotice.IsVisible = true;
                status.Text = "已核对并导入。关闭设置后，在主窗口确认更新，或按 Ctrl+Shift+U 手动检查。";
            }
        });
        locate.Click += async (_, _) => await Run(async token =>
        {
            if (result == null) return;
            using var item = await dialog.StorageProvider.TryGetFolderFromPathAsync(new Uri(result));
            token.ThrowIfCancellationRequested();
            if (item == null || !await dialog.Launcher.LaunchFileAsync(item))
                throw new IOException("请使用文件管理器打开 " + result);
        });
        close.Click += (_, _) => { if (running == null) dialog.Close(false); else Cancel(); };
        dialog.Closing += (_, e) =>
        {
            if (running == null) return;
            e.Cancel = closeAfterStop = true;
            Cancel();
        };
        dialog.Closed += (_, _) => { done = true; running?.Cancel(); };
        dialog.Opened += (_, _) => { Refresh(); link.Focus(); };
        await ShowSettingsDialog(dialog, owner);
    }
}
