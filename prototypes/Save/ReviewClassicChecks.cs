using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using System.Xml.Linq;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private async Task CheckClassicHistory(string output)
    {
        output = Path.GetFullPath(output);
        string home = Path.Combine(Portable.Data,"history");
        if (Portable.Data != Path.Combine(output,"env","data") || Directory.Exists(home) ||
            File.Exists(LegacyReview.BaselinePath)) throw new IOException("A new test profile is required");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(32));
        var token = limit.Token;
        using var report = new StreamWriter(Path.Combine(output,"classic-history.txt")) { AutoFlush = true };
        void Check(bool passed,string label)
        {
            report.WriteLine((passed ? "PASS " : "FAIL ") + label);
            if (!passed) throw new IOException(label);
        }
        async Task Until(Func<bool> ready)
        {
            while (!ready()) await Task.Delay(30,token);
        }
        static void Press(Control target,Key key,KeyModifiers mods = KeyModifiers.None) =>
            target.RaiseEvent(new KeyEventArgs { RoutedEvent=InputElement.KeyDownEvent,Key=key,KeyModifiers=mods });
        static void Click(Window target,string text) =>
            target.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == text)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var command = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        ConfigureWorkbench();
        using var original = new SKBitmap(120,80,SKColorType.Bgra8888,SKAlphaType.Premul);
        original.Erase(SKColors.White);
        await LegacyReview.SaveLimit(Portable.Data,2);
        await LegacyReview.Archive(Portable.Data,original,null,token,note:"首条自动记录");
        var archived = Directory.GetFiles(home,"*.flypin").Single();
        for (int i=0;i<3;i++)
        {
            using var page = new SKBitmap(120,80);
            page.Erase(new[] { SKColors.Red,SKColors.Lime,SKColors.Blue }[i]);
            var time = new DateTime(2020,4,21+i,10,35,12);
            var xml = new XElement("ReviewInfo",new XElement("Captured",time),
                new XElement("Note","批量 "+i),new XElement("Marks"));
            await LegacyReview.Store(home,time,xml,EditorInkRenderer.Png(page),null,token);
        }
        ShowReviewHistory();
        var dialog = reviewHistory!;
        var list = dialog.GetVisualDescendants().OfType<ListBox>().Single(c => c.Name=="records");
        var search = dialog.GetVisualDescendants().OfType<TextBox>().Single(c => c.Name=="search");
        async Task FocusSelected()
        {
            list.ScrollIntoView(list.SelectedIndex);
            await Until(()=>list.ContainerFromIndex(list.SelectedIndex)!=null);
            list.ContainerFromIndex(list.SelectedIndex)!.Focus();
            await Until(()=>list.IsKeyboardFocusWithin);
        }
        await Until(()=>list.IsEnabled && list.ItemCount==4 && search.IsFocused);
        search.Text = "2020-04-22";
        await Until(()=>list.ItemCount==1);
        var dated = (LegacyReview)list.SelectedItem!;
        await FocusSelected();
        Press(list,Key.F,command);
        Check(search.IsFocused && search.SelectedText=="2020-04-22" && dated.Note=="批量 1","F05-08 first focus, date search and Ctrl+F");
        search.Text = "";
        await Until(()=>list.ItemCount==4);
        Check(list.SelectedItem as LegacyReview == dated,"F05-08 clearing search retains current row");
        list.SelectedItem = list.Items.OfType<LegacyReview>().Single(x=>x.Path==archived);
        await FocusSelected();
        if (list.SelectedItems!.Count!=1 || !dialog.GetVisualDescendants().OfType<Button>()
                .Single(b=>b.Content is "重命名").IsEffectivelyEnabled)
            throw new IOException($"Expected one editable local record, got {list.SelectedItems!.Count}");
        Press(list,Key.F2);
        await Until(()=>dialog.OwnedWindows.Any(w=>w.Title=="重命名截图"));
        var rename = dialog.OwnedWindows.Single(w=>w.Title=="重命名截图");
        var name = rename.GetVisualDescendants().OfType<TextBox>().Single();
        Check(name.MaxLength==72,"F05-10/11 F2 opens 72-character editor");
        name.Text = "工程复核";
        Click(rename,"重命名");
        await Until(()=>list.IsEnabled && !rename.IsVisible && list.SelectedItem is LegacyReview { Label:"工程复核" });
        search.Text = "工程复核";
        await Until(()=>list.ItemCount==1);
        var renamed = (LegacyReview)list.SelectedItem!;
        Check(renamed.Note=="首条自动记录" && File.Exists(renamed.Path),"F05-08/11 renamed Chinese search and retained note");
        search.Text = "批量";
        await Until(()=>list.ItemCount==3);
        await FocusSelected();
        Press(list,Key.A,command);
        Check(list.SelectedItems!.Count==3 && HistorySelection(list).All(x=>x.Note.StartsWith("批量")),"F05-10 select only visible rows");
        Press(list,Key.Delete);
        await Until(()=>dialog.OwnedWindows.Any(w=>w.Title=="删除截图"));
        Click(dialog.OwnedWindows.Single(w=>w.Title=="删除截图"),"取消");
        await Until(()=>list.IsEnabled);
        Check(Directory.GetFiles(home,"*.flypin").Length==4 && list.SelectedItems!.Count==3,"F05-10/12 Delete, cancel, selection retained");
        list.UnselectAll();
        for (int i=2;i>=0;i--) list.SelectedItems!.Add(list.Items[i]);
        var selected = HistorySelection(list);
        string namedPdf = Path.Combine(output,"复核照片.pdf");
        await LegacyReview.ExportPdf(selected,output,token,_=>{},namedPdf);
        Check(selected.Select(x=>x.Note).SequenceEqual(["批量 2","批量 1","批量 0"]) && File.Exists(namedPdf),
            "F05-14 reverse selection exports a named PDF in displayed order");
        Press(dialog,Key.Escape);
        await Until(()=>reviewHistory==null);
        Check(!dialog.IsVisible,"F05-10 Esc closes history");
        await LegacyReview.Archive(Portable.Data,original,null,token);
        await Task.Delay(15,token);
        await LegacyReview.Archive(Portable.Data,original,null,token);
        var trashed = LegacyReview.Scan(home+"-trash",token).Item1.Single();
        Check(!File.Exists(renamed.Path) && trashed.Label==renamed.Label && Directory.GetFiles(home,"*.flypin").Length==5,
            "F05-11 quota removes oldest renamed automatic capture, manual records kept");
        await LegacyReview.MoveLocal([trashed],true,token);
        await LegacyReview.Archive(Portable.Data,original,null,token);
        Check(LegacyReview.Scan(home,token).Item1.Any(item=>item.Label==renamed.Label),"F05-12 restored capture survives the next trim");
        var display = new PixelRect(0,0,640,480);
        var anchor = new ReviewAnchor(display,display.Size,new(50,60,120,80),ReviewAnchor.CurrentBackend);
        LoadSelection(original,null,[],null,anchor);
        workbenchNote!.Text = "批注测试";
        SaveEditorBaseline(this,new RoutedEventArgs());
        await Until(()=>!savingBaseline);
        for (int i=0;i<2;i++)
        {
            var (seed,marks)=await BuildWorkbenchSeed(workbenchNote.Text);
            var retake = new ReviewCapture(seed,null);
            using var after = original.Copy();
            for (int y=24;y<30;y++)
                for (int x=24;x<30;x++) after.SetPixel(x,y,i==0 ? SKColors.Blue : SKColors.Red);
            retake.Capture(after,display,display.Size,new(70+i,65,120,80));
            await ApplyWorkbenchRetake(source!,seed,marks,retake);
        }
        var saved = LegacyReview.Inspect(LegacyReview.BaselinePath).WorkbenchData();
        using var newest = SKBitmap.Decode(saved.After);
        Check(newest.GetPixel(26,26)==SKColors.Red && CurrentReviewAnchor()?.Selection.X==71 &&
            ReviewAnchor.Read(saved.Seed.Info,[display]).Selection.X==71 && saved.After!.SequenceEqual(workbenchAfter!),
            "F05-19/20 second retake replaces saved comparison and position");
        var slider = comparisonPanel!.Children.OfType<Grid>().Single().Children.OfType<Slider>().Single();
        foreach (int n in new[] { 0,100,50 })
        {
            slider.Value = n;
            if (comparisonView!.Fraction != n / 100d) throw new IOException("Wrong split value");
        }
        Check(true,"F05-22 split at left, right and midpoint");
        var both = await BuildFeedback(0);
        var image = await BuildFeedback(1);
        var text = await BuildFeedback(2);
        using var pageImage = SKBitmap.Decode(both.Image);
        Check(image.Text==null && image.Image!=null && text.Image==null && text.Text==both.Text &&
            both.Text!.Contains("橙色区域发生变化") && both.Text.Contains("批注测试") && both.Text.Contains("复拍") &&
            pageImage.GetPixel(12+20,32+20)==SKColors.White && pageImage.GetPixel(144+20,32+20)==SKColors.DarkOrange,
            "F05-23 three payload modes, notes, times, left baseline and orange highlight on right");
        File.WriteAllBytes(Path.Combine(output,"comparison.png"),both.Image!);
        SelectBoardTool(PinTool.Ignore);
        var model = ActiveBoard() ?? throw new IOException("Missing editable workbench");
        if (!model.Begin(new(19,19))) throw new IOException("Ignore start");
        CommitBoard(model.End(new(43,43)));
        await Until(()=>!editingInk);
        await baselineWrites;
        string? Description() => LegacyReview.Inspect(LegacyReview.BaselinePath).WorkbenchData().Marks.SingleOrDefault()?.Tool.ToString();
        Check(Description()=="Ignore" && (await BuildFeedback(2)).Text!.Contains("未检出显著差异"),
            "F05-22/23 saved ignore area suppresses change and updates feedback");
        CommitBoard(model.Undo());
        await Until(()=>!editingInk);
        Check((await BuildFeedback(2)).Text!.Contains("橙色区域发生变化"),"F05-22 undo restores differences");
        CommitBoard(model.Redo());
        await Until(()=>!editingInk);
        await baselineWrites;
        var final = LegacyReview.Inspect(LegacyReview.BaselinePath);
        Check(Description()=="Ignore" && final.Difference(token).Regions([],token).Length==0,
            "F05-22 redo retained by reloaded baseline");
    }
}
