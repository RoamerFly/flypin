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
    private const int PageSize = 6;
    private const int MaxCardBytes = 4 * 1024 * 1024;
    internal IReadOnlyList<string>? FilePaths => paths;

    internal PinWindow(string[] files, Action<string> report, Func<string[],Task> expand, Guid? restoredId = null)
        : this(null, report, restoredId, files, expand) { }

    private void SelectFile(int index)
    {
        int old = selected;
        selected = Math.Clamp(index, 0, paths!.Length - 1);
        if (old == selected) return;
        refreshCard!();
        if (old/PageSize != selected/PageSize) ResizeTo(zoom);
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
            case Key.PageUp: TurnPage(-1); break;
            case Key.PageDown: TurnPage(1); break;
            case Key.Home: SelectFile(0); break;
            case Key.End: SelectFile(paths.Length-1); break;
            case Key.C when command: RunFileAction(() => CopyFiles(e.KeyModifiers.HasFlag(KeyModifiers.Shift))); break;
            case Key.I when command: RunFileAction(ExpandImages); break;
            default: return false;
        }
        return true;
    }

    private PixelSize FileCardSize => new(420,64 + 48 * Math.Min(PageSize,paths!.Length - selected/PageSize*PageSize));

    private void TurnPage(int direction)
    {
        int first = (selected / PageSize + direction) * PageSize;
        if (first >= 0 && first < paths!.Length) SelectFile(first);
    }

    private Control BuildCard(List<MenuItem> menu)
    {
        var files = paths!;
        var panel = new StackPanel { Width = FileCardSize.Width };
        var counter = CardLabel("",13,"FlyPinMint");
        var header = CardHeader("文件贴图",counter);
        header.Margin = new(0,0,0,4);
        panel.Children.Add(header);
        var rows = new Border[Math.Min(files.Length,PageSize)];
        for (int i = 0; i < rows.Length; i++)
        {
            int index = i;
            var row = rows[i] = new Border { Height = 44, CornerRadius = new(8), Margin = new(6,2) };
            row.PointerPressed += (_,e) =>
            {
                var state = e.GetCurrentPoint(row).Properties;
                if (state.IsLeftButtonPressed || state.IsRightButtonPressed) SelectFile(selected/PageSize*PageSize + index);
            };
            panel.Children.Add(row);
        }
        var operations = new MenuItem { Header = "文件操作" };
        menu.Add(operations);
        MenuItem Item(string label, Func<Task> action, KeyGesture? shortcut = null)
        {
            var item = new MenuItem { Header = label, InputGesture = shortcut };
            item.Click += (_,_) => RunFileAction(action);
            operations.Items.Add(item);
            return item;
        }
        var open = Item("打开选中项",() => OpenItem(false));
        var reveal = Item(OperatingSystem.IsWindows() ? "在资源管理器中查看" :
            OperatingSystem.IsMacOS() ? "在访达中查看" : "打开所在目录",() => OpenItem(true));
        var copy = Item("复制选中文件",() => CopyFiles(false),new(Key.C,DesktopKeys.Primary));
        Item("复制选中路径",() => CopyPaths(false));
        if (files.Length > 1)
        {
            Item("复制全部文件",() => CopyFiles(true),new(Key.C,DesktopKeys.Primary|KeyModifiers.Shift));
            Item("复制全部路径",() => CopyPaths(true));
        }
        var previous = Item("上一页",() => { TurnPage(-1); return Task.CompletedTask; },new(Key.PageUp));
        var next = Item("下一页",() => { TurnPage(1); return Task.CompletedTask; },new(Key.PageDown));
        previous.IsVisible = next.IsVisible = files.Length > PageSize;
        operations.SubmenuOpened += (_,_) =>
        {
            bool exists = File.Exists(files[selected]) || Directory.Exists(files[selected]);
            open.IsEnabled = reveal.IsEnabled = copy.IsEnabled = exists;
        };
        refreshCard = () =>
        {
            int first = selected/PageSize*PageSize;
            panel.Height = FileCardSize.Height;
            counter.Text = files.Length > PageSize ? $"{1+first/PageSize}/{1+(files.Length-1)/PageSize} 页" : $"{files.Length} 项";
            previous.IsEnabled = first>0;
            next.IsEnabled = first+PageSize<files.Length;
            for (int i = 0; i < rows.Length; i++)
            {
                int n = first+i;
                var row = rows[i];
                row.IsVisible = n < files.Length;
                if (!row.IsVisible) continue;
                var path = files[n];
                string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
                var title = CardLabel(name.Length == 0 ? path : name,13);
                bool folder = Directory.Exists(path);
                var info = CardLabel(FileDetails(path,folder),13,"FlyPinMuted");
                info.HorizontalAlignment = HorizontalAlignment.Right;
                var icon = new Avalonia.Controls.Shapes.Path { Width = 26, Height = 26, Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
                    Fill = Brush.Parse(folder ? "#ECB547" : "#549AC4"),
                    Data = StreamGeometry.Parse(folder
                        ? "M1,5 L9,5 L12,8 L25,8 L25,22 L1,22 Z"
                        : "M4,1 L15,1 L22,8 L22,25 L4,25 Z M14,2 L14,9 L21,9 Z M7,13 H19 V15 H7 Z M7,18 H17 V20 H7 Z") };
                var line = new Grid { Margin = new(10,0), ColumnDefinitions = new("36,*,98"), Children = { icon,title,info } };
                Grid.SetColumn(title,1);
                Grid.SetColumn(info,2);
                row.Child = line;
                row.Background = n == selected ? Brush.Parse("#48269D7D") : Brushes.Transparent;
                ToolTip.SetTip(row,path);
            }
        };
        refreshCard();
        return CardSurface(panel);
    }

    private static string FileDetails(string path, bool folder)
    {
        if (folder) return "文件夹";
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists) return "找不到文件";
            double length = file.Length;
            string[] units = ["B","KB","MB","GB","TB"];
            int index = 0;
            while (length >= 1024 && index < units.Length-1) { length /= 1024; index++; }
            return $"{length:0.##} {units[index]}";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        { return "无法读取"; }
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
#if CLASSIC_NATIVE
    internal Action<string>? TestPathOutput { get; set; }
#endif
    private Task CopyPaths(bool all)
    {
        string text = all ? string.Join(Environment.NewLine, paths!) : paths![selected];
#if CLASSIC_NATIVE
        if (TestPathOutput != null) { TestPathOutput(text); return Task.CompletedTask; }
#endif
        return (Clipboard ?? throw new IOException("剪贴板不可用。")).SetTextAsync(text);
    }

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
        if (parent && (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()))
        {
            if (!File.Exists(path) && !Directory.Exists(path)) throw new IOException("找不到原文件或目录。");
            var info = new System.Diagnostics.ProcessStartInfo(
                OperatingSystem.IsWindows() ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe") :
                "/usr/bin/open") { UseShellExecute = false };
            info.ArgumentList.Add(OperatingSystem.IsWindows() ? "/select," : "-R");
            info.ArgumentList.Add(path);
            using var process = System.Diagnostics.Process.Start(info) ?? throw new IOException("无法打开所在目录。");
            return;
        }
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
