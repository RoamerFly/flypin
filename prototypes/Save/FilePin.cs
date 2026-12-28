using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace FlyPin.Desktop;

internal sealed partial class PinWindow
{
    private readonly string[]? paths;
    private readonly Func<string[],Task>? expand;
    private int selected;
    private Action? refreshCard;
    private bool busy;
    private const int PageSize = 5;
    private const int MaxCardBytes = 4 * 1024 * 1024;
    internal IReadOnlyList<string>? FilePaths => paths;

    internal PinWindow(string[] files, Action<string> report, Func<string[],Task> expand, Guid? restoredId = null)
        : this(null, report, restoredId, files, expand) { }

    private void SelectFile(int index)
    {
        selected = Math.Clamp(index, 0, paths!.Length - 1);
        refreshCard!();
        ScheduleSave();
    }

    private bool FileKey(KeyEventArgs e)
    {
        if (paths == null) return false;
        bool command = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
        switch (e.Key)
        {
            case Key.Up: SelectFile(selected-1); break;
            case Key.Down: SelectFile(selected+1); break;
            case Key.PageUp: SelectFile(selected-PageSize); break;
            case Key.PageDown: SelectFile(selected+PageSize); break;
            case Key.Home: SelectFile(0); break;
            case Key.End: SelectFile(paths.Length-1); break;
            case Key.C when command: RunFileAction(() => CopyFiles(e.KeyModifiers.HasFlag(KeyModifiers.Shift))); break;
            case Key.I when command: RunFileAction(ExpandImages); break;
            default: return false;
        }
        return true;
    }

    private Control BuildCard(List<MenuItem> menu)
    {
        var files = paths!;
        var panel = new StackPanel { Width = SnapshotSize.Width, Height = SnapshotSize.Height, Background = Brushes.White };
        var heading = new TextBlock { Foreground = Brushes.White, FontWeight = FontWeight.SemiBold, FontSize = 15 };
        var header = new Border { Background = Brush.Parse("#126450"), Padding = new Thickness(14,10), Child = heading, Height = 42 };
        header.PointerPressed += (_,e) => {
            if (e.GetCurrentPoint(header).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
        };
        panel.Children.Add(header);
        var rows = new Button[Math.Min(files.Length,PageSize)];
        for (int i=0;i<rows.Length;i++)
        {
            int row = i;
            var button = rows[i] = new Button { HorizontalAlignment = HorizontalAlignment.Stretch, Height = 36,
                Padding = new Thickness(12,4), BorderThickness = new Thickness(0), Focusable = false };
            button.Click += (_,_) => SelectFile(selected/PageSize*PageSize+row);
            button.PointerPressed += (_,e) => {
                if (e.GetCurrentPoint(button).Properties.IsRightButtonPressed) SelectFile(selected/PageSize*PageSize+row);
            };
            panel.Children.Add(button);
        }
        var details = new TextBlock { Margin = new Thickness(12,6), Height = 20, FontSize = 12,
            Foreground = Brush.Parse("#485956"), TextTrimming = TextTrimming.CharacterEllipsis };
        panel.Children.Add(details);
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Margin = new Thickness(10,3) };
        Button Add(string label, Action action)
        {
            var b = new Button { Content = label, FontSize = 13, Padding = new Thickness(9,5), Focusable = false };
            b.Click += (_,_) => action();
            bar.Children.Add(b);
            return b;
        }
        var previous = Add("上一页", () => SelectFile((selected/PageSize-1)*PageSize));
        var next = Add("下一页", () => SelectFile((selected/PageSize+1)*PageSize));
        Add("复制选中", () => RunFileAction(() => CopyFiles(false)));
        Add("分别贴出图片", () => RunFileAction(ExpandImages));
        panel.Children.Add(bar);
        refreshCard = () => {
            int first = selected/PageSize*PageSize;
            heading.Text = $"文件贴图    {selected+1} / {files.Length}";
            details.Text = files[selected];
            ToolTip.SetTip(details, details.Text);
            previous.IsEnabled = first > 0;
            next.IsEnabled = first+PageSize < files.Length;
            for (int i=0;i<rows.Length;i++)
            {
                int n = first+i;
                var button = rows[i];
                button.IsVisible = n < files.Length;
                if (!button.IsVisible) continue;
                string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(files[n]));
                button.Content = new TextBlock { Text = $"{n+1}    {(name.Length==0 ? files[n] : name)}",
                    TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 382, Foreground = Brush.Parse("#113B32") };
                button.Background = n==selected ? Brush.Parse("#D8F3E8") : Brushes.White;
                ToolTip.SetTip(button,files[n]);
            }
        };
        refreshCard();
        void Item(string label, Func<Task> action)
        {
            var item = new MenuItem { Header = label };
            item.Click += (_,_) => RunFileAction(action);
            menu.Add(item);
        }
        Item("打开选中项", () => OpenItem(false));
        Item("打开所在目录", () => OpenItem(true));
        Item("复制选中文件", () => CopyFiles(false));
        Item("复制选中路径", () => CopyPaths(false));
        if (files.Length>1)
        {
            Item("复制全部文件", () => CopyFiles(true));
            Item("复制全部路径", () => CopyPaths(true));
        }
        Item("分别贴出图片", ExpandImages);
        return new Viewbox { Child = panel };
    }

    private async void RunFileAction(Func<Task> action)
    {
        if (busy) return;
        busy = true;
        try { await action(); }
        catch (Exception ex) { report("文件操作失败。" + ex.Message); }
        finally { busy = false; }
    }

    private Task ExpandImages() => expand!(paths!);
    private Task CopyPaths(bool all) => (Clipboard ?? throw new IOException("剪贴板不可用。"))
        .SetTextAsync(all ? string.Join(Environment.NewLine, paths!) : paths![selected]);

    private async Task<IStorageItem> ResolveItem(string path)
    {
        var uri = new Uri(path);
        if (!uri.IsFile) throw new IOException("需要本地文件路径。");
        return (IStorageItem?)await StorageProvider.TryGetFileFromPathAsync(uri)
            ?? await StorageProvider.TryGetFolderFromPathAsync(uri)
            ?? throw new IOException("找不到文件或目录，请检查原路径。");
    }

    private async Task OpenItem(bool parent)
    {
        string path = paths![selected];
        using var item = await ResolveItem(parent ? Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)) ?? path : path);
        if (!await Launcher.LaunchFileAsync(item)) throw new IOException("系统无法打开所选项目。");
    }

    private async Task CopyFiles(bool all)
    {
        var items = new List<IStorageItem>();
        try
        {
            foreach (var path in all ? paths! : new[] { paths![selected] })
                items.Add(await ResolveItem(path));
            if (PinInput.IsGnomeWayland(this))
            {
                string uris = string.Concat(items.Select(i => i.Path.AbsoluteUri + "\r\n"));
                await GnomeClipboard.Publish("text/uri-list", System.Text.Encoding.UTF8.GetBytes(uris));
            }
            else await (Clipboard ?? throw new IOException("剪贴板不可用。")).SetFilesAsync(items);
            report($"已复制 {items.Count} 项。");
        }
        finally { foreach (var item in items) item.Dispose(); }
    }

    private static string[] LoadPaths(string path)
    {
        if (new FileInfo(path).Length > MaxCardBytes) throw new IOException("文件列表太大。");
        var files = JsonSerializer.Deserialize<string[]>(File.ReadAllBytes(path));
        if (files is not { Length: >0 } || files.Any(p => string.IsNullOrWhiteSpace(p) ||
            !Path.IsPathFullyQualified(p) || p.Contains('\0'))) throw new IOException("文件列表损坏。");
        return files;
    }
}
