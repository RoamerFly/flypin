using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private string? missingPlace;

    private void ClearMissingPlace()
    {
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
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions {
                Title = "选择新目录，更新收藏和保存记录"
            });
            using var selected = folders.FirstOrDefault();
            if (!closed && selected?.TryGetLocalPath() is string path) ReplacePlace(old, path);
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
        var next = new ImageSaveHistory {
            LastFolder = SameFolder(history.LastFolder, old) ? replacement : history.LastFolder,
            LastFormat = history.LastFormat,
            Recent = Replace(history.Recent),
            Favorites = Replace(history.Favorites)
        };
        // Keep the old profile usable if backup or atomic replacement fails.
        var file = Path.Combine(Portable.Data, "image-save.xml");
        var current = ImageSaveHistory.Load();
        if (current.LastFolder != history.LastFolder || current.LastFormat != history.LastFormat ||
            !current.Favorites.SequenceEqual(history.Favorites) || !current.Recent.SequenceEqual(history.Recent))
            throw new IOException("目录记录已变更，请重新打开保存窗口。");
        File.Copy(file, file + "." + Guid.NewGuid().ToString("N") + ".bak");
        next.Persist();
        history.LastFolder = next.LastFolder;
        history.Recent = next.Recent;
        history.Favorites = next.Favorites;
        ClearMissingPlace();
        Folder.Text = path;
        RefreshPlaces();
        Report("已更新目录记录，原文件未移动。");
    }
}
