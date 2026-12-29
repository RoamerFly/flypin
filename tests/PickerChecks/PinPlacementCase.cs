#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckPinPlacement(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        if (app.MainWindow!=this || !workbench || IsVisible || canReactivate || capturing || tray!=null ||
            registered.Count!=0 || pins.Count!=0 || source!=null || testCaptureSource!=null ||
            testCaptureOutput!=null || Portable.Data!=Path.Combine(Root,"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Empty private workbench required");
        string[] all=["edge","drag","grip"];
        var routes=Environment.GetEnvironmentVariable("FLYPIN_PIN_PLACEMENT")?.Split(',') ?? all;
        if (routes.Except(all.Append("secondary")).Any() || routes.Distinct().Count()!=routes.Length ||
            routes.Contains("edge") && routes.Contains("secondary"))
            throw new ArgumentException("Use edge or secondary, drag, grip");
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var token=timeout.Token;
        int copies=0;
        testCaptureOutput=_=> { copies++; return Task.CompletedTask; };
        var previous=pinSession;
        pinSession=new PinSessionSettings(false,false);
        foreach (string route in routes)
        {
            try
            {
                if (route is "edge" or "secondary")
                {
                    var primary=Screens.Primary ?? Screens.All.First();
                    var second=Screens.All.FirstOrDefault(s=>s.Bounds!=primary.Bounds);
                    if (second==null && route=="secondary") throw new IOException("A physical secondary screen is required");
                    var monitor=second ?? primary;
                    var display=monitor.Bounds;
                    // Leave less than a glow's width on both sides. The image
                    // must stay on the selected pixels, even if the glow clips.
                    var box=new PixelRect(display.Right-308,display.Y+2,307,173);
                    PixelRect local=default;
                    int grabs=0;
                    using var pattern=new SKBitmap(box.Width,box.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
                    for (int y=0;y<box.Height;y++)
                        for (int x=0;x<box.Width;x++)
                            pattern.SetPixel(x,y,new SKColor((byte)(x%251),(byte)y,(byte)((x+3*y)%253)));
                    testCaptureSource=(area,cancel)=>
                    {
                        cancel.ThrowIfCancellationRequested();
                        if (++grabs!=1 || area.Intersect(box)!=box) throw new IOException("Missing monitor "+area);
                        local=new PixelRect(box.X-area.X,box.Y-area.Y,box.Width,box.Height);
                        var frame=new SKBitmap(area.Width,area.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
                        using var canvas=new SKCanvas(frame);
                        canvas.Clear(SKColors.SlateGray);
                        canvas.DrawBitmap(pattern,local.X,local.Y);
                        return Task.FromResult<SKBitmap?>(frame);
                    };
                    var done=Capture(cancel:token);
                    Window? Selector()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="选择截图区域");
                    await InkUndoCase.Until(()=>Selector() is { ClientSize.Width:>300 } || done.IsCompleted,
                        "edge picker",token);
                    if (done.IsCompleted) await done;
                    var window=Selector() ?? throw new IOException("Missing selector");
                    await Task.Delay(140,token);
                    var picker=window.GetVisualDescendants().OfType<RegionPicker>().Single();
                    var origin=window.PointToScreen(default);
                    int PointAt(int x,int y)=>(x-origin.X)|((y-origin.Y)<<16);
                    int start=PointAt(box.X,box.Bottom),end=PointAt(box.Right,box.Y);
                    foreach (var (message,key,point) in new[] { (0x200u,0,start),(0x201u,1,start),
                        (0x200u,1,end),(0x202u,0,end) })
                    {
                        RegionPicker.ReleasePost(window,message,key,point);
                        await Task.Delay(75,token);
                    }
                    picker.PinAtEdge(local);
                    await done.WaitAsync(token);
                    var pin=pins.Single();
                    await InkUndoCase.Until(()=>pin.IsVisible && pin.ClientSize.Width>0,"edge pin",token);
                    await Task.Delay(120,token);
                    var picture=pin.PlacementArea();
                    Check(pin.Topmost && pin.IsVisible && picture==box && pin.Owner==null && !window.IsVisible &&
                        pinEditor==null && source==null && !IsVisible && grabs==1 && copies==0 &&
                        app.Windows.Where(w=>w.IsVisible && w.Opacity>0).SequenceEqual([pin]),
                        $"F04-01 {(second==null?"primary only":"secondary")} count={Screens.All.Count} monitor={display} "+
                        $"scale={pin.RenderScaling} selected={box} actual={picture} topmost without save or workbench");
                    using var actual=SKBitmap.Decode(pin.Png()) ?? throw new IOException("No image in pin");
                    if (actual.Width!=box.Width || actual.Height!=box.Height) throw new IOException("Scaled source");
                    for (int y=0;y<box.Height;y++)
                        for (int x=0;x<box.Width;x++)
                            if (actual.GetPixel(x,y)!=pattern.GetPixel(x,y))
                                throw new IOException($"Wrong pinned pixel {x},{y}");
                    Check(true,$"F04-01 HWND edge drag and routed Ctrl+T preserve all {box.Width*box.Height} pixels");
                }
                else
                {
                    var work=(Screens.Primary ?? Screens.All.First()).WorkingArea;
                    var at=new PixelRect(work.X+work.Width/2-100,work.Y+work.Height/2-60,200,120);
                    using var sourceImage=new SKBitmap(at.Width,at.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
                    sourceImage.Erase(SKColors.CornflowerBlue);
                    PinSelection(sourceImage,at,[],null);
                    var pin=pins.Single();
                    await InkUndoCase.Until(()=>pin.IsVisible && pin.ClientSize.Width>0,"show "+route,token);
                    await Task.Delay(110,token);
                    var handle=RegionPicker.ReleaseHandle(pin);
                    CaptureFocus.SetActiveWindow(handle);
                    CaptureFocus.SetFocus(handle);
                    pin.Focus();
                    await InkUndoCase.Until(()=>CaptureFocus.GetFocus()==handle && pin.IsActive,"private pin focus",token);
                    await pin.CheckPlacementGesture(route,at,token);
                }
            }
            finally
            {
                pendingSelection?.Cancel();
                foreach (var pin in pins.ToArray()) pin.ExitSession(false);
            }
        }
        pinSession=previous;
        testCaptureOutput=null;
        testCaptureSource=null;
    }
}

internal sealed partial class RegionPicker
{
    internal void PinAtEdge(PixelRect expected)
    {
        if (recalled!=expected || !toolButtons[RegionAction.Pin].IsEffectivelyVisible)
            throw new IOException($"Expected selected area {expected}, actual {recalled}");
        // A posted WM_KEYDOWN does not set Win32's Ctrl state. Keep the
        // chord inside the picker without changing the system keyboard.
        var chord=new KeyEventArgs { RoutedEvent=KeyDownEvent,Key=Key.T,KeyModifiers=KeyModifiers.Control };
        RaiseEvent(chord);
        if (!chord.Handled) throw new IOException("Ctrl+T was not handled by the picker");
    }
}

internal sealed partial class PinWindow
{
    internal PixelRect PlacementArea()
    {
        UpdateLayout();
        var image=picture ?? throw new IOException("No image");
        return new PixelRect(image.PointToScreen(default),PixelSize.FromSize(image.Bounds.Size,RenderScaling));
    }

    internal async Task CheckPlacementGesture(string route,PixelRect at,CancellationToken token)
    {
        if (PlacementArea()!=at || TestMoveRequest!=null || locked)
            throw new IOException($"Invalid initial image {PlacementArea()} expected {at}");
        var view=(Border)Content!;
        async Task Mouse(uint message,int state,int x,int y)
        {
            var origin=this.PointToScreen(default);
            RegionPicker.ReleasePost(this,message,state,((x-origin.X)&0xffff)|((y-origin.Y)<<16));
            await Task.Delay(70,token);
        }
        async Task KeyStroke(int key,int scan)
        {
            RegionPicker.ReleasePost(this,0x100,key,scan<<16|1);
            RegionPicker.ReleasePost(this,0x101,key,unchecked((int)0xc0000001)|(scan<<16));
            await Task.Delay(70,token);
        }
        bool drag=route=="drag";
        int x=at.X+(drag?100:2),y=at.Y+(drag?60:118);
        await Mouse(0x200,0,x,y);
        await Mouse(0x201,1,x,y);
        var held=resizing?.Pointer ?? throw new IOException(route+" did not capture the pointer");
        if (held.Captured!=view) throw new IOException("Lost "+route+" capture");
        if (drag)
        {
            await Mouse(0x200,1,x+47,y-23);
            var first=PlacementArea();
            await Mouse(0x200,1,x-14,y+35);
            await Mouse(0x202,0,x-14,y+35);
            await Mouse(0x200,0,x,y);
            var final=PlacementArea();
            Check(first==new PixelRect(at.X+47,at.Y-23,200,120) && final==new PixelRect(at.X-14,at.Y+35,200,120) &&
                held.Captured==null && resizing==null && Topmost && IsVisible,
                $"F04-07 HWND centre drag follows two physical positions {at} -> {first} -> {final}, release stops");
            return;
        }
        // Pin.cs:563-586 projects (-31,+15) on (-200,+120). The anchored
        // top-right corner must stay fixed after rounding to 229 x 138.
        await Mouse(0x200,1,x-31,y+15);
        await Mouse(0x202,0,x-31,y+15);
        var result=new PixelRect(at.X-29,at.Y,229,138);
        Check(PlacementArea()==result && held.Captured==null && resizing==null,
            $"F04-07 bottom-left HWND grip anchors top-right at scale {RenderScaling} expected={result} actual={PlacementArea()}");
        var current=result;
        foreach (var (key,scan,dx,dy) in new[] { (0x27,0x14d,1,0),(0x28,0x150,0,1),(0x25,0x14b,-1,0),(0x26,0x148,0,-1) })
        {
            await KeyStroke(key,scan);
            current=new PixelRect(current.X+dx,current.Y+dy,current.Width,current.Height);
            if (PlacementArea()!=current) throw new IOException($"Arrow {key} expected {current} actual {PlacementArea()}");
        }
        Check(current==result,"F04-07 all four private HWND arrow keys adjust exactly one physical pixel after zoom");
        await KeyStroke(0x4c,0x26);
        if (!locked) throw new IOException("L did not lock pin");
        await KeyStroke(0x27,0x14d);
        foreach (var (px,py) in new[] { (result.X+2,result.Bottom-2),(result.X+96,result.Y+45) })
        {
            await Mouse(0x200,0,px,py);
            await Mouse(0x201,1,px,py);
            await Mouse(0x200,1,px+18,py-11);
            await Mouse(0x202,0,px+18,py-11);
            if (PlacementArea()!=result) throw new IOException("Locked image moved or resized");
        }
        Check(IsVisible && locked && resizing==null && PlacementArea()==result,
            "F04-07 L prevents HWND nudge, corner resize and centre drag");
    }
}
#endif
