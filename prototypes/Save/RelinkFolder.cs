using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private string? missingPlace;
    private CancellationTokenSource? folderPicker;

    private async Task<string?> PickFolder(string title)
    {
        if (folderPicker != null || closed) return null;
        using var lifetime = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        folderPicker = lifetime;
        try
        {
            if (DesktopCapture.UsesPortal)
            {
                var result = await FolderPortal.Choose(title, lifetime.Token);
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
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title });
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

    private bool HasPlace(string path) => history.Favorites.Concat(history.Recent).Append(history.LastFolder)
        .Any(entry => SameFolder(entry, path));

    private async void RelinkFolder(object? sender, RoutedEventArgs e)
    {
        if (missingPlace is not { } old || !FolderComparer.Equals(old, CurrentFolder)) return;
        try
        {
            var path = await PickFolder("选择新目录，更新收藏和保存记录");
            if (!closed && path != null) ReplacePlace(old, path);
        }
        catch (Exception ex) { Report("未更新目录记录。" + ex.Message); }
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
        history.Update(next => {
            if (next.LastFolder != history.LastFolder || next.LastFormat != history.LastFormat ||
                !next.Favorites.SequenceEqual(history.Favorites) || !next.Recent.SequenceEqual(history.Recent))
                throw new IOException("目录记录已变更，请重新打开保存窗口。");
            if (SameFolder(next.LastFolder, old)) next.LastFolder = replacement;
            next.Recent = Replace(next.Recent);
            next.Favorites = Replace(next.Favorites);
        }, backup: true);
        ClearMissingPlace();
        Folder.Text = path;
        RefreshPlaces();
        Report("已更新目录记录，原文件未移动。");
    }
}
