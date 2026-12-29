using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckHistoryWindow(IClassicDesktopStyleApplicationLifetime app)
    {
        string[] all=["open-enter","open-double","range","trash","pdf","png"];
        var cases=Environment.GetEnvironmentVariable("FLYPIN_HISTORY_WINDOW")?.Split(',') ?? all;
        string data=Path.Combine(Root,"env","data");
        if (cases.Length==0 || cases.Except(all).Any() || Portable.Data!=data ||
            Directory.EnumerateFileSystemEntries(data).Any()) throw new IOException("Use a fresh history profile");
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(28));
        var token=limit.Token;
        var home=Path.Combine(data,"history");
        var output=Directory.CreateDirectory(Path.Combine(Root,"out")).FullName;
        var colors=new[]{SKColors.Red,SKColors.Lime,SKColors.Blue,SKColors.Magenta};
        using var sample=new SKBitmap(120,80,SKColorType.Bgra8888,SKAlphaType.Premul);
        var mark=new PinMark(PinTool.Cover,0xff000000,2,[new(20,30),new(45,50)]);
        for (int i=0;i<4;i++)
        {
            sample.Erase(colors[i]);
            var before=EditorInkRenderer.Png(sample);
            sample.Erase(SKColors.Yellow);
            var time=new DateTime(2020,4,21+i,10,35,12);
            var xml=new XElement("ReviewInfo",new XElement("Captured",time),
                new XElement("Note",i==3 ? "复拍" : "批量 "+i),new XElement("Marks",LegacyReview.WriteMark(mark)));
            if (i==3) xml.Add(new XElement("Repeated",time.AddSeconds(12)));
            await LegacyReview.Store(home,time,xml,before,i==3 ? EditorInkRenderer.Png(sample) : null,token);
        }
        async Task Wait(Func<bool> ok,string phase)
        {
            for(int i=0;i<200 && !ok();i++) await Task.Delay(25,token);
            if(!ok()) throw new IOException(phase+" "+string.Join(" / ",app.Windows.Where(w=>w.IsVisible).Select(w=>w.Title)));
        }
        static Button Action(Window w,string text)=>w.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string==text);
        static void Click(Window w,string text)
        {
            var b=Action(w,text);
            if (!b.IsEffectivelyEnabled || !b.IsEffectivelyVisible) throw new IOException("Unavailable "+text);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        static void KeyPress(Control c,Key key,KeyModifiers mods=0) =>
            c.RaiseEvent(new KeyEventArgs { RoutedEvent=InputElement.KeyDownEvent, Key=key, KeyModifiers=mods });
        foreach(var name in cases)
        {
            ShowReviewHistory();
            var dialog=reviewHistory!;
            var list=dialog.GetVisualDescendants().OfType<ListBox>().Single(c=>c.Name=="records");
            var search=dialog.GetVisualDescendants().OfType<TextBox>().Single(c=>c.Name=="search");
            bool Has(string value)=>dialog.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.Text?.Contains(value)==true);
            await Wait(()=>list.ItemCount==4 && list.IsEnabled,"initial load");
            if (name!="open-double")
            {
                search.Text="批量";
                await Wait(()=>list.ItemCount==3 && list.SelectedIndex==0,"filter");
            }
            await Wait(()=>list.ContainerFromIndex(0)!=null && Has(name=="open-double"?"·　复拍":"·　批量 2"),"preview");
            var selected=(LegacyReview)list.SelectedItem!;
            using var pointer=new Pointer(666,PointerType.Mouse,true);
            void Row(int index,KeyModifiers mods=0,bool twice=false)
            {
                var item=(ListBoxItem)list.ContainerFromIndex(index)!;
                var root=item.GetPresentationSource()?.RootVisual ?? throw new IOException("Detached history row");
                var at=item.TranslatePoint(new Point(12,10),root)!.Value;
                var down=new PointerPressedEventArgs(item,pointer,root,at,1,
                    new(RawInputModifiers.LeftMouseButton | (RawInputModifiers)mods,PointerUpdateKind.LeftButtonPressed),mods,twice?2:1);
                if (twice) { item.RaiseEvent(new TappedEventArgs(InputElement.DoubleTappedEvent,down)); return; }
                item.RaiseEvent(down);
                item.RaiseEvent(new PointerReleasedEventArgs(item,pointer,root,at,2,
                    new((RawInputModifiers)mods,PointerUpdateKind.LeftButtonReleased),mods,MouseButton.Left));
            }
            void Reverse()
            {
                list.UnselectAll();
                for(int i=2;i>=0;i--) list.SelectedItems!.Add(list.Items[i]);
            }
            if (name.StartsWith("open-"))
            {
                bool repeat=name=="open-double";
                var bytes=File.ReadAllBytes(selected.Path);
                if (repeat) Row(0,twice:true); else KeyPress(list,Key.Enter);
                await Wait(()=>reviewHistory==null,"opening "+name);
                using var after=workbenchAfter==null ? null : SKBitmap.Decode(workbenchAfter);
                Check(IsVisible && !pins.Any() && editorMarks is [{Tool: PinTool.Cover}] &&
                    uncropped?.GetPixel(32,40)==colors[repeat?3:2] && workbenchNote?.Text==selected.Note &&
                    source?.GetPixel(32,40)==SKColors.Black && (repeat?after?.GetPixel(3,3)==SKColors.Yellow:after==null) &&
                    File.ReadAllBytes(selected.Path).SequenceEqual(bytes),"F05-09 "+name+" restored original, ink, note, repeat and no pin");
                await Snap(this,"history-"+name);
                continue;
            }
            if (name=="range")
            {
                var command=OperatingSystem.IsMacOS()?KeyModifiers.Meta:KeyModifiers.Control;
                Row(0);
                Row(2,command);
                Check(HistorySelection(list).Select(x=>x.Note).SequenceEqual(["批量 2","批量 0"]),"F05-10 Ctrl / Cmd toggles nonadjacent results");
                Row(0);
                Row(2,KeyModifiers.Shift);
                Check(HistorySelection(list).Length==3 && Has("已选 3 张") && !Action(dialog,"打开截图").IsEnabled,
                    "F05-10 Shift range excludes hidden record");
                await Snap(dialog,"history-range");
            }
            if(name=="trash")
            {
                var saved=File.ReadAllBytes(selected.Path);
                Click(dialog,"删除…");
                await Wait(()=>dialog.OwnedWindows.Any(w=>w.Title=="删除截图"),"confirmation");
                var prompt=dialog.OwnedWindows.Single(w=>w.Title=="删除截图");
                Check(Action(prompt,"取消").IsDefault && prompt.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.Text?.Contains("回收站")==true),
                    "F05-12 default cancel and explicit recoverable destination");
                Click(prompt,"删除");
                await Wait(()=>list.IsEnabled && list.ItemCount==2 && Has("已移到回收站 1 条"),"delete");
                Check(!File.Exists(selected.Path) && Directory.GetFiles(home+"-trash","*.flypin").Length==1,"F05-12 only selected entry moved");
                Click(dialog,"更多 ▾");
                Click(dialog,"回收站");
                await Wait(()=>list.IsEnabled && list.ItemCount==1,"recycle");
                Click(dialog,"还原");
                await Wait(()=>list.IsEnabled && Has("已还原 1 条"),"restore");
                Check(File.ReadAllBytes(selected.Path).SequenceEqual(saved) && Directory.GetFiles(home,"*.flypin").Length==4,
                    "F05-12 restored identical document");
            }
            if(name=="pdf")
            {
                Reverse();
                string? title=null;
                testHistoryPicker=value=>{ title=value; return null; };
                Click(dialog,"导出 PDF…");
                Check(title=="导出截图 PDF" && list.IsEnabled && !Directory.EnumerateFileSystemEntries(output).Any(),
                    "F05-14 cancel leaves no file");
                string dest=Path.Combine(output,"复核照片.pdf");
                testHistoryPicker=_=>dest;
                Click(dialog,"导出 PDF…");
                KeyPress(dialog,Key.Escape);
                await Wait(()=>list.IsEnabled && Has("已按列表顺序合并 3 页"),"merge");
                Check(dialog.IsVisible && File.Exists(dest) && !Directory.EnumerateFiles(output,"*.tmp").Any(),
                    "F05-14 custom PDF destination and busy Esc");
            }
            if(name=="png")
            {
                Reverse();
                var batch=HistorySelection(list);
                string Stem(int i)=>Path.GetFileNameWithoutExtension(batch[i].Path);
                string keep=Path.Combine(output,Stem(0)+".png");
                File.WriteAllText(keep,"existing file");
                File.WriteAllText(batch[1].Path,"broken test archive");
                testHistoryPicker=title=>title=="选择 PNG 导出目录"?output:null;
                Click(dialog,"导出 PNG…");
                await Wait(()=>list.IsEnabled && Has("已导出 2 / 3 张。"+Path.GetFileName(batch[1].Path)),"partial export");
                foreach(int i in new[]{0,2})
                {
                    using var image=SKBitmap.Decode(Path.Combine(output,Stem(i)+(i==0?"_1":"")+".png"));
                    Check(image is {Width:120,Height:80} && image.GetPixel(10,10)==colors[2-i] &&
                        image.GetPixel(30,40)==SKColors.Black,"F05-13 marked PNG "+i);
                }
                Check(Directory.GetFiles(output,"*.png").Length==3 && File.ReadAllText(keep)=="existing file" &&
                    !Directory.EnumerateFiles(output,"*.tmp").Any(),"F05-13 suffix _1 and failed row skipped, original intact");
                list.UnselectAll();
                list.SelectedIndex=1;
                await Wait(()=>Has("无法预览。"),"broken preview");
                Check(!Action(dialog,"打开截图").IsEnabled,"F05-07 invalid preview disables Open");
                list.SelectedIndex=0;
                await Wait(()=>Has("·　批量 2") && Action(dialog,"打开截图").IsEnabled,"preview recovery");
            }
            testHistoryPicker=null;
            dialog.Close();
            await Wait(()=>reviewHistory==null,"closing");
        }
    }
}
