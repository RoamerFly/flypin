using System.Xml.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task<string> CheckHistoryRecovery(string directory, CancellationToken stop)
    {
        if (reviewHistory != null) throw new IOException("Expected an isolated history window");
        string previous = Portable.Data;
        string data = Directory.CreateDirectory(Path.Combine(directory, "reviews-" + Guid.NewGuid().ToString("N"))).FullName;
        string home = Path.Combine(data, "history"), trash = home + "-trash";
        try
        {
            Portable.Data = data;
            using var pixels = new SKBitmap(32, 20);
            async Task Add(SKColor color)
            {
                pixels.Erase(color);
                await LegacyReview.Archive(data, pixels, null, stop);
            }
            await Add(SKColors.Blue);
            await Add(SKColors.Green);
            await LegacyReview.MoveLocal(LegacyReview.Scan(home, stop).Item1.ToArray(), false, stop);
            var removed = LegacyReview.Scan(trash, stop).Item1;
            var changed = removed[0];
            File.SetLastWriteTimeUtc(changed.Path, File.GetLastWriteTimeUtc(changed.Path).AddHours(-1));
            var original = File.ReadAllBytes(removed[1].Path);
            string id = Path.GetFileName(removed[1].Path).Split("--")[0];
            string existing = Path.Combine(home, id + "--自动截图（已还原）.flypin");
            File.Copy(changed.Path, existing);
            var occupied = File.ReadAllBytes(existing);
            try
            {
                await LegacyReview.MoveLocal(removed.ToArray(), true, stop);
                throw new InvalidOperationException("Moved a changed item");
            }
            catch (IOException ex) when (ex.Message.Contains(Path.GetFileName(changed.Path))) { }
            var restored = LegacyReview.Scan(home, stop).Item1.Single(r => r.Path != existing);
            if (!File.Exists(changed.Path) || !original.SequenceEqual(File.ReadAllBytes(restored.Path)) ||
                !occupied.SequenceEqual(File.ReadAllBytes(existing)))
                throw new IOException("Partial restore lost a record or overwrote a collision");
            foreach (string invalid in new[] { "自动截图", "../覆盖", "自动截图（已还原）" })
            {
                try
                {
                    await restored.RenameLocal(invalid, stop);
                    throw new InvalidOperationException("Accepted unsafe or occupied label " + invalid);
                }
                catch (IOException) when (File.Exists(restored.Path)) { }
            }

            await LegacyReview.SaveLimit(data, 1);
            await Add(SKColors.Orange);
            var renamed = await LegacyReview.Inspect(Directory.GetFiles(home, "*--自动截图.flypin").Single())
                .RenameLocal("本机留存", stop);
            await Add(SKColors.Magenta);
            await Add(SKColors.Yellow);
            if (Directory.GetFiles(home, "*--自动截图.flypin").Length != 1 || !File.Exists(renamed.Path) ||
                !original.SequenceEqual(File.ReadAllBytes(restored.Path)) || !occupied.SequenceEqual(File.ReadAllBytes(existing)))
                throw new IOException("Automatic cleanup removed a protected record");

            using var before = ChatImage.EncodePng(pixels, pixels.Width, pixels.Height);
            pixels.Erase(SKColors.Red);
            using var after = ChatImage.EncodePng(pixels, pixels.Width, pixels.Height);
            var when = new DateTime(2024, 6, 3, 11, 12, 13);
            var pair = await LegacyReview.Store(home, when, new XElement("ReviewInfo", new XElement("Captured", when),
                new XElement("Repeated", when.AddMinutes(1)), new XElement("Note", "对照备注"), new XElement("Marks")),
                before.ToArray(), after.ToArray(), stop);
            byte[] pairBytes = File.ReadAllBytes(pair.Path);
            ShowReviewHistory();
            var view = reviewHistory!;
            var list = view.GetVisualDescendants().OfType<ListBox>().Single();
            while (!list.IsEffectivelyEnabled || list.ItemCount == 0) await Task.Delay(15, stop);
            list.UnselectAll();
            list.SelectedItem = list.Items.OfType<LegacyReview>().Single(r => r.Path == pair.Path);
            list.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F2 });
            var modal = view.OwnedWindows.OfType<Window>().Single(w => w.Title == "重命名截图");
            var body = (StackPanel)modal.Content!;
            body.Children.OfType<TextBox>().Single().Text = "首页修改";
            body.Children.OfType<StackPanel>().Single().Children.OfType<Button>().Single(b => b.IsDefault)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            while (modal.IsVisible || !list.IsEffectivelyEnabled) await Task.Delay(15, stop);
            if (list.SelectedItem is not LegacyReview { Label: "首页修改" })
                throw new IOException("F2 lost the selected record");
            view.Close();
            var saved = LegacyReview.Scan(home, stop).Item1;
            var match = LegacyReview.Search(saved, "首页修改").Single();
            if (match != LegacyReview.Search(saved, "对照备注").Single() || match.Captured != when ||
                match.Difference(stop).Repeated != when.AddMinutes(1) || !pairBytes.SequenceEqual(File.ReadAllBytes(match.Path)))
                throw new IOException("Renaming changed notes, comparison or search");
            string longName = new string('图', 60);
            var labeled = await match.RenameLocal(longName, stop);
            var fromHistory = Path.Combine(data, "imported");
            if (!await LegacyReview.Import(labeled.Path, fromHistory, stop, new HashSet<string>()) ||
                LegacyReview.Scan(fromHistory, stop).Item1.Single().Label != longName)
                throw new IOException("Long history label lost during import");
            return "partial history restore, collision and retention protection, F2, comparison and long label import";
        }
        finally
        {
            reviewHistory?.Close();
            Portable.Data = previous;
        }
    }
}
