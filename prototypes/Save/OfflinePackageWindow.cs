using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FlyPin.Updates;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private async Task ShowOfflinePackage(Window owner)
    {
        var installation = ComponentInstallation.Detect(AppContext.BaseDirectory);
        if (installation.UpdateFormats.Length == 0) throw new IOException(installation.Recovery);
        var dialog = new Window
        {
            Title = "离线更新", Width = 560, Height = 486, MinWidth = 410, MinHeight = 340,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        static TextBlock Note(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };
        var heading = Note(installation.Label);
        heading.FontSize = 16;
        heading.FontWeight = FontWeight.SemiBold;
        var formats = new ComboBox
        {
            ItemsSource = installation.UpdateFormats, SelectedIndex = 0, MinWidth = 112,
            IsVisible = installation.UpdateFormats.Length > 1
        };
        Avalonia.Automation.AutomationProperties.SetName(formats, "更新包格式");
        var pick = new Button { Content = "选择签名清单…" };
        var summary = Note("");
        var notes = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            MinHeight = 72, MaxHeight = 124, IsVisible = false };
        var status = Note("");
        var verify = new Button { Content = "核对文件", IsVisible = false };
        verify.Classes.Add("accent");
        var progress = new ProgressBar { Height = 5, IsVisible = false };
        var locate = new Button { Content = "打开所在文件夹", IsVisible = false };
        var close = new Button { Content = "关闭", IsCancel = true };
        var select = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { formats, pick } };
        var body = new StackPanel { Margin = new(0, 0, 12, 0), Spacing = 12, Children = {
            heading, Note("把完整更新包与签名清单 catalog.json 放在同一目录。选择清单后，FlyPin 会按本机架构和安装方式匹配文件。"),
            select, summary, notes, progress, status
        }};
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 10, Children = { locate, verify, close } };
        Grid.SetRow(buttons, 1);
        dialog.Content = new Grid { RowDefinitions = new("*,Auto"), RowSpacing = 14,
            Margin = new(20), Children = { new ScrollViewer { Content = body }, buttons } };
        OfflinePackage? package = null;
        UpdatePreview? preview = null;
        string? inbox = null, resultFolder = null;
        CancellationTokenSource? running = null;
        bool done = false;

        void Reset()
        {
            package = null;
            preview = null;
            inbox = resultFolder = null;
            verify.IsVisible = notes.IsVisible = locate.IsVisible = false;
            summary.Text = status.Text = notes.Text = "";
        }

        void Busy(bool busy)
        {
            pick.IsEnabled = formats.IsEnabled = verify.IsEnabled = !busy;
            close.Content = busy ? "取消" : "关闭";
            progress.IsVisible = busy;
        }
        formats.SelectionChanged += (_, _) => Reset();
        dialog.Closed += (_, _) => { done = true; running?.Cancel(); };
        close.Click += (_, _) => { if (running != null) running.Cancel(); else dialog.Close(false); };
        pick.Click += async (_, _) =>
        {
            if (running != null) return;
            using var stop = running = new CancellationTokenSource();
            progress.IsIndeterminate = true;
            Busy(true);
            try
            {
                var files = await dialog.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions {
                    Title = "选择 FlyPin 签名清单", AllowMultiple = false,
                    FileTypeFilter = [new("签名清单") { Patterns = ["*.json"] }]
                });
                string? path;
                try { path = files.FirstOrDefault()?.TryGetLocalPath(); }
                finally { foreach (var file in files) file.Dispose(); }
                if (files.Count == 0 || done) return;
                Reset();
                if (path == null) throw new IOException("请选择本地签名清单。");
                var format = installation.UpdateFormats[formats.SelectedIndex];
                var review = await Task.Run(() => OfflinePackage.Read(path, format), stop.Token);
                stop.Token.ThrowIfCancellationRequested();
                preview = FlyPin.Desktop.UpdatePreview.Create(review.Catalog, review.Item, AppContext.BaseDirectory);
                package = review;
                summary.Text = $"清单签名有效　版本 {review.Catalog.Version}　{review.Item.Length / 1048576.0:0.##} MiB\n{review.Item.Asset}";
                notes.Text = review.Catalog.Notes;
                notes.IsVisible = true;
                if (review.Item.Action == UpdateAction.Current) { status.Text = review.Instructions; return; }
                if (PortableLaunch.Managed && preview.Action == UpdateAction.Stage && installation.Folder != null)
                    inbox = Path.Combine(installation.Folder, "incoming");
                verify.Content = inbox == null ? "核对文件" : "核对并导入";
                verify.IsVisible = true;
                status.Text = inbox == null
                    ? "核对文件长度和 SHA-256 后显示安装步骤。不会自动运行或覆盖文件。"
                    : "核对后导入受管更新目录，原有清单与旧包会保留。安装前仍需确认。";
            }
            catch (OperationCanceledException) { status.Text = "已取消。"; }
            catch (Exception error) { status.Text = error.Message; }
            finally { running = null; Busy(false); }
        };
        verify.Click += async (_, _) =>
        {
            if (running != null || package == null || preview == null) return;
            var review = package;
            using var stop = running = new CancellationTokenSource();
            progress.IsIndeterminate = false;
            progress.Maximum = review.Item.Length;
            progress.Value = 0;
            var report = new Progress<long>(bytes => { if (running == stop) progress.Value = bytes; });
            Busy(true);
            status.Text = "正在核对完整包…";
            try
            {
                await Task.Run(() => review.Verify(inbox, report, stop.Token), stop.Token);
                if (done) return;
                resultFolder = inbox ?? Path.GetDirectoryName(review.Source);
                verify.IsVisible = false;
                locate.IsVisible = true;
                if (inbox == null) status.Text = "文件与签名清单一致。" +
                    (preview.Action == UpdateAction.FullMigration ? preview.Instructions : package.Instructions);
                else
                {
                    status.Text = "已导入。关闭设置后，在主窗口确认更新，或按 Ctrl+Shift+U 手动检查。";
                    ++offerGeneration;
                    offeredVersion = review.Catalog.Version.ToString();
                    UpdateLabel.Text = "已导入本地更新 " + offeredVersion;
                    UpdateNotice.IsVisible = true;
                }
            }
            catch (OperationCanceledException) { status.Text = "已取消，未切换版本。"; }
            catch (FileNotFoundException) { status.Text = "请将 " + review.Item.Asset + " 与所选清单放在同一目录。"; }
            catch (Exception error) { status.Text = error.Message; }
            finally { running = null; Busy(false); }
        };
        locate.Click += async (_, _) =>
        {
            if (resultFolder == null) return;
            try
            {
                using var directory = await dialog.StorageProvider.TryGetFolderFromPathAsync(new Uri(resultFolder));
                if (directory == null || !await dialog.Launcher.LaunchFileAsync(directory))
                    throw new IOException("请使用文件管理器打开 " + resultFolder);
            }
            catch (Exception error) { status.Text = error.Message; }
        };
        await ShowSettingsDialog(dialog, owner);
    }
}
