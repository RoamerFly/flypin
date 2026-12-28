using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private async void OpenSaveFolder(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button button || !button.IsEnabled || closed) return;
        button.IsEnabled = false;
        try { await OpenCurrentFolder(); }
        catch (Exception error) { if (!closed) Report("未能打开目录。" + error.Message); }
        finally { button.IsEnabled = true; }
    }

    private async Task OpenCurrentFolder()
    {
        string path = CurrentFolder;
        bool available = await FolderAvailable(path);
        if (closed || !FolderComparer.Equals(path, CurrentFolder)) return;
        if (!available)
        {
            if (HasPlace(path)) ShowMissingPlace();
            else Report("目录不可用，请检查保存路径或点“更改”另选目录。");
            return;
        }
        ClearMissingPlace();
        string absolute = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        using var folder = await StorageProvider.TryGetFolderFromPathAsync(absolute);
        if (closed || !FolderComparer.Equals(path, CurrentFolder)) return;
        if (folder?.TryGetLocalPath() is not string resolved ||
            !FolderComparer.Equals(absolute, Path.TrimEndingDirectorySeparator(Path.GetFullPath(resolved))) ||
            !await Launcher.LaunchFileAsync(folder))
            throw new IOException("请在文件管理器中打开保存路径。");
    }

    private async void ManageFavorites(object? sender, RoutedEventArgs e)
    {
        if (closed || savingImage || folderPicker != null || !IsEnabled || CaptureDialog != null) return;
        try { await OrganizeFavorites(); }
        catch (Exception error) { if (!closed) Report("未能整理收藏。" + error.Message); }
    }

    private async Task OrganizeFavorites()
    {
        // Other editor windows can save or favorite a folder while this one is open.
        var snapshot = ImageSaveHistory.Load();
        var original = snapshot.Favorites.ToArray();
        var draft = original.ToList();
        var dialog = new Window { Title = "整理收藏目录", Width = 600, Height = 460, MinWidth = 480,
            MinHeight = 340, Topmost = Topmost, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var search = new TextBox { PlaceholderText = "搜索文件夹名称或完整路径" };
        ConfigureEditor(search);
        AutomationProperties.SetName(search, "搜索收藏目录");
        var list = new ListBox();
        AutomationProperties.SetName(list, "收藏目录");
        var up = new Button { Content = "上移" };
        var down = new Button { Content = "下移" };
        var remove = new Button { Content = "移出收藏" };
        var count = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13 };
        var cancel = new Button { Content = "取消", IsCancel = true };
        var save = new Button { Content = "保存修改" };
        var use = new Button { Content = "选用目录", IsDefault = true, Classes = { "accent" } };
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { up, down, remove, count } };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, save, use } };
        var body = new Grid { RowDefinitions = new("Auto,*,Auto,Auto,Auto"), RowSpacing = 10, Margin = new Thickness(20) };
        foreach (Control item in new Control[] { search, list, tools, status, actions })
        {
            Grid.SetRow(item, body.Children.Count);
            body.Children.Add(item);
        }
        dialog.Content = body;

        string Filter() => search.Text?.Trim() ?? "";
        int Selected() => list.SelectedItem is ListBoxItem { Tag: int index } ? index : -1;
        void Update()
        {
            int index = Selected();
            bool filtered = Filter().Length > 0;
            up.IsEnabled = !filtered && index > 0;
            down.IsEnabled = !filtered && index >= 0 && index < draft.Count - 1;
            remove.IsEnabled = use.IsEnabled = index >= 0;
            save.IsEnabled = !draft.SequenceEqual(original);
            use.Content = save.IsEnabled ? "保存并选用" : "选用目录";
            count.Text = filtered ? $"匹配 {list.ItemCount} / {draft.Count} 项" : $"共 {draft.Count} 项";
            status.Text = draft.Count == 0 ? "暂无收藏。可在保存图片时点击“收藏”添加当前路径。" :
                list.ItemCount == 0 ? "没有匹配的目录，请换个关键词。" :
                filtered ? "清空搜索框可调整收藏顺序。" : "移出收藏会保留文件和最近保存记录。双击目录即可选用。";
        }
        void Display(int selected)
        {
            string filter = Filter();
            var items = new List<ListBoxItem>();
            int position = -1;
            for (int i = 0; i < draft.Count; i++)
            {
                string path = ResolvePlace(draft[i]);
                if (!path.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
                if (i == selected) position = items.Count;
                string name = Path.GetFileName(path);
                var item = new ListBoxItem { Tag = i, Content = new StackPanel { Spacing = 3, Children = {
                    new TextBlock { Text = name.Length == 0 ? path : name, FontWeight = FontWeight.SemiBold,
                        TextTrimming = TextTrimming.CharacterEllipsis },
                    new TextBlock { Text = path, FontSize = 12, TextWrapping = TextWrapping.Wrap }
                } } };
                ToolTip.SetTip(item, path);
                item.DoubleTapped += (_, e) => { e.Handled = true; Finish((int)item.Tag!); };
                items.Add(item);
            }
            list.ItemsSource = items;
            list.SelectedIndex = items.Count == 0 ? -1 : Math.Max(0, position);
            if (list.SelectedIndex >= 0) list.ScrollIntoView(list.SelectedIndex);
            Update();
        }
        void Move(int offset)
        {
            int from = Selected(), to = from + offset;
            if (Filter().Length != 0 || from < 0 || to < 0 || to >= draft.Count) return;
            (draft[from], draft[to]) = (draft[to], draft[from]);
            Display(to);
        }
        string? chosen = null;
        bool changed = false;
        void Finish(int index)
        {
            try
            {
                changed = !draft.SequenceEqual(original);
                if (changed)
                {
                    // Keep portable relative paths verbatim. The locked update reads the
                    // latest last folder, format and recent entries without rewriting them.
                    snapshot.Update(next => {
                        if (!next.Favorites.SequenceEqual(original))
                            throw new IOException("其他窗口已修改收藏，请取消后重新打开整理窗口。");
                        next.Favorites = draft.ToList();
                    });
                }
                chosen = index >= 0 ? ResolvePlace(draft[index]) : null;
                dialog.Close(true);
            }
            catch (Exception error) { status.Text = "收藏未保存。" + error.Message; }
        }
        search.TextChanged += (_, _) => Display(Selected());
        list.SelectionChanged += (_, _) => Update();
        up.Click += (_, _) => Move(-1);
        down.Click += (_, _) => Move(1);
        remove.Click += (_, _) =>
        {
            int index = Selected();
            if (index < 0) return;
            draft.RemoveAt(index);
            Display(Math.Min(index, draft.Count - 1));
        };
        save.Click += (_, _) => Finish(-1);
        use.Click += (_, _) => { int index = Selected(); if (index >= 0) Finish(index); };
        cancel.Click += (_, _) => dialog.Close(false);
        dialog.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            dialog.Close(false);
        };
        dialog.Opened += (_, _) => search.Focus();
        Display(draft.FindIndex(path => SameFolder(path, CurrentFolder)));
        if (!await ShowSettingsDialog(dialog, this) || closed) return;
        if (changed) ForgetRelink();
        history = changed ? snapshot : ImageSaveHistory.Load();
        RefreshPlaces();
        if (chosen != null)
        {
            Folder.Text = chosen;
            ClearMissingPlace();
            CheckSavedFolder(CurrentFolder);
        }
        else if (!HasPlace(CurrentFolder)) ClearMissingPlace();
        if (changed && missingPlace == null) Report("已更新收藏目录。");
    }
}
