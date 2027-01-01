using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Media.Imaging;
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
        if (cases.Length==0 || cases.Except(all.Append("bound-retake").Append("appearance").Append("selection-fill").Append("late").Append("composition")).Any() || Portable.Data!=data ||
            Directory.EnumerateFileSystemEntries(data).Any()) throw new IOException("Use a fresh history profile");
        if (cases.Contains("composition"))
        {
            ProfileTestDesktop.Require();
            if (cases.Length != 1 || IsVisible || canReactivate || tray != null || source != null || registered.Count != 0)
                throw new IOException("An isolated history search is required");
            EditorClipboardText = false;
            ForegroundFullscreen.TestForegroundSource = () => 0;
        }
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
            if (i==2 && cases.Contains("bound-retake"))
            {
                var archived=new ReviewAnchor(new(0,0,1024,768),new(1024,768),new(100,80,120,80),"x11")
                    { NeedsWindow=true, SavedWindow=new(new(480,300),new(20,30),0) };
                xml.Add(archived.Xml());
            }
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
            await Wait(()=>list.ContainerFromIndex(0)!=null && Has(name=="open-double"?"2020-04-24  10:35:12　·":"2020-04-23  10:35:12　·"),"preview");
            var selected=(LegacyReview)list.SelectedItem!;
            if (name=="composition")
            {
                await Wait(()=>Action(dialog,"打开截图").IsEnabled,"ready for Enter");
                var own = RegionPicker.ReleaseHandle(dialog);
                CaptureFocus.SetActiveWindow(own);
                CaptureFocus.SetFocus(own);
                search.Focus();
                await Wait(()=>dialog.IsActive && search.IsFocused && CaptureFocus.GetFocus()==own,"focused history search");
                // The first Enter precedes visible preedit and Escape comes
                // after it clears. Neither should reach the history dialog.
                WindowsImeSession.Gap(search);
                await Task.Delay(80,token);
                Check(dialog.IsVisible && search.IsFocused && search.Text=="批量" && ReferenceEquals(list.SelectedItem,selected) &&
                    !IsVisible && source==null && Action(dialog,"打开截图").IsEnabled,
                    "F05-08 pending Enter, Ctrl+Enter and Escape retain focused filter, selection and unopened workbench");
                WindowsImeSession.Signal(search,false);
                KeyPress(search,Key.Escape);
                await Wait(()=>reviewHistory==null,"released history Escape");
                Check(!dialog.IsVisible && !IsVisible && source==null && WindowsImeSession.Released(search),
                    "F05-08 after composition Escape dismisses only history and detaches observer");
                continue;
            }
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
            if (name is "appearance" or "selection-fill")
            {
                var row=(ListBoxItem)list.ContainerFromIndex(0)!;
                var image=dialog.GetVisualDescendants().OfType<Image>().Single(x=>x.Name=="preview");
                var buttons=new[]{"删除…","重命名","导出 PDF…","导出 PNG…","打开截图"}.Select(s=>Action(dialog,s)).ToArray();
                var title=row.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(x=>x.Classes.Contains("recordTitle"));
                await Wait(()=>row.GetVisualDescendants().OfType<Image>().Any(x=>x.Source!=null),"thumbnail");
                var theme=DesktopTheme.Index;
                try
                {
                    foreach (var (w,h,scale,night) in new[]{(822,497,1d,false),(640,390,1.5,false),(640,390,2d,true)})
                    {
                        DesktopTheme.Apply(Application.Current!,night?FlyPin.Core.ThemePreference.DarkIndex:FlyPin.Core.ThemePreference.LightIndex);
                        dialog.Width=w;
                        dialog.Height=h;
                        await Wait(()=>Math.Abs(dialog.ClientSize.Width-w)<2 && Math.Abs(dialog.ClientSize.Height-h)<2,"history client size");
                        await Task.Delay(100,token);
                        dialog.UpdateLayout();
                        Point At(Visual visual)=>visual.TranslatePoint(default,dialog)!.Value;
                        if (name=="appearance") Check(Math.Abs(row.Bounds.Height-56)<1 && Math.Abs(list.Bounds.Width-(w-28)*.35+6)<=2 &&
                            At(image).X>=At(list).X+list.Bounds.Width && image.Source!=null &&
                            buttons.All(b=>b.IsEffectivelyEnabled && Math.Abs(b.Bounds.Width-104)<=1/dialog.RenderScaling &&
                                Math.Abs(b.Bounds.Height-34)<=1/dialog.RenderScaling &&
                                At(b).X>0 && At(b).X+104<=w && At(b).Y+34<=h) &&
                            buttons.Zip(buttons.Skip(1)).All(p=>Math.Abs(At(p.Second).X-At(p.First).X-110)<=1),
                            $"F05-07 size={w}x{h}, scale={dialog.RenderScaling}, list={list.Bounds} row={row.Bounds} buttons={buttons[0].Bounds} actions={At(buttons[0])} to {At(buttons[4])}");
                        using var target=new RenderTargetBitmap(PixelSize.FromSize(dialog.ClientSize,scale),new Vector(96*scale,96*scale));
                        target.Render(dialog);
                        var outputPath=Path.Combine(Root,$"history-{w}-{(int)(scale*100)}.png");
                        await using (var stream=File.Create(outputPath)) target.Save(stream,new PngBitmapEncoderOptions());
                        using var pic=SKBitmap.Decode(outputPath);
                        SKColor Pixel(Visual v,double x,double y)=>pic.GetPixel((int)((At(v).X+x)*scale),(int)((At(v).Y+y)*scale));
                        SKColor fill=night ? new(0xff224e48) : new(0xffc5dcd3);
                        var panel=night ? new SKColor(0xff102e30) : new SKColor(0xffeaf4ef);
                        var accent=night ? new SKColor(0xff7ceec0) : new SKColor(0xff14684f);
                        var marker=Pixel(image,image.Bounds.Width*32/120,image.Bounds.Height*.5);
                        var selectedFill=Pixel(row,6,28);
                        var selectedText=title?.Foreground as Avalonia.Media.ISolidColorBrush;
                        // The Fluent presenter may cover the middle of the row while
                        // leaving the outer 6 pixels of the custom background visible.
                        var center=Pixel(row,row.Bounds.Width*.55,28);
                        Check(center==fill && Pixel(row,1,1)==panel && selectedFill==fill && Pixel(row,6,58+20)==panel &&
                            selectedText?.Color.ToUInt32()==(uint)accent && Pixel(buttons[^1],10,16)==accent &&
                            marker==SKColors.Black && Pixel(row,25,28)==SKColors.Black,
                            $"F05-07 render {scale}x night={night} background={Pixel(row,1,1)} selection={selectedFill} center={center} "+
                            $"title={selectedText?.Color} primary={Pixel(buttons[^1],10,16)} ink={marker} thumb={Pixel(row,25,28)}");
                    }
                    if (name=="selection-fill") { dialog.Close(); continue; }
                    Row(1,OperatingSystem.IsMacOS()?KeyModifiers.Meta:KeyModifiers.Control);
                    Check(!buttons[^1].IsEnabled && !buttons[1].IsEnabled && buttons[0].IsEnabled &&
                        buttons[2].IsEnabled && buttons[3].IsEnabled,"F05-07 selected row input through new template");
                }
                finally { DesktopTheme.Apply(Application.Current!,theme); }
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
            var shown=dialog.GetVisualDescendants().OfType<Image>().Single(x=>x.Name=="preview");
            var detail=dialog.GetVisualDescendants().OfType<TextBlock>().Single(x=>x.Name=="detail");
            if(name=="bound-retake")
            {
                var original=File.ReadAllBytes(selected.Path);
                var stamp=File.GetLastWriteTimeUtc(selected.Path);
                Click(dialog,"更多 ▾");
                var again=Action(dialog,"原位复拍");
                var rebind=Action(dialog,"重新框选");
                await Wait(()=>again.Bounds.Width>0 && again.IsEffectivelyEnabled,"retake tools");
                again.Focus();
                await Wait(()=>again.IsFocused,"focus before retake");
                bool hidden=false;
                int reads=0;
                dialog.PropertyChanged+=(_,e)=>{ if(e.Property==Window.IsVisibleProperty && !dialog.IsVisible) hidden=true; };
                testCaptureSource=(_,_)=>{ reads++; throw new IOException("Unexpected screenshot"); };
                try
                {
                    Click(dialog,"原位复拍");
                    await Wait(()=>list.IsEnabled && detail.Text!="正在准备截图…","window anchor refusal");
                    Check(!hidden && dialog.IsVisible && again.IsFocused && reads==0 && !capturing &&
                        rebind.IsEffectivelyVisible && rebind.IsEffectivelyEnabled && rebind.Bounds.Width>0 &&
                        detail.Text=="原窗口绑定已失效，请点“重新框选”选择 120 × 80 px 区域。" &&
                        ReferenceEquals(list.SelectedItem,selected) && search.Text=="批量" && shown.Source!=null &&
                        File.GetLastWriteTimeUtc(selected.Path)==stamp && File.ReadAllBytes(selected.Path).SequenceEqual(original) &&
                        Directory.GetFiles(home,"*.flypin").Length==4,
                        $"F05-18 bound-x11 history retained, hidden={hidden} focus={again.IsFocused} reads={reads} detail={detail.Text}");
                    await Snap(dialog,"history-bound-retake");
                }
                finally { testCaptureSource=null; }
            }
            if(name=="late")
            {
                var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                PinHistoryPreview.PreviewGate=release.Task;
                try
                {
                    list.SelectedIndex=1;
                    Check(shown.Source==null && detail.Text=="正在读取预览…","pending preview held while starting export");
                    testHistoryPicker=_=>output;
                    Click(dialog,"导出 PNG…");
                    await Wait(()=>list.IsEnabled,"wait for single PNG");
                    Check(detail.Text=="已导出 1 / 1 张。" && Directory.GetFiles(output,"*.png").Length==1,
                        "action completes before delayed preview");
                    release.SetResult();
                    await Wait(()=>shown.Source!=null,"delayed preview visible");
                    Check(detail.Text=="已导出 1 / 1 张。","F05-13 late preview updates image without hiding result");
                    list.SelectedIndex=2;
                    await Wait(()=>shown.Source!=null,"new selection rendered");
                    Check(detail.Text?.StartsWith("2020-04-21  10:35:12　·")==true,"next selection clears prior result");
                }
                finally { release.TrySetResult(); PinHistoryPreview.PreviewGate=null; }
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
                await Wait(()=>list.IsEnabled && list.ItemCount==2 && shown.Source!=null,"delete and load next preview");
                Check(detail.Text=="已移到回收站 1 条。","F05-12 feedback after reload: "+detail.Text);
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
                await Wait(()=>list.IsEnabled && shown.Source!=null,"export and reload");
                Check(detail.Text?.StartsWith("已导出 2 / 3 张。"+Path.GetFileName(batch[1].Path))==true,
                    "F05-13 summary after preview, files="+Directory.GetFiles(output,"*.png").Length+" "+detail.Text);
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
                await Wait(()=>Has("2020-04-23  10:35:12　·") && Action(dialog,"打开截图").IsEnabled,"preview recovery");
            }
            testHistoryPicker=null;
            dialog.Close();
            await Wait(()=>reviewHistory==null,"closing");
        }
    }
}
