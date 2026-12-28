using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private static readonly SemaphoreSlim FolderChecks = new(4);
    private Task pendingPlace = Task.CompletedTask;
    private int placeVersion;
    private string? missingPlace;

    // Directory.Exists can block inside a disconnected filesystem even after
    // our caller times out. Bound both the UI wait and outstanding OS calls.
    internal static async Task<bool> FolderAvailable(string path, int milliseconds = 3000,
        CancellationToken cancel = default, Func<string,bool>? probe = null)
    {
        if (!Path.IsPathFullyQualified(path)) return false;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(milliseconds);
        try
        {
            await FolderChecks.WaitAsync(deadline.Token);
            var result = Task.Run(() =>
            {
                try { return (probe ?? Directory.Exists)(path); }
                finally { FolderChecks.Release(); }
            });
            return await result.WaitAsync(deadline.Token);
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { return false; }
    }

    private void CheckSavedFolder(string path, Func<string,bool>? probe = null)
    {
        pendingPlace = RefreshAvailability(path, ++placeVersion, probe);
    }

    private async Task RefreshAvailability(string path, int version, Func<string,bool>? probe)
    {
        bool available = await FolderAvailable(path, probe: probe);
        if (closed || version != placeVersion || !FolderComparer.Equals(path, CurrentFolder)) return;
        if (!available && HasPlace(path)) ShowMissingPlace();
        else ClearMissingPlace();
    }

    private CancellationTokenSource? folderPicker;

    // Both the native and portal pickers must honor the current text, including
    // an edited path. Do not pass a stale mount to the system file chooser.
    private async Task<string?> FolderPickerStart(CancellationToken cancel)
    {
        var current = ResolvePlace(CurrentFolder);
        return await FolderAvailable(current, 500, cancel) ? current : null;
    }

    private async Task<string?> PickFolder(string title)
    {
        if (folderPicker != null || closed) return null;
        using var lifetime = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        folderPicker = lifetime;
        try
        {
            var initial = await FolderPickerStart(lifetime.Token);
            lifetime.Token.ThrowIfCancellationRequested();
            if (DesktopCapture.UsesPortal)
            {
                var result = await FolderPortal.Choose(this, title, initial, lifetime.Token);
                if (result.Available || closed) return result.Folder;
            }
            // Only the managed Wayland fallback lacks an Escape binding.
            // Scope the handler to the current picker, never other owned dialogs.
            using var escape = DesktopCapture.UsesPortal ? KeyDownEvent.AddClassHandler<Window>((window, e) =>
            {
                if (e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None ||
                    window.Owner != this || window.Title != title) return;
                e.Handled = true;
                window.Close();
            }, RoutingStrategies.Tunnel) : null;
            using var start = initial == null ? null : await StorageProvider.TryGetFolderFromPathAsync(initial);
            lifetime.Token.ThrowIfCancellationRequested();
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = title, SuggestedStartLocation = start
            });
            using var selected = folders.FirstOrDefault();
            return selected?.TryGetLocalPath();
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
            if (!closed) Report("目录选择已超时，请重试。");
            return null;
        }
        finally { folderPicker = null; }
    }

    private const string MissingNotice = "目录不可用。点“重新定位目录”更新收藏和记录，或点“更改”另选保存位置。";

    private void ShowMissingPlace()
    {
        missingPlace = CurrentFolder;
        Relink.IsVisible = true;
        Report(MissingNotice);
    }

    private void ClearMissingPlace()
    {
        if (Message.Text == MissingNotice) Report("");
        missingPlace = null;
        Relink.IsVisible = false;
    }

    // Old profiles may still keep their default in settings.xml. Only create
    // an override in image-save.xml when this particular location is repaired.
    private static string DefaultPlace(ImageSaveHistory profile)
    {
        try { return ResolvePlace(profile.ConfiguredFolder()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            InvalidDataException or System.Xml.XmlException) { return ""; }
    }

    private bool HasPlace(string path) => history.Favorites.Concat(history.Recent).Append(history.LastFolder)
        .Any(entry => SameFolder(entry, path)) || SameFolder(DefaultPlace(history), path);

    private void UseSavePlace(string path)
    {
        Folder.Text = path;
        ClearMissingPlace();
        CheckSavedFolder(CurrentFolder);
    }

    private ContextMenu SavePlaceMenu(string? path, string preferred)
    {
        var menu = new ContextMenu();
        void Item(string caption, Action action)
        {
            var item = new MenuItem { Header = caption };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        if (path != null)
            Item("打开目录", async () =>
            {
                // Open the right-clicked shortcut even if the field contains
                // another directory. Never create a missing destination here.
                Folder.Text = path;
                ClearMissingPlace();
                try { await OpenCurrentFolder(); }
                catch (Exception error) { if (!closed) Report("未能打开目录。" + error.Message); }
            });
        Item("整理收藏…", () => ManageFavorites(this, new RoutedEventArgs()));
        if (Path.IsPathFullyQualified(preferred))
            Item("选用默认保存目录", () => UseSavePlace(preferred));
        var last = ResolvePlace(history.LastFolder);
        if (Path.IsPathFullyQualified(last) && !FolderComparer.Equals(last, preferred))
            Item("选用上次保存目录", () => UseSavePlace(last));
        return menu;
    }

    private async void RelinkFolder(object? sender, RoutedEventArgs e) => await RelinkMissing(PickFolder);

    private async Task RelinkMissing(Func<string, Task<string?>> choose)
    {
        if (missingPlace is not { } old || !FolderComparer.Equals(old, CurrentFolder)) return;
        try
        {
            var path = await choose("选择新目录，更新关联的默认目录、收藏和保存记录");
            if (!closed && path != null) ReplacePlace(old, path);
        }
        catch (Exception ex) { Report("未更新目录记录。" + ex.Message); }
    }

    private Action? undoRelink;

    private void ForgetRelink()
    {
        undoRelink = null;
        UndoRelink.IsVisible = false;
    }

    private void UndoRelinkFolder(object? sender, RoutedEventArgs e)
    {
        if (savingImage || folderPicker != null || closed || undoRelink == null) return;
        try
        {
            undoRelink();
            ForgetRelink();
            RefreshPlaces();
            Report("已撤销重新定位，图片未移动。");
            CheckSavedFolder(CurrentFolder);
        }
        catch (Exception ex) { Report("未撤销目录变更。" + ex.Message); }
    }

    private void ReplacePlace(string old, string path)
    {
        if (!FolderComparer.Equals(old, missingPlace) || !FolderComparer.Equals(old, CurrentFolder) ||
            !HasPlace(old)) throw new IOException("当前目录已切换，请重新选择。");
        if (!Path.IsPathFullyQualified(path) || !Directory.Exists(path))
            throw new IOException("请选择可用的完整目录。");
        path = Path.TrimEndingDirectorySeparator(path);
        string replacement = StoredPlace(path);
        List<string> Replace(List<string> places)
        {
            if (!places.Any(p => SameFolder(p, old))) return places;
            var result = new List<string>();
            bool inserted = false;
            foreach (var place in places)
            {
                if (!SameFolder(place, old) && !SameFolder(place, path)) result.Add(place);
                else if (!inserted) { result.Add(replacement); inserted = true; }
            }
            return result;
        }
        bool isDefault = SameFolder(DefaultPlace(history), old);
        var restore = history.UpdateWithUndo(next => {
            if (next.DefaultFolderSpecified != history.DefaultFolderSpecified ||
                next.DefaultFolder != history.DefaultFolder ||
                next.LastFolder != history.LastFolder || next.LastFormat != history.LastFormat ||
                !next.Favorites.SequenceEqual(history.Favorites) || !next.Recent.SequenceEqual(history.Recent))
                throw new IOException("目录记录已变更，请重新打开保存窗口。");
            if (isDefault)
            {
                next.DefaultFolderSpecified = true;
                next.DefaultFolder = replacement;
            }
            if (SameFolder(next.LastFolder, old)) next.LastFolder = replacement;
            next.Recent = Replace(next.Recent);
            next.Favorites = Replace(next.Favorites);
        }, allowCreate: isDefault && !history.DefaultFolderSpecified && history.LastFolder == "" &&
            history.Recent.Count == 0 && history.Favorites.Count == 0);
        undoRelink = () =>
        {
            restore();
            if (FolderComparer.Equals(CurrentFolder, path)) Folder.Text = old;
        };
        UndoRelink.IsVisible = true;
        ClearMissingPlace();
        Folder.Text = path;
        RefreshPlaces();
        Report("已更新目录记录，原文件未移动。");
    }
}
