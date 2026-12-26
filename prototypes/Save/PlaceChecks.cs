using Avalonia.Interactivity;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task VerifyEditorMenu(string output)
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS()))
            throw new IOException("Native menu input requires an isolated desktop runner");
        Activate();
        await Task.Delay(500);
        string original = Stem.Text ?? "";
        var clipboard = Clipboard ?? throw new IOException("No test clipboard");
        const string marker = "测试替换 图像";
        await clipboard.SetTextAsync(marker);
        async Task Choose(string label)
        {
            if (!IsActive) throw new IOException("Inactive editor before " + label);
            var field = Stem.PointToScreen(new Point(24, Stem.Bounds.Height/2));
            await ShortcutChecks.ClickFixture(field, TryGetPlatformHandle()!.Handle, right: true);
            var menu = Stem.ContextMenu!;
            var action = menu.Items.OfType<MenuItem>().Single(i => (string?)i.Header == label);
            if (!menu.IsOpen || !action.IsEffectivelyVisible || !action.IsEnabled || action.Bounds.Width <= 0)
                throw new IOException($"Menu {label} open={menu.IsOpen} visible={action.IsEffectivelyVisible} enabled={action.IsEnabled}");
            var point = action.PointToScreen(new Point(action.Bounds.Width/2, action.Bounds.Height/2));
            var popup = TopLevel.GetTopLevel(action) ?? throw new IOException("No menu surface");
            await ShortcutChecks.ClickFixture(point, popup.TryGetPlatformHandle()!.Handle);
            if (menu.IsOpen) throw new IOException("Menu stayed open after " + label);
        }
        Stem.Focus();
        Stem.SelectAll();
        await Choose("粘贴");
        if (Stem.Text != marker) throw new IOException("Paste did not replace selection");
        await Choose("全选");
        if (Stem.SelectedText != marker) throw new IOException("Select all did not select pasted text");
        await Choose("剪切");
        if (!string.IsNullOrEmpty(Stem.Text) || await clipboard.TryGetTextAsync() != marker)
            throw new IOException("Cut did not update field and clipboard");
        await Choose("撤销");
        if (Stem.Text != marker) throw new IOException("Undo did not recover text");
        Stem.Text = original;
        File.WriteAllText(Path.Combine(output, "native-menu.txt"), "PASS native right click, paste, select all, cut and undo");
    }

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
