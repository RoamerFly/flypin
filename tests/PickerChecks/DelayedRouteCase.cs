#if CLASSIC_NATIVE
using System.Diagnostics;
using System.Globalization;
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
    internal async Task CheckDelayedRoute(IClassicDesktopStyleApplicationLifetime app)
    {
        var desktop=ProfileTestDesktop.RequireProfileDesktop();
        bool windows=OperatingSystem.IsWindows(), mac=OperatingSystem.IsMacOS(), portal=DesktopCapture.UsesPortal;
        if (desktop=="x11") RequirePinXvfb();
        if (portal!=(desktop=="wayland") || portal && !HasWaylandWindow ||
            desktop=="x11" && Environment.GetEnvironmentVariable(RecordProbeRoot)!=null ||
            app.MainWindow!=this || !workbench || IsVisible || canReactivate || capturing || tray!=null ||
            registered.Count!=0 || source!=null || testCaptureTray!=null || testCaptureSource!=null ||
            testCaptureOutput!=null || Portable.Data!=Path.Combine(Root,"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("New private workbench required");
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
            if (!windows)
            {
                if (!owner.IsVisible || TopLevel.GetTopLevel(button)!=owner)
                    throw new IOException("Detached command "+button.Name);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                return;
            }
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
        var screen=Screens.Primary ?? Screens.All.Single();
        var work=screen.WorkingArea.Width>0 ? screen.WorkingArea : screen.Bounds;
        testCaptureTray=true;
        foreach (string route in routes)
        {
            string data=Directory.CreateDirectory(Path.Combine(Root,route,"env","data")).FullName;
            Portable.Data=data;
            bool negative=route=="negative",direct=route=="direct";
            var plan=new CapturePlan(2,negative ? -461 : portal ? 123 : work.X+123,negative ? -157 : portal ? 137 : work.Y+137,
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
            var elapsed=new Stopwatch();
            long readAt=-1;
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
                // Mac origins are in desktop points; only origins scale. X11
                // uses native pixels. A portal grant has its own image origin.
                double factor=mac ? negative ? 2 : screen.Scaling : 1;
                var size=portal ? new PixelSize(980,620) :
                    new PixelSize((int)Math.Round(area.Width*factor),(int)Math.Round(area.Height*factor));
                int left=portal ? plan.X : (int)Math.Round((plan.X-area.X)*factor);
                int top=portal ? plan.Y : (int)Math.Round((plan.Y-area.Y)*factor);
                crop=new PixelRect(left,top,plan.Width,plan.Height);
                if (!new PixelRect(size).Contains(new PixelRect(left,top,plan.Width+1,plan.Height)))
                    throw new IOException("Unexpected capture area "+area);
                var frame=new SKBitmap(size.Width,size.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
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
                readAt=elapsed.ElapsedMilliseconds;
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
                    var near=saved with { Placement=1 };
                    if (portal)
                    {
                        var grant=new PixelSize(980,620);
                        bool rejected=false;
                        try { saved.Initial(area,grant,null,"portal"); }
                        catch (IOException) { rejected=true; }
                        Check(saved==plan && area==monitors[1] && rejected &&
                            near.Initial(area,grant,null,"portal")==new PixelRect(333,232,314,157) &&
                            frames==0 && copies==0 && source==existing,
                            "F01-32 synthetic portal grant 980x620 rejects negative global coordinates, centers on image without pointer");
                        continue;
                    }
                    using var image=Paint(area);
                    var frame=new PixelSize(image.Width,image.Height);
                    var local=saved.Initial(area,frame,null,ReviewAnchor.CurrentBackend);
                    if (saved!=plan || area!=monitors[0] || local!=(mac ? new PixelRect(1638,326,314,157) : new PixelRect(819,163,314,157)))
                        throw new IOException("Negative display offset "+area+" / "+local);
                    await UseSelection(image,area,local,null,false,null,
                        request:new DelayedCapture.Request(saved,true,true));
                    CheckPixels(0);
                    var clipped=near.Initial(area,frame,new PixelPoint(-1279,-319),ReviewAnchor.CurrentBackend);
                    Check(clipped==new PixelRect(0,0,314,157) && frames==0 && source==existing,
                        $"F01-32 simulated negative screen (-1280,-320), frame={frame}, legacy XML crop={local}, edge-clamped pointer preserves 314x157 pixels");
                    continue;
                }
                if (desktop=="x11" && route=="staged") Environment.SetEnvironmentVariable(RecordProbeRoot,Root);
                if (!windows && route=="cancel")
                {
                    var editing=DelayedCapture.Choose(this,token);
                    await Wait(()=>Visible("自定义截图") is { ClientSize.Width:>0 },"edit old setup");
                    var draftDialog=Visible("自定义截图")!;
                    var position=Field<ComboBox>(draftDialog,"capturePlacement");
                    var width=Field<TextBox>(draftDialog,"captureWidth");
                    var height=Field<TextBox>(draftDialog,"captureHeight");
                    var delay=Field<TextBox>(draftDialog,"captureDelay");
                    var copy=Field<Button>(draftDialog,"copyCustomCapture");
                    var ratio=Field<CheckBox>(draftDialog,"captureRatio");
                    position.SelectedIndex=0;
                    Check(!copy.IsEnabled && !ratio.IsEnabled && !width.IsEffectivelyEnabled &&
                        !Field<TextBox>(draftDialog,"captureX").IsEffectivelyEnabled,
                        "F01-32 free selection disables fixed size, coordinates, lock and direct copy");
                    Field<ComboBox>(draftDialog,"capturePresets").SelectedIndex=2;
                    Check(position.SelectedIndex==1 && width.Text=="640" && height.Text=="480" &&
                        (string?)position.SelectedItem==(portal ? "图像居中的指定尺寸" : "鼠标附近的指定尺寸") &&
                        copy.IsEnabled==!portal && ratio.IsEnabled,
                        $"F01-32 preset {position.SelectedItem}, direct enabled={copy.IsEnabled}");
                    await Click(draftDialog,Field<Button>(draftDialog,"swapDimensions"));
                    var more=Field<Button>(draftDialog,"captureDelayMore");
                    var less=Field<Button>(draftDialog,"captureDelayLess");
                    delay.Text="60";
                    await Click(draftDialog,more);
                    bool upper=delay.Text==60m.ToString("0.0");
                    delay.Text="0";
                    await Click(draftDialog,less);
                    bool lower=delay.Text==0m.ToString("0.0");
                    await Click(draftDialog,more);
                    Check(upper && lower && delay.Text==.1m.ToString("0.0") && width.Text=="480" && height.Text=="640",
                        "F01-32 swapped 480x640 and 0.0 to 60.0 second limits with 0.1 step");
                    delay.Text="0.15";
                    await Click(draftDialog,Field<Button>(draftDialog,"beginCustomCapture"));
                    Check(!editing.IsCompleted && draftDialog.GetVisualDescendants().OfType<TextBlock>()
                        .Any(b=>b.IsVisible && b.Text?.Contains("精确到 0.1 秒")==true),
                        "F01-32 excess delay precision stays in setup");
                    await Click(draftDialog,Field<Button>(draftDialog,"cancelCustomCapture"));
                    Check(await editing.WaitAsync(token)==null && !File.Exists(Path.Combine(data,"capture-setup.json")) &&
                        CapturePlan.Read(data)==plan && !IsVisible && frames==0 && copies==0,
                        "F01-32 cancelling setup leaves legacy parameters and hidden workbench unchanged");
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
                if (!windows && route=="staged") await Snap(setup,"delayed-setup");
                elapsed.Start();
                if (windows && route=="staged")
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
                    if (desktop=="x11")
                        await Wait(()=>clock.FrameSize is { } frame && frame.Height>clock.ClientSize.Height,"countdown decorations");
                    double units=MacPointer.DesktopScale(clock.RenderScaling);
                    var size=PixelSize.FromSize(clock.ClientSize,portal ? 1 : units);
                    PixelPoint? gap=null;
                    if (!portal)
                    {
                        var active=clock.Screens.ScreenFromWindow(clock) ?? throw new IOException("No countdown screen");
                        var outer=clock.FrameSize ?? throw new IOException("No countdown frame");
                        var bounds=active.WorkingArea.Width>0 ? active.WorkingArea : active.Bounds;
                        gap=new PixelPoint(bounds.Right-clock.Position.X-(int)Math.Round(outer.Width*units),
                            bounds.Bottom-clock.Position.Y-(int)Math.Round(outer.Height*units));
                    }
                    Check(!IsVisible && frames==0 && !pending.IsCompleted && size==new PixelSize(225,54) &&
                        clock.Topmost && !clock.ShowInTaskbar &&
                        (portal ? clock.WindowStartupLocation==WindowStartupLocation.CenterScreen : gap==new PixelPoint(18,18)),
                        $"F01-32 countdown at scale {clock.RenderScaling}, 1.0.1 client={size}, "+
                        (portal ? "compositor placement" : $"work-area margin={gap}, frame={clock.FrameSize}, position={clock.Position}"));
                    var label=clock.GetVisualDescendants().OfType<TextBlock>().Single(t=>t.Text?.EndsWith(" 秒后截图")==true);
                    var first=label.Text;
                    await Snap(clock,"delayed-countdown");
                    if (!windows) Check(first!=label.Text && frames==0,"F01-32 live countdown "+first+" -> "+label.Text);
                    await Click(clock,clock.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string=="取消"));
                    await pending.WaitAsync(token);
                    Check(frames==0 && copies==0 && !clock.IsVisible && !IsVisible && actions.Count==0 &&
                        !app.Windows.Any(w=>w.IsVisible && w.Opacity>0),
                        "F01-32 countdown cancel takes no frame and leaves the workbench draft hidden in tray mode");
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
                        if (windows)
                        {
                            RegionPicker.ReleasePost(window,0x100,0x27,0x014d0001);
                            RegionPicker.ReleasePost(window,0x101,0x27,unchecked((int)0xc14d0001));
                        }
                        else
                        {
                            InkUndoCase.KeyPress(window,Key.Down,mac ? KeyModifiers.Meta : KeyModifiers.Control);
                            picker.DelayedCopyButton(new PixelRect(crop.X-1,crop.Y,316,158),crop.Size);
                            InkUndoCase.KeyPress(window,Key.Down,KeyModifiers.Shift);
                            picker.DelayedCopyButton(crop);
                            InkUndoCase.KeyPress(window,Key.Right);
                        }
                        await Task.Delay(90,token);
                        var shifted=new PixelRect(crop.X+1,crop.Y,crop.Width,crop.Height);
                        await Click(window,picker.DelayedCopyButton(shifted));
                    }
                    await pending.WaitAsync(token);
                    CheckPixels(direct?0:1);
                    Check(frames==1 && !clockAtCapture && !IsVisible && pinEditor==null &&
                        (windows || readAt>=plan.Seconds*1000 && (direct ? actions.Count==0 : actions is [RegionAction.Copy])),
                        $"F01-32 {route} legacy XML, scale={scale}, read after {readAt} ms, one synthetic frame and 314x157 PNG "+
                        (direct?"direct copy without picker":windows ? "toolbar copy after HWND right-arrow nudge" :
                            "toolbar copy after 2:1 resize, restore and right-arrow nudge"));
                }
                Check(source==existing && workbenchNote.Text=="未保存草稿" && !capturing && CaptureDialog==null &&
                    File.Exists(Path.Combine(data,"capture-setup.json")) && CapturePlan.Read(data)==plan,
                    $"F01-32 {route} old coordinates, dimensions, lock and tenths persist; draft unchanged");
            }
            finally
            {
                if (desktop=="x11" && route=="staged") Environment.SetEnvironmentVariable(RecordProbeRoot,null);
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
    internal Button DelayedCopyButton(PixelRect expected,PixelSize? ratio=null)
    {
        if (anchor!=null || recalled!=expected || lockedRatio!=(ratio ?? expected.Size) || Child is not { IsEffectivelyVisible:true })
            throw new IOException($"Expected staged toolbar at {expected}, got {recalled}, lock={lockedRatio}");
        return toolButtons[RegionAction.Copy];
    }
}
#endif
