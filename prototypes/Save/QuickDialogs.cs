using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private async void QuickSettings(object? sender,RoutedEventArgs e)
    {
        if (savingImage || closed || !IsEnabled) return;
        try { await ConfigureQuick(this); }
        catch (Exception error) { Report(error.Message); }
    }

    private async Task<bool> ConfigureQuick(Window owner)
    {
        var dialog = new Window { Title = "快速保存设置", Width = 550, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = false };
        var preview = new TextBlock { TextWrapping = TextWrapping.Wrap, MinHeight = 44 };
        QuickOptions value;
        string? warning = null;
        try { value = QuickOptions.Read(); }
        catch (Exception ex) { warning = ex.Message; value = QuickOptions.Defaults; }
        var folder = new TextBox { Text = value.Folder, PlaceholderText = "留空使用桌面", MaxLength = 4096 };
        var choose = new Button { Content = "浏览…", Margin = new(8,0,0,0) };
        DockPanel.SetDock(choose,Dock.Right);
        var template = new TextBox { Text = value.Template, MaxLength = 512 };
        var overwrite = new CheckBox { Content = "覆盖同名文件（关闭时自动编号）", IsChecked = value.Overwrite };
        var notify = new CheckBox { Content = "保存后显示可点击的文件位置", IsChecked = value.Notify };
        var cancel = new Button { Content = "取消", IsCancel = true };
        var save = new Button { Content = "保存设置", IsDefault = true };
        save.Classes.Add("accent");
        QuickOptions Options() => new(value.EditedFolder((folder.Text ?? "").Trim()),template.Text ?? "",
            overwrite.IsChecked == true,notify.IsChecked == true);
        void Refresh()
        {
            try
            {
                var current = Options();
                preview.Text = Path.Combine(current.DirectoryPath(),current.Name(320,180,DateTime.Now));
            }
            catch (Exception ex) { preview.Text = ex.Message; }
        }
        folder.TextChanged += (_,_) => Refresh();
        template.TextChanged += (_,_) => Refresh();
        choose.Click += async (_,_) => {
            try
            {
                var result = await dialog.StorageProvider.OpenFolderPickerAsync(new() { Title = "选择快速保存目录" });
                if (result.FirstOrDefault()?.TryGetLocalPath() is string path) folder.Text = path;
            }
            catch (Exception error) { preview.Text = error.Message; }
        };
        cancel.Click += (_,_) => dialog.Close(false);
        save.Click += (_,_) => {
            try
            {
                var options = Options();
                options.Name(320,180,DateTime.Now);
                if (File.Exists(options.DirectoryPath())) throw new IOException("路径指向已有文件，请选择文件夹。");
                options.Store();
                dialog.Close(true);
            }
            catch (Exception ex) { preview.Text = ex.Message; }
        };
        dialog.Content = new StackPanel { Margin = new(24), Spacing = 10, Children = {
            new TextBlock { Text = "输出目录" },new DockPanel { Children = { choose,folder } },
            new TextBlock { Text = "文件名模板" },template,
            new TextBlock { Text = "可用 $yyyy-MM-dd_HH-mm-ss$、%width%、%height%、%uuid%", TextWrapping = TextWrapping.Wrap },
            overwrite,notify,preview,
            new StackPanel { Orientation = Orientation.Horizontal,HorizontalAlignment = HorizontalAlignment.Right,
                Spacing = 10,Children = { cancel,save } }
        }};
        dialog.Opened += (_,_) => {
            Refresh();
            if (warning != null) preview.Text = warning;
            folder.Focus();
            folder.SelectAll();
        };
        return await ShowSettingsDialog(dialog, owner);
    }

    private async Task<bool> QuickError(Window owner,string detail)
    {
        const string title = "快速保存失败";
        var dialog = new Window { Title = title, Width = 540, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = false };
        var cancel = new Button { Content = "取消", IsCancel = true };
        var edit = new Button { Content = "更改设置并重试" };
        var retry = new Button { Content = "重试", IsDefault = true };
        retry.Classes.Add("accent");
        var status = new TextBlock { Text = "按 F1 框选并复制错误信息，Esc 返回。", TextWrapping = TextWrapping.Wrap };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 10,Children = { cancel,edit,retry } };
        dialog.Content = new StackPanel { Margin = new(24), Spacing = 16, Children = {
            new TextBlock { Text = "图片尚未保存", FontSize = 19, FontWeight = FontWeight.SemiBold },
            new ScrollViewer { MaxHeight = 220, Content = new TextBlock { Text = detail, TextWrapping = TextWrapping.Wrap } },
            status,buttons
        }};
        bool busy = false;
        async void Snapshot()
        {
            if (busy || !dialog.IsVisible) return;
            busy = true;
            try
            {
                if (await CopyDialogRegion(dialog)) dialog.Title = title+" · 已复制截图";
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { status.Text = ex.Message; }
            finally { busy = false; if (dialog.IsVisible) { dialog.Activate(); retry.Focus(); } }
        }
        async void Edit()
        {
            if (busy) return;
            busy = true;
            bool changed = false;
            try { changed = await ConfigureQuick(dialog); }
            catch (Exception error) { status.Text = error.Message; }
            finally { busy = false; }
            if (changed) dialog.Close(true);
        }
        cancel.Click += (_,_) => { if (!busy) dialog.Close(false); };
        retry.Click += (_,_) => { if (!busy) dialog.Close(true); };
        edit.Click += (_,_) => Edit();
        dialog.Opened += (_,_) => retry.Focus();
        dialog.Closing += (_,args) => args.Cancel = busy;
        dialog.KeyDown += (_,args) => {
            if (args.Key == Key.F1) { args.Handled = true; Snapshot(); }
            if (args.Key == Key.E && DesktopKeys.Command(args)) { args.Handled = true; Edit(); }
        };
        CaptureDialog = Snapshot;
        try { return await ShowResultDialog<bool>(dialog, owner); }
        finally { CaptureDialog = null; }
    }
}
