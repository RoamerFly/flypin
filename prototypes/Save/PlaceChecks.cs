using Avalonia.Interactivity;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal static void VerifyMovedPlaces(string source, string output)
    {
        string previous = Portable.Data;
        var profile = Path.Combine(output, "移动前", "env", "data");
        var moved = Path.Combine(output, "移动后", "env", "data");
        try
        {
            Portable.Data = profile;
            var folder = Directory.CreateDirectory(Path.Combine(profile, "导出 图片")).FullName;
            Directory.CreateDirectory(Path.Combine(profile, "收藏"));
            string xml = Path.Combine(profile, "image-save.xml");
            const string old = @"<ImageSaveHistory><LastFolder>env\data\导出 图片</LastFolder>
                <LastFormat>.jpg</LastFormat><Recent><string>env\data\导出 图片</string></Recent>
                <Favorites><string>env/data/收藏</string></Favorites></ImageSaveHistory>";
            File.WriteAllText(xml, old);
            var first = new SaveWindow();
            try
            {
                first.Show();
                first.LoadImage(source);
                if (first.Folder.Text != folder || first.Format.SelectedIndex != 1 || File.ReadAllText(xml) != old)
                    throw new IOException("Legacy profile changed during load");
                first.ToggleFavorite(null, new RoutedEventArgs());
                first.Stem.Text = "迁移前";
                first.WriteImage();
                var saved = ImageSaveHistory.Load();
                if (saved.LastFolder != "env/data/导出 图片" || !saved.Recent.SequenceEqual([saved.LastFolder]) ||
                    !saved.Favorites.SequenceEqual([saved.LastFolder, "env/data/收藏"]) ||
                    StoredPlace(profile + "-external") != profile + "-external" || StoredPlace(profile) != "env/data")
                    throw new IOException("Saved paths lost portability");
            }
            finally { first.Close(); }

            Directory.Move(Path.Combine(output, "移动前"), Path.Combine(output, "移动后"));
            Portable.Data = moved;
            var second = new SaveWindow();
            try
            {
                second.Show();
                second.LoadImage(source);
                if (second.Folder.Text != Path.Combine(moved, "导出 图片") || second.Format.SelectedIndex != 1 ||
                    second.Recent.ItemCount != 2) throw new IOException("Failed to reopen moved history");
                second.Recent.SelectedIndex = 1;
                if (second.Folder.Text != Path.Combine(moved, "收藏")) throw new IOException("Stale favorite");
                second.Stem.Text = "迁移后";
                second.WriteImage();
                if (Directory.Exists(profile)) throw new IOException("Recreated old profile");
            }
            finally { second.Close(); }
        }
        finally { Portable.Data = previous; }
    }
}
