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
            VerifyRelink(profile, moved, source);
        }
        finally { Portable.Data = previous; }
    }

    private static void VerifyRelink(string oldProfile, string moved, string source)
    {
        var missing = Path.Combine(oldProfile, "旧位置");
        var target = Path.Combine(moved, "导出 图片");
        const string mapped = "env/data/导出 图片";
        var old = new ImageSaveHistory {
            LastFolder = missing, LastFormat = ".jpg",
            Favorites = [missing, "env/data/收藏", mapped], Recent = [mapped, missing]
        };
        var xml = Path.Combine(moved, "image-save.xml");
        void Seed()
        {
            using var file = File.Create(xml);
            new System.Xml.Serialization.XmlSerializer(typeof(ImageSaveHistory)).Serialize(file, old);
        }
        Seed();
        var before = File.ReadAllBytes(xml);
        var editor = new SaveWindow();
        try
        {
            editor.Show();
            editor.LoadImage(source);
            if (!editor.Relink.IsVisible || editor.Folder.Text != missing || editor.Message.Text != MissingNotice)
                throw new IOException("Missing last folder silently redirected after image load");
            try { editor.WriteImage(); throw new Exception("Saved to unavailable directory"); }
            catch (IOException) { }
            if (!File.ReadAllBytes(xml).SequenceEqual(before) || Directory.Exists(missing))
                throw new IOException("Opening missing last folder changed profile or disk");
            editor.Recent.SelectedIndex = 1;
            if (editor.Relink.IsVisible || editor.Message.Text == MissingNotice)
                throw new IOException("Missing folder prompt remained on a valid choice");
            editor.Recent.SelectedIndex = 0;
            if (!editor.Relink.IsVisible || editor.Folder.Text != missing)
                throw new IOException("Missing path cannot be relocated");
            try { editor.ReplacePlace(missing, oldProfile); throw new Exception("Accepted missing replacement"); }
            catch (IOException) { }
            if (!File.ReadAllBytes(xml).SequenceEqual(before) || !editor.Relink.IsVisible)
                throw new IOException("Failed relink modified profile");
            old.LastFormat = ".png";
            Seed();
            try { editor.ReplacePlace(missing, target); throw new Exception("Overwrote newer history"); }
            catch (IOException) { }
            if (ImageSaveHistory.Load().LastFormat != ".png") throw new IOException("Lost concurrent change");
            File.WriteAllBytes(xml, before);
            editor.ReplacePlace(missing, target);
            var updated = ImageSaveHistory.Load();
            if (editor.Relink.IsVisible || editor.Folder.Text != target || updated.LastFolder != mapped ||
                updated.LastFormat != ".jpg" || !updated.Recent.SequenceEqual([mapped]) ||
                !updated.Favorites.SequenceEqual([mapped, "env/data/收藏"]) ||
                !File.ReadAllBytes(Directory.GetFiles(moved, "image-save.xml.*.bak").Single()).SequenceEqual(before))
                throw new IOException("Incorrect relink, deduplication or backup");
        }
        finally { editor.Close(); }
        var reopened = new SaveWindow();
        try
        {
            reopened.Show();
            if (reopened.Folder.Text != target || reopened.Recent.ItemCount != 2 || Directory.Exists(oldProfile))
                throw new IOException("Relink did not survive reopen");
            reopened.LoadImage(source);
            reopened.Stem.Text = "目录恢复后";
            var offline = target + ".offline";
            var snapshot = File.ReadAllBytes(xml);
            Directory.Move(target, offline);
            try
            {
                try { reopened.WriteImage(); throw new Exception("Saved while folder offline"); }
                catch (IOException) { }
                if (!reopened.Relink.IsVisible || !snapshot.SequenceEqual(File.ReadAllBytes(xml)))
                    throw new IOException("Lost recovery option while folder offline");
            }
            finally { Directory.Move(offline, target); }
            if (!File.Exists(reopened.WriteImage()) || reopened.Relink.IsVisible)
                throw new IOException("Could not retry after folder returned");
        }
        finally { reopened.Close(); }
    }
}
