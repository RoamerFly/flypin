using Avalonia.Interactivity;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private static void VerifyPartialIdentity(string output)
    {
        byte[] bytes = [137, 80, 78, 71, 13, 10, 26, 10];
        string path = Path.Combine(output, "中断 样例.tmp");
        string parked = path + ".original";
        PartialExport partial;
        using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            partial = new PartialExport(path, PartialIdentity(file));
            file.Write(bytes.AsSpan(0, 5));
        }
        if (partial.Identity == null) throw new IOException("Missing file identity");
        using (var held = WindowsPartial.Open(path))
        {
            if (WindowsPartial.Identity(held) != partial.Identity) throw new IOException("Unstable file ID");
            try { File.Move(path, parked); }
            catch (IOException ex) when ((ex.HResult & 0xffff) == 32) { }
            if (!File.Exists(path)) throw new IOException("Rename allowed during cleanup");
        }
        File.Move(path, parked);
        File.Copy(parked, path);
        RemovePartial(partial, bytes);
        if (!File.Exists(path) || !File.ReadAllBytes(path).SequenceEqual(bytes.Take(5)))
            throw new IOException("Identical replacement deleted");
        File.Delete(path);
        File.Move(parked, path);
        using (var locked = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
            if (RemovePartial(partial, bytes)) throw new IOException("Locked partial discarded");
        bool differentVolume;
        string other = Path.GetTempFileName();
        try
        {
            File.Copy(path, other, true);
            using (var copy = WindowsPartial.Open(other))
            {
                var id = WindowsPartial.Identity(copy) ?? throw new IOException("Missing copy ID");
                differentVolume = id[..16] != partial.Identity[..16];
            }
            RemovePartial(partial with { Path = other }, bytes);
            if (!File.Exists(other)) throw new IOException("Copied partial deleted");
        }
        finally { File.Delete(other); }
        File.WriteAllBytes(path, [1, 2, 3]);
        RemovePartial(partial, bytes);
        if (!File.Exists(path)) throw new IOException("Modified partial deleted");
        File.WriteAllBytes(path, bytes[..5]);
        if (!RemovePartial(partial, bytes) || File.Exists(path))
            throw new IOException("Original partial remained");
        File.WriteAllText(Path.Combine(output, "partial-id.txt"),
            $"PASS replacement, rename denied, lock, copy differentVolume={differentVolume}, changed bytes, original cleanup {Path.GetPathRoot(path)} {Path.GetPathRoot(other)}");
    }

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

    internal static async Task VerifyMovedPlaces(string source, string output)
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
                await first.ToggleFavoriteAsync();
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
            await VerifyRelink(profile, moved, source);
            await VerifyUndoRelink(output, source);
        }
        finally { Portable.Data = previous; }
    }

    private static async Task VerifyUndoRelink(string output, string source)
    {
        Portable.Data = Directory.CreateDirectory(Path.Combine(output, "撤销测试")).FullName;
        var path = Path.Combine(Portable.Data, "image-save.xml");
        var target = Directory.CreateDirectory(Path.Combine(Portable.Data, "新 位置")).FullName;
        var missing = Path.Combine(Portable.Data, "旧位置");
        const string xml = @"<ImageSaveHistory><!--保留原文--><LastFolder>env\data\旧位置</LastFolder>
            <LastFormat>.jpg</LastFormat><Recent><string>env/data/旧位置</string></Recent>
            <Favorites><string>env/data/旧位置</string><string>env/data/新 位置</string></Favorites></ImageSaveHistory>";
        File.WriteAllText(path, xml);
        var original = File.ReadAllBytes(path);
        var editor = new SaveWindow();
        try
        {
            editor.Show();
            editor.LoadImage(source);
            await editor.pendingPlace;
            editor.ReplacePlace(missing, target);
            if (!editor.UndoRelink.IsVisible) throw new IOException("Missing undo action");
            void Undo() => editor.UndoRelink.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var updated = File.ReadAllBytes(path);
            File.WriteAllText(path, File.ReadAllText(path).Replace(".jpg", ".png"));
            var newer = File.ReadAllBytes(path);
            Undo();
            if (newer.Length != updated.Length || !File.ReadAllBytes(path).SequenceEqual(newer) ||
                editor.Folder.Text != target || editor.Message.Text?.Contains("记录已变更") != true)
                throw new IOException("Undo overwrote concurrent edit");
            File.WriteAllBytes(path, updated);
            Undo();
            await editor.pendingPlace;
            if (!File.ReadAllBytes(path).SequenceEqual(original) || editor.Folder.Text != missing ||
                editor.UndoRelink.IsVisible || !editor.Relink.IsVisible || editor.history.Favorites.Count != 2 ||
                Directory.Exists(missing)) throw new IOException("Relink undo did not restore original profile");
            editor.ReplacePlace(missing, target);
            await editor.ToggleFavoriteAsync();
            if (editor.UndoRelink.IsVisible) throw new IOException("Undo survived newer favorite change");
        }
        finally { editor.Close(); }
    }

    private static async Task VerifyRelink(string oldProfile, string moved, string source)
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
            await editor.pendingPlace;
            if (!editor.Relink.IsVisible || editor.Folder.Text != missing || editor.Message.Text != MissingNotice)
                throw new IOException("Missing last folder silently redirected after image load");
            try { editor.WriteImage(); throw new Exception("Saved to unavailable directory"); }
            catch (IOException) { }
            if (!File.ReadAllBytes(xml).SequenceEqual(before) || Directory.Exists(missing))
                throw new IOException("Opening missing last folder changed profile or disk");
            editor.Recent.SelectedIndex = 1;
            await editor.pendingPlace;
            if (editor.Relink.IsVisible || editor.Message.Text == MissingNotice)
                throw new IOException("Missing folder prompt remained on a valid choice");
            editor.Recent.SelectedIndex = 0;
            await editor.pendingPlace;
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
                await reopened.SaveImageAsync();
                if (!reopened.Relink.IsVisible || !snapshot.SequenceEqual(File.ReadAllBytes(xml)))
                    throw new IOException("Lost recovery option while folder offline");
            }
            finally { Directory.Move(offline, target); }
            await reopened.SaveImageAsync();
            if (!File.Exists(Path.Combine(target,"目录恢复后.jpg")) || reopened.Relink.IsVisible)
                throw new IOException("Could not retry after folder returned");
            await reopened.VerifySlowFolder(target, xml);
        }
        finally { if (!reopened.closed) reopened.Close(); }
    }

    private async Task VerifySlowFolder(string target, string xml)
    {
        var saved = File.ReadAllBytes(xml);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool Blocked(string path)
        {
            entered.TrySetResult();
            return release.Task.Wait(5000) && Directory.Exists(path);
        }

        try
        {
            // Finish the old request after a newer one for the same path.
            CheckSavedFolder(target, path => { Blocked(path); return false; });
            var stale = pendingPlace;
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            CheckSavedFolder(target);
            await pendingPlace;
            if (stale.IsCompleted || Relink.IsVisible) throw new IOException("Folder check blocked the UI");
            if (await FolderAvailable(target, 100, probe: Blocked))
                throw new IOException("Unresponsive folder did not time out");
            release.TrySetResult();
            await stale;
            if (Relink.IsVisible) throw new IOException("Stale folder check replaced current state");

            entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Stem.Text = "失败后重试";
            var failed = SaveImageAsync(path => { Blocked(path); return false; });
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Close();
            release.TrySetResult();
            await failed;
            if (closed || closeAfterWrite || savingImage || !Relink.IsVisible ||
                !saved.SequenceEqual(File.ReadAllBytes(xml)) || File.Exists(Path.Combine(target,"失败后重试.jpg")))
                throw new IOException("Failed export closed the editor or changed history");

            entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Stem.Text = "慢速导出";
            var expected = encoded!;
            var pending = SaveImageAsync(Blocked);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            var other = Directory.CreateDirectory(Path.Combine(target,"另一个目录")).FullName;
            Folder.Text = other;
            Format.SelectedIndex = 0;
            Stem.Text = "下一张";
            await SaveImageAsync();
            Close();
            if (closed || !closeAfterWrite || !saved.SequenceEqual(File.ReadAllBytes(xml)))
                throw new IOException("Save in progress was interrupted or duplicated");
            release.TrySetResult();
            await pending;
            if (!closed || !expected.SequenceEqual(File.ReadAllBytes(Path.Combine(target,"慢速导出.jpg"))) ||
                Directory.EnumerateFileSystemEntries(other).Any() || Directory.GetFiles(target,".flypin-*.tmp").Length!=0 ||
                ImageSaveHistory.Load().LastFormat!=".jpg" || ImageSaveHistory.Load().LastFolder!=StoredPlace(target))
                throw new IOException("Save snapshot or deferred close failed");
            Console.WriteLine("PASS delayed folder timeout, stale result, immutable save and deferred close");
        }
        finally { release.TrySetResult(); }
    }
}
