using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task<string> CheckSavePlaces(string directory, CancellationToken stop)
    {
        var oldData = Portable.Data;
        var previous = history;
        var previousFolder = Folder.Text;
        try
        {
            Portable.Data = Directory.CreateDirectory(Path.Combine(directory, "收藏专项", "env", "data")).FullName;
            string first = Directory.CreateDirectory(Path.Combine(Portable.Data, "甲项目", "导出")).FullName;
            string second = Directory.CreateDirectory(Path.Combine(Portable.Data, "乙项目", "导出")).FullName;
            string missing = Path.Combine(Portable.Data, "已移动");
            string[] original = [StoredPlace(first), StoredPlace(second), StoredPlace(missing)];
            history = new ImageSaveHistory();
            history.Update(next => {
                next.Favorites = original.ToList();
                next.LastFolder = original[0];
                next.Recent = [original[0]];
            });
            RefreshPlaces();
            var places = Recent.Items.OfType<ComboBoxItem>().Select(item => item.Content as string).ToArray();
            if (places.Length != 3 || places[0]?.Contains("甲项目") != true || places[1]?.Contains("乙项目") != true)
                throw new IOException("Same-name folders were not disambiguated");
            Folder.Text = missing;
            await OpenCurrentFolder().WaitAsync(stop);
            if (!Relink.IsVisible || missingPlace != missing) throw new IOException("Missing folder cannot be relinked");
            Folder.Text = first;
            ClearMissingPlace();

            Window Current() => OwnedWindows.OfType<Window>().Single(w => w.Title == "整理收藏目录");
            Grid Panel() => (Grid)Current().Content!;
            ListBox List() => Panel().Children.OfType<ListBox>().Single();
            void Click(string label)
            {
                var button = Panel().Children.OfType<StackPanel>().SelectMany(row => row.Children)
                    .OfType<Button>().Single(b => b.Content as string == label);
                if (!button.IsEnabled) throw new IOException("Disabled favorite action " + label);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            var xml = Path.Combine(Portable.Data, "image-save.xml");
            var before = File.ReadAllBytes(xml);
            var dialog = OrganizeFavorites();
            if (CaptureDialog == null) throw new IOException("Missing F1 handler");
            List().SelectedIndex = 1;
            Click("上移");
            Current().RaiseEvent(new KeyEventArgs { Key = Key.Escape, RoutedEvent = InputElement.KeyDownEvent });
            await dialog.WaitAsync(stop);
            if (!before.SequenceEqual(File.ReadAllBytes(xml)) || CurrentFolder != first)
                throw new IOException("Cancelled draft changed the profile or active folder");

            dialog = OrganizeFavorites();
            List().SelectedIndex = 1;
            Click("上移");
            List().SelectedIndex = 2;
            Click("移出收藏");
            Panel().Children.OfType<TextBox>().Single().Text = "乙项目";
            while (List().ItemCount != 1) await Task.Delay(20, stop);
            // An export in another window must retain its own recent list and format.
            ImageSaveHistory.Load().Remember(original[1], ".jpg");
            Click("保存并选用");
            await dialog.WaitAsync(stop);
            await pendingPlace.WaitAsync(stop);
            var result = ImageSaveHistory.Load();
            if (CurrentFolder != second || !result.Favorites.SequenceEqual([original[1], original[0]]) ||
                result.LastFolder != original[1] || result.LastFormat != ".jpg" ||
                !result.Recent.SequenceEqual([original[1], original[0]]) || Relink.IsVisible)
                throw new IOException("Favorite draft or concurrent export was not preserved");
            return "favorite search, same-name paths, reorder, remove, F1 hook, Esc, missing folder and concurrent export";
        }
        finally
        {
            Portable.Data = oldData;
            history = previous;
            Folder.Text = previousFolder;
            ClearMissingPlace();
            RefreshPlaces();
        }
    }
}
