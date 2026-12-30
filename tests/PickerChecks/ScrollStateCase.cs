#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private Action<SKBitmap>? scrollPinFixture;
    private sealed class StateWheel(Action move) : IScrollWheel
    {
        public void Step(bool horizontal,int direction) => move();
        public void Dispose() { }
    }

    private static SKBitmap ScrollPattern(bool horizontal,int start,int length=161,int cross=96,int seed=137)
    {
        var image=new SKBitmap(horizontal ? length : cross,horizontal ? cross : length,
            SKColorType.Bgra8888,SKAlphaType.Premul);
        for(int y=0;y<length;y++)
        {
            var random=new Random(seed+start+y);
            for(int x=0;x<cross;x++)
            {
                var color=new SKColor((byte)random.Next(256),(byte)random.Next(256),(byte)random.Next(256));
                image.SetPixel(horizontal ? y : x,horizontal ? x : y,color);
            }
        }
        return image;
    }

    // PNG decoders may use RGBA while captured samples are BGRA. SKColor
    // compares logical channels exactly, irrespective of byte order and stride.
    private static bool SameScrollPixels(SKBitmap? actual, SKBitmap expected)
    {
        if (actual == null || actual.Width!=expected.Width || actual.Height!=expected.Height) return false;
        var observed=actual.Pixels;
        var reference=expected.Pixels;
        for(int i=0;i<reference.Length;i++)
            if (observed[i]!=reference[i])
                throw new IOException($"Pixel {i%actual.Width},{i/actual.Width} {actual.ColorType} {observed[i]} "+
                    $"expected {expected.ColorType} {reference[i]}");
        return true;
    }

    internal async Task CheckScrollState(IClassicDesktopStyleApplicationLifetime app)
    {
        if (Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") || canReactivate || tray!=null ||
            source!=null || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Fresh isolated data and detached workbench required");
        string[] all=["axis","restart","preview","edge","pdf-v","pdf-h","output","save","quick"];
        var selected=Environment.GetEnvironmentVariable("FLYPIN_SCROLL_STATE")?.Split(',') ?? all;
        string[] followup=["restart-copy","copy-only","pin-deliver","pin-retry","save-return","actions-return","portal-preview","portal-edge"];
        if (selected.Length==0 || selected.Except(all.Concat(followup)).Any()) throw new IOException("Unknown scroll state case");
        var settings=LongCaptureSettings.Read(Portable.Data);
        if (settings!=new LongCaptureSettings(false,false,true,true)) throw new IOException("Wrong defaults");
        (settings with { LongIncludeCursor=false }).Store(Portable.Data);
        new QuickOptions(Root,"quick-state.png",false,false).Store();
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(29));
        var token=stop.Token;
        foreach(string id in selected)
        {
            void Step(string what)
            {
                if (DesktopCapture.UsesPortal)
                    File.AppendAllText(Path.Combine(Root,"steps.txt"),$"{DateTime.UtcNow:HH:mm:ss.fff} {id} {what}\n");
            }
            Step("building initial stitch");
            bool horizontal=id=="pdf-h", pdf=id is "pdf-v" or "pdf-h";
            bool axisCase=id=="axis", edge=id is "edge" or "portal-edge";
            int start=pdf ? 3040 : axisCase || edge ? 0 : 80;
            int span=edge ? 490 : 161, cross=edge ? 800 : 96;
            var area=edge ? new PixelRect(0,0,cross,span) : new PixelRect(0,0,1200,750);
            var region=edge ? area : new PixelRect(90,90,horizontal ? span : cross,horizontal ? cross : span);
            using var first=ScrollPattern(horizontal,0,span,cross);
            var session=new ScrollSession(first,horizontal);
            for (int i=40;i<=start;i+=40)
            {
                using var frame=ScrollPattern(horizontal,i);
                if (session.Append(frame)!=40) throw new IOException("Cannot stage "+id+" row "+i);
            }
            using var expected=ScrollPattern(horizontal,0,start+span,cross);
            var changes=new List<bool>();
            int reads=0, wheels=0, copies=0;
            bool contaminated=false;
            Func<bool>? overlayVisible=null;
            string mode="ordinary";
            Window? Mini()=>app.Windows.FirstOrDefault(w=>w.IsVisible && w.Title=="长图预览");
            async Task<SKBitmap?> Read(CancellationToken cancel)
            {
                await Task.Delay(5,cancel);
                reads++;
                if (edge && Mini()!=null || overlayVisible?.Invoke()==true) contaminated=true;
                if (mode=="missing") return null;
                if (mode=="error") throw new IOException("模拟首帧读取失败");
                if (mode=="wrong") return ScrollPattern(false,0,span-1);
                if (mode=="fresh") return ScrollPattern(false,0,span,cross,8000);
                if (mode=="switched") return ScrollPattern(true,start,cross,span,9000);
                if (mode=="mismatch") return ScrollPattern(false,0,span,cross,5000);
                return ScrollPattern(horizontal,start,span,cross);
            }
            bool refuseCopy=id is "restart" or "restart-copy";
            testCaptureOutput=png=>
            {
                using var actual=SKBitmap.Decode(png);
                if (!SameScrollPixels(actual,expected)) throw new IOException("Wrong copied pixels");
                copies++;
                if (refuseCopy) throw new IOException("模拟复制失败");
                return Task.CompletedTask;
            };
            scrollFileFixture=_=>null;
            scrollRecognitionFixture=(_,_)=>throw new IOException("Unexpected recognition");
            Step("creating toolbar");
            var operation=ScrollToolbar.RunSession(session,area,region,area.Size,1,horizontal,null,null,token,Read,
                changes.Add,virtualWheel:()=>new StateWheel(()=> { start+=20; wheels++; }));
            var bar=app.Windows.Single(w=>w.Title=="FlyPin 滚动截图");
            Step("toolbar created");
            T Find<T>(string name) where T:Control =>
                bar.GetVisualDescendants().OfType<T>().Single(c=>c.Name==name);
            var axis=Find<ComboBox>("direction");
            var ready=Find<Button>("done");
            var state=Find<TextBlock>("dimensions");
            string? Feedback() => Avalonia.Automation.AutomationProperties.GetHelpText(state);
            static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            void Invoke(string name)=>Click(Find<Button>(name));
            void KeyPress(Key key)=>bar.RaiseEvent(new KeyEventArgs { RoutedEvent=InputElement.KeyDownEvent, Key=key });
            async Task Wait(Func<bool> ok,string what)
            {
                Step("wait "+what);
                for(int n=0;n<245 && !ok();n++)
                {
                    if (operation.IsFaulted) await operation;
                    await Task.Delay(16,token);
                }
                Step((ok()?"ready ":"timeout ")+what);
                if (!ok()) throw new IOException($"{id} {what}, reads {reads}, state {Feedback()}, windows "+
                    string.Join(",",app.Windows.Where(w=>w.IsVisible).Select(w=>w.Title)));
            }
            async Task<Button> Prepare(string name)
            {
                await Wait(()=>ready.IsEnabled && bar.IsVisible && bar.IsEnabled,"ready "+name);
                var button=Find<Button>(name);
                bar.Activate();
                button.Focus();
                await Wait(()=>button.IsKeyboardFocusWithin,"focus before "+name);
                return button;
            }
            async Task Returned(Button button,string reason)
            {
                await Wait(()=>ready.IsEnabled && bar.IsVisible && bar.IsEnabled &&
                    button.IsKeyboardFocusWithin && !bar.OwnedWindows.Any(w=>w.IsVisible),"focus after "+reason);
                using var current=session.Finish();
                Check(!operation.IsCompleted && !IsVisible && pinEditor==null && SameScrollPixels(current,expected),
                    "F06-14 "+reason+" restores focus on "+button.Name+" and exact stitch");
            }
            async Task FinishAfterReturn()
            {
                start+=40;
                Next();
                await Wait(()=>ready.IsEnabled && bar.IsVisible && session.Length==start+span,"new scroll following error");
                KeyPress(Key.E);
                using var result=await operation.WaitAsync(token);
                using var more=ScrollPattern(horizontal,0,start+span);
                Check(SameScrollPixels(result,more),"F06-14 "+id+" actually continues another 40px");
            }
            void Next()
            {
                var next=bar.GetVisualDescendants().OfType<Button>().Single(c=>c.Content is "下一帧");
                if (next.IsVisible) Click(next);
            }
            async Task Restart(bool yes,string response)
            {
                Step("restart "+response+(yes?" confirm":" cancel"));
                KeyPress(Key.L);
                Window? Dialog()=>app.Windows.FirstOrDefault(w=>w.IsVisible && w.Title=="重新开始长截图");
                await Wait(()=>Dialog()!=null,"restart prompt");
                mode=response;
                var control=Dialog()!.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string==
                    (yes ? "重新开始":"取消"));
                if (DesktopCapture.UsesPortal)
                    await Wait(()=>control.Bounds.Width>1 && control.IsEffectivelyVisible,"mapped restart button");
                Step("close restart dialog "+response);
                Click(control);
                await Wait(()=>ready.IsEnabled && bar.IsEnabled && bar.IsVisible && Dialog()==null,"restart returns");
                mode=response=="fresh" ? "fresh" : "ordinary";
            }
            try
            {
                if (axisCase)
                {
                    mode="missing";
                    axis.SelectedIndex=1;
                    await Wait(()=>ready.IsEnabled && reads>0,"declined switch");
                    Check(axis.SelectedIndex==0 && changes.Count==0 && axis.IsEnabled,
                        "F06-05 denied capture leaves original direction and callback unchanged");
                    mode="switched";
                    axis.SelectedIndex=1;
                    await Wait(()=>ready.IsEnabled && changes.Count==1,"new horizontal first frame");
                    start=32;
                    Next();
                    await Wait(()=>state.Text=="128 × 161","first horizontal stitch");
                    Check(!axis.IsEnabled && changes.Single() && LongCaptureSettings.Read(Portable.Data)==
                        new LongCaptureSettings(false,false,false,true),
                        "F06-05 locked after horizontal append, session direction does not alter stored preferences");
                    KeyPress(Key.E);
                    using var result=await operation.WaitAsync(token);
                    using var horizontalStrip=ScrollPattern(true,0,128,161,9000);
                    Check(SameScrollPixels(result,horizontalStrip),"F06-05 changed direction uses the fresh screen, not the old first frame");
                }
                else if (id is "restart" or "restart-copy")
                {
                    if (id=="restart")
                    {
                        await Restart(false,"ordinary");
                        foreach(var response in new[]{"missing","wrong","error"})
                        {
                            await Restart(true,response);
                            Check(!axis.IsEnabled && !operation.IsCompleted && ready.IsEnabled,
                                "F06-13 declined, then "+response+" first frame preserves locked stitch");
                        }
                    }
                    Invoke("copyLong");
                    await Wait(()=>ready.IsEnabled && copies==1,"copy retry retains original 241 rows");
                    Check(bar.IsVisible && !operation.IsCompleted,"F06-13/14 copy failure keeps exact old stitch available");
                    await Restart(true,"fresh");
                    Check(axis.IsEnabled && Feedback()=="已从当前画面重新开始","F06-13 successful fresh frame unlocks direction");
                    KeyPress(Key.E);
                    using var result=await operation.WaitAsync(token);
                    using var fresh=ScrollPattern(false,0,161,96,8000);
                    Check(SameScrollPixels(result,fresh),"F06-13 only fresh first frame survives successful replacement");
                }
                else if (pdf)
                {
                    string name=horizontal ? "horizontal-3201" : "vertical-3201";
                    string path=Path.Combine(Root,name+".pdf");
                    using (var png=ChatImage.EncodePng(expected,expected.Width,expected.Height))
                        File.WriteAllBytes(Path.Combine(Root,name+".png"),png.ToArray());
                    scrollFileFixture=extension=>extension==".pdf" ? path : null;
                    Invoke("splitPdf");
                    await Wait(()=>ready.IsEnabled && File.Exists(path),"export");
                    string content=System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(path));
                    Check(bar.IsVisible && !operation.IsCompleted &&
                        System.Text.RegularExpressions.Regex.Matches(content,@"/Type\s*/Page\b").Count==3,
                        "F06-16 "+id+" direct three-page PDF, controller remains usable");
                    start+=40;
                    Next();
                    await Wait(()=>session.Length==3241,"append after PDF");
                    KeyPress(Key.E);
                    using var result=await operation.WaitAsync(token);
                    using var more=ScrollPattern(horizontal,0,3241);
                    Check(SameScrollPixels(result,more),"F06-16 "+id+" unchanged page order and subsequent 40px stitch");
                }
                else if (id=="preview")
                {
                    if (DesktopCapture.UsesPortal) throw new IOException("Live dock requires a positioned desktop");
                    async Task CheckView(int? offset,string step)
                    {
                        await Wait(()=>Mini()!=null && ready.IsEnabled,"live dock "+step);
                        await Snap(Mini()!,"preview-"+step);
                        using var view=SKBitmap.Decode(Path.Combine(Root,"preview-"+step+".png"));
                        bool Line(int y,Func<SKColor,bool> match)=>Enumerable.Range(2,view.Width-4)
                            .Count(x=>match(view.GetPixel(x,y)))>view.Width/2;
                        bool blue=Line(0,p=>p.Blue>220 && p.Green>110 && p.Green<180 && p.Red<80);
                        var green=Enumerable.Range(0,view.Height)
                            .Where(y=>Line(y,p=>p.Green>180 && p.Red<108 && p.Blue<165)).ToArray();
                        int expectedTop=2+(int)Math.Round((view.Height-4)*(double)(offset??0)/session.Length);
                        Check(blue && (offset==null ? green.Length==0 : green.Length>=2 &&
                            Math.Abs(green.Min()-expectedTop)<=2 && green.Max()>=view.Height-4),
                            $"F06-06 {step} live frame blue={blue} green={string.Join(",",green)} expected={expectedTop}");
                    }
                    await CheckView(80,"start");
                    mode="mismatch";
                    await Wait(()=>Feedback()?.Contains("重新读取")==true,"mismatch");
                    Invoke("toggleLongPreview");
                    await Wait(()=>ready.IsEnabled && Mini()==null,"hide dock");
                    Invoke("toggleLongPreview");
                    await CheckView(null,"mismatch");
                    start=120;
                    mode="ordinary";
                    await Wait(()=>session.Length==281,"recovery");
                    await CheckView(120,"recovered");
                    var automatic=Find<CheckBox>("auto");
                    automatic.IsChecked=true;
                    await Wait(()=>wheels>0,"start synthetic automatic scroll");
                    Invoke("toggleLongPreview");
                    await Wait(()=>ready.IsEnabled && Mini()==null,"toggle off while scrolling");
                    Invoke("toggleLongPreview");
                    await Wait(()=>ready.IsEnabled && Mini()!=null && session.Length>281,"live resume");
                    Check(automatic.IsChecked==true && wheels>0 && axis.IsEnabled==false,
                        "F06-06 hiding and expanding live preview does not stop automatic motion");
                    KeyPress(Key.Escape);
                }
                else if (id is "portal-preview" or "portal-edge")
                {
                    if (!DesktopCapture.UsesPortal) throw new IOException("Wayland dock requires Wayland");
                    var dock=Find<Border>("longPreviewDock");
                    overlayVisible=()=>bar.IsVisible || dock.IsEffectivelyVisible;
                    async Task VerifyDock(bool matched,string phase)
                    {
                        await Wait(()=>ready.IsEnabled && bar.IsVisible && dock.IsEffectivelyVisible &&
                            dock.Child is { Bounds.Width: >10, Bounds.Height: >10 } &&
                            dock.Bounds.Bottom<=bar.ClientSize.Height+1,"portal view "+phase);
                        var view=dock.Child!;
                        bar.UpdateLayout();
                        var origin=view.TranslatePoint(default,bar) ?? throw new IOException("Detached Wayland preview");
                        var right=origin.X+view.Bounds.Width;
                        var bottom=origin.Y+view.Bounds.Height;
                        Check(origin.X>=0 && origin.Y>=ready.Bounds.Height && Math.Abs(right-bar.ClientSize.Width)<=2 &&
                            bottom<=bar.ClientSize.Height+1 && view.IsEffectivelyVisible && Mini()==null,
                            $"F06-06 Wayland {phase} right={right}/{bar.ClientSize.Width} bottom={bottom}/{bar.ClientSize.Height}");
                        var size=PixelSize.FromSize(view.Bounds.Size,1);
                        using var output=new RenderTargetBitmap(size,new Vector(96,96));
                        output.Render(view);
                        string path=Path.Combine(Root,"wayland-"+phase+".png");
                        output.Save(path,new PngBitmapEncoderOptions());
                        using var pixels=SKBitmap.Decode(path);
                        bool Line(int y,Func<SKColor,bool> test)=>Enumerable.Range(2,pixels.Width-4)
                            .Count(x=>test(pixels.GetPixel(x,y)))>pixels.Width/2;
                        bool blue=Line(0,p=>p.Blue>220 && p.Green>110 && p.Green<180 && p.Red<80);
                        var green=Enumerable.Range(0,pixels.Height).Where(y=>
                            Line(y,p=>p.Green>180 && p.Red<108 && p.Blue<165)).ToArray();
                        var top=2+(int)Math.Round((pixels.Height-4)*(double)session.Position/session.Length);
                        Check(blue && (matched ? green.Length>=2 && Math.Abs(green.Min()-top)<=2 &&
                            green.Max()>=pixels.Height-4 : green.Length==0) && !operation.IsCompleted && !contaminated,
                            $"F06-06 Wayland {phase} same-surface dock, blue={blue}, green={string.Join(",",green)}, top={top}");
                    }
                    if (edge)
                    {
                        Check(!dock.IsVisible,"F06-06 Wayland edge collapsed initially");
                        Invoke("toggleLongPreview");
                        await VerifyDock(true,"expanded");
                    }
                    else
                    {
                        await VerifyDock(true,"initial");
                        mode="mismatch";
                        Next();
                        await Wait(()=>reads==1 && Feedback()?.Contains("重新读取")==true,"Wayland mismatch");
                        await VerifyDock(false,"mismatch");
                        Invoke("toggleLongPreview");
                        await Wait(()=>ready.IsEnabled && !dock.IsVisible,"hide Wayland view");
                        Invoke("toggleLongPreview");
                        await VerifyDock(false,"toggled");
                    }
                    mode="ordinary";
                    start+=40;
                    Next();
                    await Wait(()=>session.Length==span+start,"Wayland acquisition");
                    await VerifyDock(true,"continued");
                    for (int scroll=1;scroll<=3;scroll++)
                    {
                        start+=40;
                        Next();
                        await Wait(()=>session.Length==span+start && session.Position==start,"preview follows scroll "+scroll);
                        await VerifyDock(true,"step-"+scroll);
                    }
                    KeyPress(Key.Escape);
                    using var dismissed=await operation.WaitAsync(token);
                    Check(!dock.IsVisible && dock.Child==null && !contaminated,
                        "F06-06 Wayland hides toolbar and preview before reading and releases preview on exit");
                }
                else if (edge)
                {
                    if (DesktopCapture.UsesPortal) throw new IOException("Overlapping dock requires a positioned desktop");
                    Check(Mini()==null,"F06-06 no dock forced over full selection initially");
                    Invoke("toggleLongPreview");
                    await Wait(()=>ready.IsEnabled && Mini()!=null,"expanded edge dock");
                    start=40;
                    Next();
                    await Wait(()=>bar.IsVisible && Mini()!=null && session.Length==span+40,"edge refresh");
                    Check(!contaminated && reads==1 && !operation.IsCompleted,
                        "F06-06 expanded overlay removed for acquisition and restored after new pixels");
                    KeyPress(Key.Escape);
                }
                else if (id is "pin-retry" or "pin-deliver")
                {
                    var button=await Prepare("pinLong");
                    if (id=="pin-retry")
                    {
                        scrollPinFixture=img=>throw new IOException(SameScrollPixels(img,expected)?"模拟贴出失败":"交付图像已改变");
                        Click(button);
                        await Returned(button,"pin failure");
                        Check(Feedback()=="模拟贴出失败" && pins.Count==0,"F06-14 failed pin creates no window");
                        scrollPinFixture=null;
                    }
                    var e=new KeyEventArgs { RoutedEvent=InputElement.KeyDownEvent, Key=Key.T,
                        KeyModifiers=OperatingSystem.IsMacOS()?KeyModifiers.Meta:KeyModifiers.Control };
                    bar.RaiseEvent(e);
                    using var result=await operation.WaitAsync(token);
                    var pin=pins.Single();
                    try
                    {
                        using var original=SKBitmap.Decode(pin.Png(true));
                        Check(e.Handled && pin.IsVisible && !bar.IsVisible && result==null && scrollController==null &&
                            SameScrollPixels(original,expected),"F06-14 retry Ctrl/Cmd+T delivers all pixels, closes the controller once");
                    }
                    finally { pin.ExitSession(false); }
                }
                else if (id=="save-return")
                {
                    var bad=Path.Combine(Root,"文件占位");
                    File.WriteAllText(bad,"retain");
                    new QuickOptions(bad,"unused.png",false,false).Store();
                    var quick=await Prepare("quickLong");
                    Click(quick);
                    Window? Error()=>app.Windows.FirstOrDefault(w=>w.IsVisible && w.Title=="快速保存失败");
                    await Wait(()=>Error()!=null,"quick error");
                    int before=reads;
                    await Task.Delay(280,token);
                    Check(reads==before && !ready.IsEnabled,"F06-14 suspended while quick-save error is open");
                    Click(Error()!.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string=="取消"));
                    await Returned(quick,"quick-save failure, cancel retry");
                    Check(File.ReadAllText(bad)=="retain","F06-14 quick failure never touches the blocked destination");
                    new QuickOptions(Root,"quick-state.png",false,false).Store();
                    var button=await Prepare("saveLong");
                    Click(button);
                    await Wait(()=>pinEditor is { IsVisible:true },"save editor");
                    var page=pinEditor!;
                    string occupied=Directory.CreateDirectory(Path.Combine(Root,"reserved.png")).FullName;
                    page.Folder.Text=Root;
                    page.Stem.Text="reserved";
                    page.Format.SelectedIndex=0;
                    await page.pendingPreview.WaitAsync(token);
                    await Wait(()=>page.Save.IsEnabled,"save retry ready");
                    page.Message.Text="";
                    Click(page.Save);
                    await Wait(()=>!page.savingImage && page.Save.IsEnabled && !string.IsNullOrEmpty(page.Message.Text),"write error");
                    Check(Directory.Exists(occupied) && page.IsVisible && !ready.IsEnabled && page.exportedPath==null &&
                        SameScrollPixels(page.source,expected),"F06-14 failed image write retains modal, exact pixels and destination");
                    Click(page.CancelExport);
                    await Returned(button,"failed image save dismissed");
                    await FinishAfterReturn();
                }
                else if (id=="actions-return")
                {
                    var pdfButton=await Prepare("splitPdf");
                    scrollFileFixture=_=>Path.Combine(Root,"invalid.txt");
                    Click(pdfButton);
                    await Returned(pdfButton,"rejected PDF extension");
                    Check(Feedback()?.Contains(".pdf")==true && !File.Exists(Path.Combine(Root,"invalid.txt")),
                        "F06-14 bad PDF path reported without writing");
                    var ocr=await Prepare("ocrLong");
                    scrollRecognitionFixture=(owner,pixels)=>throw new IOException(
                        owner==bar && SameScrollPixels(pixels,expected)?"模拟识字失败":"识字输入已改变");
                    Click(ocr);
                    await Returned(ocr,"OCR failure");
                    Check(Feedback()=="模拟识字失败","F06-14 recognition error shown in controller");
                    scrollRecognitionFixture=(_,_)=>Task.FromResult(false);
                    Click(ocr);
                    await Returned(ocr,"OCR cancelled");
                    Check(Feedback()?.Contains("取消")==true,"F06-14 cancelled recognition kept controls available");
                    await FinishAfterReturn();
                }
                else if (id is "output" or "copy-only")
                {
                    if (id=="output")
                    {
                        Invoke("splitPdf");
                        await Wait(()=>ready.IsEnabled && Feedback()?.Contains("取消")==true,"cancel PDF");
                        Click(Find<Button>("saveLong"));
                        await Wait(()=>pinEditor is { IsVisible:true },"save");
                        Click(pinEditor!.CancelExport);
                        await Wait(()=>ready.IsEnabled && pinEditor==null,"cancel image");
                        Check(!operation.IsCompleted && bar.IsVisible,"F06-14 dismissed PDF and image requests keep the controls");
                        bool recognized=false;
                        scrollRecognitionFixture=(owner,image)=>
                        {
                            recognized=owner==bar && SameScrollPixels(image,expected);
                            return Task.FromResult(true);
                        };
                        Invoke("ocrLong");
                        await Wait(()=>ready.IsEnabled && recognized,"recognition callback");
                        Check(!operation.IsCompleted && bar.IsVisible,"F06-14 recognition receives unscaled stitch and continues");
                    }
                    Invoke("copyLong");
                    await Wait(()=>operation.IsCompleted || ready.IsEnabled,"copy completion");
                    if (!operation.IsCompleted && copies==0) throw new IOException("Copy rejected: "+Feedback());
                    using var result=await operation.WaitAsync(token);
                    Check(copies==1 && !bar.IsVisible && result==null && scrollController==null,
                        "F06-14 one complete PNG to isolated receiver ends capture");
                }
                else
                {
                    bool quick=id=="quick";
                    Invoke(quick ? "quickLong" : "saveLong");
                    if (!quick)
                    {
                        await Wait(()=>pinEditor is { IsVisible:true },"save dialog");
                        var save=pinEditor!;
                        save.Folder.Text=Root;
                        save.Stem.Text="save-state";
                        save.Format.SelectedIndex=0;
                        await save.pendingPreview.WaitAsync(token);
                        Click(save.Save);
                    }
                    using var result=await operation.WaitAsync(token);
                    using var saved=SKBitmap.Decode(Path.Combine(Root,id+"-state.png"));
                    Check(result==null && scrollController==null && !bar.IsVisible && SameScrollPixels(saved,expected),
                        "F06-14 "+id+" retained stitched pixels, closes only after successful file output");
                }
                if (id is "preview" or "edge")
                {
                    using var dismissed=await operation.WaitAsync(token);
                }
                Step("toolbar operation returned");
                int stopped=reads;
                await Task.Delay(245,token);
                Check(!bar.IsVisible && Mini()==null && reads==stopped && source==null,id+" no frame reads or draft replacement after exit");
            }
            finally
            {
                if (pinEditor is { IsVisible:true }) pinEditor.Close();
                if (bar.IsVisible) bar.Close();
                if (!operation.IsCompleted) await stop.CancelAsync();
                scrollFileFixture=null;
                scrollRecognitionFixture=null;
                scrollPinFixture=null;
                testCaptureOutput=null;
                Step("disposed");
            }
        }
    }
}
#endif
