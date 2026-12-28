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
    internal async Task CheckMarkHandoff(IClassicDesktopStyleApplicationLifetime app)
    {
        if (Portable.Data!=Path.Combine(Root,"env","data") || canReactivate || tray!=null || IsVisible)
            throw new IOException("Only for detached capture handoff tests");
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(22));
        var token=stop.Token;
        async Task Until(Func<bool> test,string step)
        {
            for(int j=0;j<175 && !test();j++) await Task.Delay(20,token);
            if(!test()) throw new IOException(step+" "+Message.Text);
        }
        var baseColor=SKColors.AliceBlue;
        testCaptureTray=true;
        testCaptureSource=(_,cancel)=>{
            cancel.ThrowIfCancellationRequested();
            var blank=new SKBitmap(1200,800,SKColorType.Bgra8888,SKAlphaType.Premul);
            blank.Erase(baseColor);
            return Task.FromResult<SKBitmap?>(blank);
        };
        testCaptureOutput=_=>throw new IOException("Unexpected clipboard delivery");
        await LegacyReview.SaveLimit(Portable.Data,12);
        string history=Path.Combine(Portable.Data,"history");
        try
        {
            string[] cases=["layers","mask","pin"];
            var chosen=Environment.GetEnvironmentVariable("FLYPIN_HANDOFF")?.Split(',') ?? cases;
            if (chosen.Length==0 || chosen.Except(cases).Any()) throw new IOException("Unknown handoff route");
            foreach(string route in chosen)
            {
                bool mask=route=="mask", pin=route=="pin";
                var prior=source;
                if(pin) { Show(); workbenchNote!.Text="保留在工作台"; }
                else Hide();
                var archives=LegacyReview.Scan(history,token).Item1.Select(i=>i.Path).ToHashSet();
                var task=Capture(cancel:token);
                Window? Selector()=>app.Windows.FirstOrDefault(w=>w.Title=="选择截图区域" && w.IsVisible);
                await Until(()=>Selector()!=null || task.IsCompleted,route+" missing selection");
                if(task.IsCompleted) await task;
                var host=Selector() ?? throw new IOException("Closed selection");
                await Task.Delay(110,token);
                host.UpdateLayout();
                host.GetVisualDescendants().OfType<RegionPicker>().Single().SendMarkedSelection(mask,pin);
                await task.WaitAsync(token);
                Check(!host.IsVisible && pinEditor==null && !app.Windows.Any(w=>w.IsVisible && w.Title=="保存图片"),
                    route+" selection closes without export");
                if(pin)
                {
                    var pinned=pins.Single();
                    await Until(()=>pinned.IsVisible && pinned.Bounds.Width>0,"pin not shown");
                    await Task.Delay(100,token);
                    Check(!IsVisible && source==prior && workbenchNote!.Text=="保留在工作台","F01-28 pin preserves hidden draft");
                    await pinned.CheckHandedOffArrows(baseColor);
                    pinned.ExitSession(false);
                    continue;
                }
                var written=LegacyReview.Scan(history,token).Item1.Single(x=>!archives.Contains(x.Path));
                Check(IsVisible && source?.Width==480 && source.Height==240,route+" exact workbench crop");
                if(mask)
                {
                    await LoadReviewInWorkbench(written,token);
                    using var pixels=CurrentPixels() ?? throw new IOException("No mask pixels");
                    Check(uncropped==null && editorMarks.Length==0 && pixels.Width==480 && pixels.Height==240 &&
                        pixels.GetPixel(2,2).Alpha==0 && pixels.GetPixel(1,56).Alpha==0 &&
                        pixels.GetPixel(235,55).Alpha==255 && pixels.GetPixel(235,55)!=baseColor &&
                        pixels.GetPixel(235,120)==baseColor,"F02-24 reopened ellipse has transparent corners and flattened visible mark");
                    var (saved,marks,_)=written.WorkbenchData();
                    using var decoded=SKBitmap.Decode(saved.Baseline);
                    Check(decoded.GetPixel(1,56).Alpha==0 && marks.Length==0 &&
                        !Enumerable.Range(0,40).Any(x=>decoded.GetPixel(x,5).Alpha>0),
                        "F02-24 masked history contains no editable outside strip");
                    continue;
                }
                bool LayersValid(int dy,int dy2) => editorMarks.Length==2 && editorMarks.All(m=>m.Tool==PinTool.Arrow) &&
                    source!.GetPixel(236,55+dy)!=baseColor && source.GetPixel(236,155+dy2)!=baseColor &&
                    uncropped!.GetPixel(236,55+dy)==baseColor && uncropped.GetPixel(236,155+dy2)==baseColor;
                Check(LayersValid(0,0),"F02-22 two arrows remain addressable over clean source");
                async Task MoveArrow(int index,int offset)
                {
                    var model=ActiveBoard() ?? throw new IOException("Missing workbench model");
                    model.SelectMark(index);
                    if (!model.Nudge(0,offset)) throw new IOException("Cannot move arrow "+index);
                    await CommitBoardEdits(true);
                    await pendingPreview;
                }
                await MoveArrow(0,23);
                Check(LayersValid(23,0) && source!.GetPixel(236,55)==baseColor,
                    "F02-22 first stroke can move without changing second");
                await MoveArrow(1,20);
                Check(LayersValid(23,20) && source!.GetPixel(236,155)==baseColor,
                    "F02-22 second stroke independent of first");
                await LoadReviewInWorkbench(written,token);
                Check(LayersValid(0,0),"F02-24 reopen original history with clean source and two arrows");
                SaveEditorBaseline(null,new RoutedEventArgs());
                await Until(()=>!savingBaseline,"baseline save");
                Check(baselineStored,"F02-24 saved edited document as baseline "+Message.Text);
                await LoadReviewInWorkbench(LegacyReview.Inspect(LegacyReview.BaselinePath),token);
                await MoveArrow(1,-22);
                await baselineWrites;
                await LoadReviewInWorkbench(LegacyReview.Inspect(LegacyReview.BaselinePath),token);
                Check(LayersValid(0,-22) && source!.GetPixel(236,155)==baseColor,
                    "F02-24 reopened baseline retains changed second stroke only");
            }
        }
        finally
        {
            testCaptureSource=null;
            testCaptureTray=null;
            testCaptureOutput=null;
            pendingSelection?.Cancel();
            foreach(var pin in pins.ToArray()) pin.ExitSession(false);
        }
    }
}

internal sealed partial class RegionPicker
{
    internal void SendMarkedSelection(bool ellipse,bool pin)
    {
        if(ellipse) ResetShape(CaptureShapeMode.Ellipse);
        var root=this.GetPresentationSource()?.RootVisual ?? throw new IOException("missing picker root");
        var area=ContentRect();
        Point Map(int x,int y)=>this.TranslatePoint(new Point(area.X+x*area.Width/selectionSize.Width,
            area.Y+y*area.Height/selectionSize.Height),root)!.Value;
        using var pointer=new Pointer(684,PointerType.Mouse,true);
        void Drag(int x,int y,int right,int bottom)
        {
            RaiseEvent(new PointerPressedEventArgs(this,pointer,root,Map(x,y),1,
                new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),0,1));
            RaiseEvent(new PointerEventArgs(PointerMovedEvent,this,pointer,root,Map(right,bottom),2,
                new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.Other),0));
            RaiseEvent(new PointerReleasedEventArgs(this,pointer,root,Map(right,bottom),3,
                new(0,PointerUpdateKind.LeftButtonReleased),0,MouseButton.Left));
        }
        Drag(240,220,720,460);
        if(recalled!=new PixelRect(240,220,480,240) || (shape!=null)!=ellipse)
            throw new IOException("handoff region "+recalled+" shape="+shape?.Mode);
        toolButtons[RegionAction.Arrow].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        // Start inside the ellipse and pull past its left boundary. A press
        // outside the mask would correctly be handled as a selection change.
        if (ellipse) Drag(636,275,241,275);
        else Drag(272,275,676,275);
        Drag(676,375,272,375);
        if(ink?.Marks.Length!=2) throw new IOException($"Expected two arrow layers, got {ink?.Marks.Length} for {recalled} mask={ellipse} pin={pin}");
        toolButtons[pin?RegionAction.Pin:RegionAction.Edit].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
}

internal sealed partial class PinWindow
{
    internal async Task CheckHandedOffArrows(SKColor baseColor)
    {
        void KeyPress(Key key)=>RaiseEvent(new KeyEventArgs { RoutedEvent=KeyDownEvent, Key=key });
        var raw=Png(true);
        using var blank=SKBitmap.Decode(raw);
        Check(marks.Length==2 && marks.All(m=>m.Tool==PinTool.Arrow) && blank.GetPixel(236,55)==baseColor &&
            blank.GetPixel(236,155)==baseColor,"F04-02 pin receives two arrows separate from the screenshot");
        KeyPress(Key.Space);
        await Task.Delay(90);
        UpdateLayout();
        var host=(Grid)preview!.Parent!;
        var root=host.GetPresentationSource()?.RootVisual ?? throw new IOException("missing pin root");
        var area=PictureBounds();
        Point At(int y)=>host.TranslatePoint(new Point(area.X+area.Width/2,area.Y+area.Height*y/240),root)!.Value;
        using var pointer=new Pointer(685,PointerType.Mouse,true);
        host.RaiseEvent(new PointerPressedEventArgs(host,pointer,root,At(55),1,
            new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),0,1));
        host.RaiseEvent(new PointerEventArgs(PointerMovedEvent,host,pointer,root,At(80),2,
            new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.Other),0));
        host.RaiseEvent(new PointerReleasedEventArgs(host,pointer,root,At(80),3,
            new(0,PointerUpdateKind.LeftButtonReleased),0,MouseButton.Left));
        using var moved=SKBitmap.Decode(Png());
        Check(moved.GetPixel(236,80)!=baseColor && moved.GetPixel(236,155)!=baseColor &&
            moved.GetPixel(236,55)==baseColor && Math.Abs(marks[1].Points[0].Y-155)<.01,
            "F04-02 drag first arrow independently on pin");
        KeyPress(Key.H);
        Check(inkHidden && Png().SequenceEqual(raw) && marks.Length==2,"F04-02 H hides arrows leaving exact original");
        KeyPress(Key.H);
        Check(!inkHidden && Png(true).SequenceEqual(raw) && !Png().SequenceEqual(raw),"F04-02 second H restores marks only");
    }
}
