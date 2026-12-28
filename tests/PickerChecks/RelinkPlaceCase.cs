using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckRelinkPlace()
    {
        if (Portable.Data != Path.Combine(Path.GetFullPath(Root),"env","data") ||
            canReactivate || tray != null || IsVisible)
            throw new IOException("Requires a fresh private profile and detached host");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        string profile = Path.Combine(Portable.Data,"image-save.xml");
        if (File.Exists(profile)) throw new IOException("Save history already exists");
        string lost = Path.Combine(Portable.Data,"失联目录");
        string replacement = Directory.CreateDirectory(Path.Combine(Portable.Data,"已迁移")).FullName;
        string other = Directory.CreateDirectory(Path.Combine(Portable.Data,"另一窗口")).FullName;
        string a = StoredPlace(lost), b = StoredPlace(replacement), c = StoredPlace(other);
        var stamp = Path.Combine(replacement,"原文件.txt");
        await File.WriteAllTextAsync(stamp,"keep",token);
        var historySeed = new ImageSaveHistory();
        historySeed.Update(h =>
        {
            h.DefaultFolderSpecified = true;
            h.DefaultFolder = a;
            h.LastFolder = lost;
            h.LastFormat = ".bmp";
            h.Recent = [a,b,c];
            h.Favorites = [lost,c,b];
        });
        byte[] original = File.ReadAllBytes(profile);
        using var image = new SKBitmap(95,67,SKColorType.Bgra8888,SKAlphaType.Premul);
        image.Erase(SKColors.DarkSlateGray);
        var page = new SaveWindow { pinExport = true };
        page.ConfigureImageSave();
        page.Folder.Text = other;
        page.LoadSelection(image,null,[],null,null);
        var modal = ShowSaveDialog(page,this,token);
        async Task Until(Func<bool> ready,string where)
        {
            for (int n=0;n<220 && !ready();n++) await Task.Delay(20,token);
            if (!ready()) throw new IOException(where+" / "+page.CurrentFolder+" / "+page.Message.Text);
        }
        Button[] Shortcuts()=>page.savePlaces!.Children.OfType<Button>().ToArray();
        Button Lost()=>Shortcuts().Single(button=>ToolTip.GetTip(button) as string==lost);
        static void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static void Choose(Button button,string caption)=>button.ContextMenu!.Items.OfType<MenuItem>()
            .Single(item=>item.Header as string==caption).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        bool Missing()=>page.CurrentFolder==lost && page.missingPlace==lost && page.Relink.IsEffectivelyVisible;
        bool Untouched()=>!Directory.Exists(lost) && Directory.GetFiles(replacement).SequenceEqual([stamp]) &&
            File.ReadAllText(stamp)=="keep" && !Directory.EnumerateFileSystemEntries(other).Any();
        try
        {
            await Until(()=>page.IsVisible && page.Save.IsEnabled,"classic save");
            await page.pendingPlace.WaitAsync(token);
            Click(Lost());
            await page.pendingPlace.WaitAsync(token);
            page.UpdateLayout();
            Check(Missing() && page.Relink.Bounds.Height>0 && page.Message.Text==MissingNotice,
                "F03-06 missing classic shortcut exposes usable relink action before Save");

            // Both possible inputs are nonexistent. No external file manager
            // is launched even if the command erroneously reads the field.
            page.Folder.Text = Path.Combine(Portable.Data,"另一失联目录");
            page.ClearMissingPlace();
            Choose(Lost(),"打开目录");
            await Until(Missing,"right-clicked missing shortcut");
            Check(Untouched(),"F03-06 open targets the right-clicked path without creating it");

            page.Folder.Text = other;
            page.ClearMissingPlace();
            Choose(Lost(),"整理收藏…");
            Window? Organizer()=>page.OwnedWindows.OfType<Window>().SingleOrDefault(w=>w.IsVisible && w.Title=="整理收藏目录");
            await Until(()=>Organizer()!=null,"favorite context menu");
            var management = Organizer()!;
            management.UpdateLayout();
            management.GetVisualDescendants().OfType<ListBox>().Single().SelectedIndex=0;
            Click(management.GetVisualDescendants().OfType<Button>().Single(x=>x.Content as string=="选用目录"));
            await Until(()=>!management.IsVisible && Missing(),"manager to relink");
            await page.RelinkMissing(_=>Task.FromResult<string?>(null));
            Check(Missing() && File.ReadAllBytes(profile).SequenceEqual(original) && Untouched(),
                "F03-06 favorite manager reaches missing path, chooser cancel preserves profile");

            await page.RelinkMissing(_=>Task.FromResult<string?>(replacement));
            var fixedUp = ImageSaveHistory.Load();
            Check(fixedUp.DefaultFolderSpecified && fixedUp.DefaultFolder==b && fixedUp.LastFolder==b &&
                fixedUp.LastFormat==".bmp" && fixedUp.Favorites.SequenceEqual([b,c]) &&
                fixedUp.Recent.SequenceEqual([b,c]) && page.CurrentFolder==replacement &&
                !page.Relink.IsVisible && page.UndoRelink.IsEffectivelyVisible && Untouched(),
                "F03-06 shared default, last, recent and favorite repaired once without moving files");
            Click(page.UndoRelink);
            await page.pendingPlace.WaitAsync(token);
            Check(Missing() && page.history.DefaultFolder==a && File.ReadAllBytes(profile).SequenceEqual(original),
                "F03-06 undo restores shared paths, default and exact profile");

            // The other editor changes only the default. All pre-.30 conflict
            // keys still match, so a partial comparison would silently overwrite it.
            byte[]? concurrent = null;
            await page.RelinkMissing(_=>
            {
                ImageSaveHistory.Load().SetDefaultFolder(c);
                concurrent = File.ReadAllBytes(profile);
                return Task.FromResult<string?>(replacement);
            });
            Check(Missing() && !page.UndoRelink.IsVisible && page.Message.Text?.Contains("目录记录已变更")==true &&
                concurrent!=null && concurrent.SequenceEqual(File.ReadAllBytes(profile)) && Untouched(),
                "F03-06 stale relink declines a default-only concurrent change");

            page.history = ImageSaveHistory.Load();
            page.history.Update(h =>
            {
                h.DefaultFolder = a;
                h.LastFolder = c;
                h.Favorites = [];
                h.Recent = [c];
            });
            page.Folder.Text = other;
            page.ClearMissingPlace();
            page.RefreshPlaces();
            Choose(Shortcuts().Last(),"选用默认保存目录");
            await page.pendingPlace.WaitAsync(token);
            Check(Missing(),"F03-06 detached default reachable without a favorite or recent shortcut");
            await page.RelinkMissing(_=>Task.FromResult<string?>(replacement));
            var onlyDefault = ImageSaveHistory.Load();
            Check(onlyDefault.DefaultFolder==b && onlyDefault.LastFolder==c && onlyDefault.Favorites.Count==0 &&
                onlyDefault.Recent.SequenceEqual([c]) && Untouched(),"F03-06 default-only repair leaves unrelated records intact");
            ImageSaveHistory.Load().SetDefaultFolder(c);
            var changed = File.ReadAllBytes(profile);
            Click(page.UndoRelink);
            Check(page.Message.Text?.Contains("保存记录已变更")==true && File.ReadAllBytes(profile).SequenceEqual(changed)
                && Untouched(),"F03-06 stale undo preserves a newer default and files");
        }
        finally
        {
            if (page.IsVisible) page.Close();
            await modal.WaitAsync(token);
        }
    }
}
