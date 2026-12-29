#if CLASSIC_NATIVE
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckDelayedRoute(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        if (app.MainWindow!=this || !workbench || IsVisible || canReactivate || capturing || tray!=null ||
            registered.Count!=0 || source!=null || testCaptureTray!=null || testCaptureSource!=null ||
            testCaptureOutput!=null || Portable.Data!=Path.Combine(Root,"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("New private Windows workbench required");
        string[] all=["cancel","direct","staged","negative"];
        var routes=Environment.GetEnvironmentVariable("FLYPIN_DELAYED_ROUTE")?.Split(',') ?? all;
        if (routes.Except(all).Any() || routes.Distinct().Count()!=routes.Length)
            throw new ArgumentException("Expected cancel,direct,staged,negative");
        string original=Portable.Data;
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(29));
        var token=deadline.Token;
        Window? Visible(string title)=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title==title);
        Task Wait(Func<bool> ready,string message)=>InkUndoCase.Until(ready,message,token);
        static T Field<T>(Window owner,string name) where T:Control=>
            owner.GetVisualDescendants().OfType<T>().Single(c=>c.Name==name);
        async Task Click(Window owner,Button button)
        {
            await Wait(()=>button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Bounds.Width>0,
                "visible "+button.Name);
            var at=button.PointToScreen(new Point(button.Bounds.Width/2,button.Bounds.Height/2));
            var origin=owner.PointToScreen(default);
            int point=(at.X-origin.X)|((at.Y-origin.Y)<<16);
            RegionPicker.ReleasePost(owner,0x200,0,point);
            await Task.Delay(55,token);
            RegionPicker.ReleasePost(owner,0x201,1,point);
            RegionPicker.ReleasePost(owner,0x202,0,point);
        }
        var draft=new SKBitmap(94,63);
        draft.Erase(SKColors.Teal);
        SetSource(draft);
        workbenchNote!.Text="未保存草稿";
        var existing=source;
        var work=(Screens.Primary ?? Screens.All.First()).WorkingArea;
        testCaptureTray=true;
        foreach (string route in routes)
        {
            string data=Directory.CreateDirectory(Path.Combine(Root,route,"env","data")).FullName;
            Portable.Data=data;
            bool negative=route=="negative",direct=route=="direct";
            var plan=new CapturePlan(2,negative ? -461 : work.X+123,negative ? -157 : work.Y+137,
                314,157,true,route=="cancel" ? 8.6m : route=="staged" ? 0m : .3m);
            // A real old settings.xml contains CaptureSetup, not capture-setup.json.
            File.WriteAllText(Path.Combine(data,"settings.xml"),
                $"<Preferences><Delay>5</Delay><CaptureSetup><Placement>2</Placement><X>{plan.X}</X><Y>{plan.Y}</Y>"+
                $"<Width>{plan.Width}</Width><Height>{plan.Height}</Height><LockRatio>true</LockRatio>"+
                $"<DelaySeconds>{plan.Seconds.ToString(CultureInfo.InvariantCulture)}</DelaySeconds></CaptureSetup></Preferences>");
            int frames=0,copies=0;
            byte[]? output=null;
            PixelRect crop=default;
            bool clockAtCapture=false,selectorAtCopy=false;
            testCaptureOutput=bytes=>
            {
                copies++;
                output=bytes;
                selectorAtCopy=Visible("选择截图区域")!=null;
                return Task.CompletedTask;
            };
            static SKColor Pixel(int x,int y)=>new((byte)(x%251),(byte)(y%223),(byte)((x+3*y)%253));
            SKBitmap Paint(PixelRect area)
            {
                crop=new PixelRect(plan.X-area.X,plan.Y-area.Y,plan.Width,plan.Height);
                if (!area.Contains(new PixelRect(plan.X,plan.Y,plan.Width+1,plan.Height)))
                    throw new IOException("Unexpected capture area "+area);
                var frame=new SKBitmap(area.Width,area.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
                frame.Erase(SKColors.MediumPurple);
                for (int y=0;y<crop.Height;y++)
                    for (int x=0;x<=crop.Width;x++)
                        frame.SetPixel(crop.X+x,crop.Y+y,Pixel(x,y));
                return frame;
            }
            void CheckPixels(int offset)
            {
                using var image=SKBitmap.Decode(output ?? throw new IOException("No in-memory copy"));
                if (copies!=1 || image.Width!=plan.Width || image.Height!=plan.Height || selectorAtCopy)
                    throw new IOException("Wrong output count, dimensions or selector lifetime");
                for (int y=0;y<plan.Height;y++)
                    for (int x=0;x<plan.Width;x++)
                        if (image.GetPixel(x,y)!=Pixel(x+offset,y)) throw new IOException($"Mismatch {x},{y} on {route}");
            }
            testCaptureSource=(area,cancel)=>
            {
                cancel.ThrowIfCancellationRequested();
                if (++frames!=1 || route is "cancel" or "negative") throw new IOException("Unexpected frame");
                clockAtCapture=Visible("延时截图")!=null;
                return Task.FromResult<SKBitmap?>(Paint(area));
            };
            try
            {
                if (negative)
                {
                    // The private desktop may have a single display. Keep this
                    // explicit geometry separate from actual monitor evidence.
                    var saved=CapturePlan.Read(data);
                    PixelRect[] monitors=[new(-1280,-320,1280,720),new(0,0,1920,1080)];
                    var area=saved.Source(monitors,1,ReviewAnchor.CurrentBackend);
                    using var image=Paint(area);
                    var local=saved.Initial(area,area.Size,null,ReviewAnchor.CurrentBackend);
                    if (saved!=plan || area!=monitors[0] || local!=new PixelRect(819,163,314,157))
                        throw new IOException("Negative display offset "+area+" / "+local);
                    await UseSelection(image,area,local,null,false,null,
                        request:new DelayedCapture.Request(saved,true,true));
                    CheckPixels(0);
                    var near=saved with { Placement=1 };
                    var clipped=near.Initial(area,area.Size,new PixelPoint(-1279,-319),ReviewAnchor.CurrentBackend);
                    Check(clipped==new PixelRect(0,0,314,157) && frames==0,
                        "F01-32 simulated negative screen (-1280,-320), old signed XML coordinates and edge-clamped pointer preserve 314x157 pixels");
                    continue;
                }
                if (route=="cancel") Show();
                var actions=new List<RegionAction>();
                var pending=Capture(delayed:true,cancel:token,completed:actions.Add);
                await Wait(()=>Visible("自定义截图") is { ClientSize.Width:>0 } || pending.IsCompleted,route+" setup");
                if (pending.IsCompleted) await pending;
                var setup=Visible("自定义截图") ?? throw new IOException("No custom setup");
                double scale=setup.RenderScaling;
                if (Field<ComboBox>(setup,"capturePlacement").SelectedIndex!=2 ||
                    Field<TextBox>(setup,"captureX").Text!=plan.X.ToString(CultureInfo.InvariantCulture) ||
                    Field<TextBox>(setup,"captureY").Text!=plan.Y.ToString(CultureInfo.InvariantCulture) ||
                    Field<TextBox>(setup,"captureWidth").Text!="314" || Field<TextBox>(setup,"captureHeight").Text!="157" ||
                    Field<CheckBox>(setup,"captureRatio").IsChecked!=true ||
                    Field<TextBox>(setup,"captureDelay").Text!=plan.Seconds.ToString("0.0",CultureInfo.CurrentCulture))
                    throw new IOException("Legacy setup not restored");
                if (route=="staged")
                {
                    // The setup owner in this route is a transparent anchor.
                    // Wait for the modal's focus and post-layout coordinates,
                    // then observe its real button state between down and up.
                    var start=Field<Button>(setup,"beginCustomCapture");
                    var hwnd=RegionPicker.ReleaseHandle(setup);
                    CaptureFocus.SetActiveWindow(hwnd);
                    CaptureFocus.SetFocus(hwnd);
                    await Wait(()=>setup.IsActive && CaptureFocus.GetFocus()==hwnd &&
                        start.IsEffectivelyEnabled && start.IsEffectivelyVisible &&
                        start.Bounds.Width>0 && start.Bounds.Height>0,"staged setup activation");
                    await Task.Delay(160,token);
                    setup.UpdateLayout();
                    var centre=start.PointToScreen(new Point(start.Bounds.Width/2,start.Bounds.Height/2));
                    var origin=setup.PointToScreen(default);
                    int point=(centre.X-origin.X)|((centre.Y-origin.Y)<<16);
                    int clicks=0;
                    start.Click+=(_,_)=>clicks++;
                    RegionPicker.ReleasePost(setup,0x200,0,point);
                    await Task.Delay(70,token);
                    RegionPicker.ReleasePost(setup,0x201,1,point);
                    await Wait(()=>start.IsPressed,
                        $"staged press: client={setup.ClientSize}, origin={origin}, button={centre}, dpi={scale}");
                    RegionPicker.ReleasePost(setup,0x202,0,point);
                    await Wait(()=>clicks>0,"staged click on 开始截图");
                    if (setup.IsVisible || clicks!=1)
                        throw new IOException($"Setup clicks={clicks}: "+string.Join(" / ",setup.GetVisualDescendants()
                            .OfType<TextBlock>().Where(t=>t.IsEffectivelyVisible).Select(t=>t.Text)));
                }
                else await Click(setup,Field<Button>(setup,direct ? "copyCustomCapture" : "beginCustomCapture"));
                if (route=="cancel")
                {
                    await Wait(()=>Visible("延时截图") is { ClientSize.Height:>0 },"countdown");
                    var clock=Visible("延时截图")!;
                    await Task.Delay(170,token);
                    var screen=clock.Screens.ScreenFromWindow(clock) ?? throw new IOException("No countdown screen");
                    var outer=clock.FrameSize ?? throw new IOException("No countdown frame");
                    var size=PixelSize.FromSize(clock.ClientSize,clock.RenderScaling);
                    var gap=new PixelPoint(screen.WorkingArea.Right-clock.Position.X-(int)Math.Round(outer.Width*clock.RenderScaling),
                        screen.WorkingArea.Bottom-clock.Position.Y-(int)Math.Round(outer.Height*clock.RenderScaling));
                    Check(!IsVisible && frames==0 && !pending.IsCompleted && size==new PixelSize(225,54) &&
                        gap==new PixelPoint(18,18),
                        $"F01-32 countdown at scale {clock.RenderScaling}, 1.0.1 client={size}, work-area margin={gap}");
                    await Snap(clock,"delayed-countdown");
                    await Click(clock,clock.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string=="取消"));
                    await pending.WaitAsync(token);
                    Check(frames==0 && copies==0 && !clock.IsVisible && !IsVisible && actions.Count==0 &&
                        !app.Windows.Any(w=>w.IsVisible && w.Opacity>0),
                        "F01-32 HWND countdown cancel takes no frame and leaves the workbench draft hidden in tray mode");
                }
                else
                {
                    if (direct)
                    {
                        await Wait(()=>Visible("延时截图")!=null || pending.IsCompleted,"direct countdown");
                        if (Visible("延时截图")==null) throw new IOException("Missing direct countdown");
                        while (!pending.IsCompleted)
                        {
                            if (Visible("选择截图区域")!=null) throw new IOException("Direct mode opened the picker");
                            await Task.Delay(15,token);
                        }
                    }
                    else
                    {
                        try
                        {
                            await Wait(()=>Visible("选择截图区域") is { ClientSize.Width:>300 } ||
                                pending.IsCompleted,"staged picker");
                        }
                        catch (IOException error)
                        {
                            throw new IOException($"staged after start: frames={frames} copies={copies} "+
                                $"saved={File.Exists(Path.Combine(data,"capture-setup.json"))} status={Message.Text} windows="+
                                string.Join(",",app.Windows.Where(w=>w.IsVisible).Select(w=>w.Title)),error);
                        }
                        if (pending.IsCompleted) await pending;
                        var window=Visible("选择截图区域") ?? throw new IOException("No staged picker");
                        await Task.Delay(155,token);
                        var picker=window.GetVisualDescendants().OfType<RegionPicker>().Single();
                        picker.DelayedCopyButton(crop);
                        if (copies!=0 || frames!=1 || pinEditor!=null) throw new IOException("Staged mode delivered early");
                        RegionPicker.ReleasePost(window,0x100,0x27,0x014d0001);
                        RegionPicker.ReleasePost(window,0x101,0x27,unchecked((int)0xc14d0001));
                        await Task.Delay(90,token);
                        var shifted=new PixelRect(crop.X+1,crop.Y,crop.Width,crop.Height);
                        await Click(window,picker.DelayedCopyButton(shifted));
                    }
                    await pending.WaitAsync(token);
                    CheckPixels(direct?0:1);
                    Check(frames==1 && !clockAtCapture && !IsVisible && pinEditor==null,
                        $"F01-32 {route} legacy XML, scale={scale}, one frame and one 314x157 pixel-accurate "+
                        (direct?"direct copy without picker":"toolbar copy after HWND right-arrow nudge"));
                }
                Check(source==existing && workbenchNote.Text=="未保存草稿" && !capturing && CaptureDialog==null &&
                    File.Exists(Path.Combine(data,"capture-setup.json")) && CapturePlan.Read(data)==plan,
                    $"F01-32 {route} old coordinates, dimensions, lock and tenths persist; draft unchanged");
            }
            finally
            {
                pendingSelection?.Cancel();
                Visible("延时截图")?.Close();
                Visible("自定义截图")?.Close();
            }
        }
        Portable.Data=original;
        testCaptureOutput=null;
        testCaptureSource=null;
        testCaptureTray=null;
    }
}

internal sealed partial class RegionPicker
{
    internal Button DelayedCopyButton(PixelRect expected)
    {
        if (anchor!=null || recalled!=expected || lockedRatio!=expected.Size || Child is not { IsEffectivelyVisible:true })
            throw new IOException($"Expected staged toolbar at {expected}, got {recalled}, lock={lockedRatio}");
        return toolButtons[RegionAction.Copy];
    }
}
#endif
