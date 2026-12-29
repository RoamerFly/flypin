#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

// F01-04. Exercise the ordinary local F1 route from the workbench. No global
// binding, input desktop, clipboard, screen pixels or system pointer required.
public partial class SaveWindow
{
    internal async Task CheckWindowsRelease(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        if (Portable.Data != Path.Combine(Root,"env","data") || canReactivate || tray != null ||
            registered.Count != 0 || capturing || source != null || testCaptureSource != null)
            throw new IOException("Detached empty workbench required");
        string[] choices = ["fresh","legacy","candidate"];
        var routes = Environment.GetEnvironmentVariable("FLYPIN_WINDOWS_RELEASE")?.Split(',',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? choices;
        if (routes.Length == 0 || routes.Except(choices).Any() || routes.Distinct().Count() != routes.Length)
            throw new IOException("Expected fresh,legacy,candidate");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(29));
        var token = stop.Token;
        async Task Await(Func<bool> ready,string reason)
        {
            for (int i=0;i<200 && !ready();i++) await Task.Delay(20,token);
            if (!ready()) throw new IOException(reason+" capture="+capturing+" status="+Message.Text+
                " active="+CaptureFocus.GetActiveWindow()+" focus="+CaptureFocus.GetFocus()+
                " control="+FocusManager?.GetFocusedElement()?.GetType().Name+
                " windows="+string.Join(",",app.Windows.Where(w=>w.IsVisible).Select(w=>w.Title)));
        }
        string original = Portable.Data;
        var binder = bindShortcut;
        bool finished=false;
        int attempts=0, copies=0;
        testCaptureTray=true;
        testCaptureOutput=_=> { copies++; return Task.CompletedTask; };
        bindShortcut=(_,_,_)=> { attempts++; throw new IOException("Global binding forbidden"); };
        try
        {
            foreach (string route in routes)
            {
                string profile = Directory.CreateDirectory(Path.Combine(Root,route,"env","data")).FullName;
                Portable.Data=profile;
                if (route=="legacy")
                    File.WriteAllText(Path.Combine(profile,"settings.xml"),
                        "<Preferences><CaptureKey>F1</CaptureKey><CaptureTextButtons>true</CaptureTextButtons>"+
                        "<CaptureToolbarLayout>actionPin,ink-arrow,actionAsk:menu</CaptureToolbarLayout></Preferences>");
                if (route=="candidate")
                {
                    string[] old = ["Copy","Pin","Ocr","Translate","Ask","Annotate","QuickSave","Edit",
                        "Scroll","ScrollHorizontal","Record"];
                    File.WriteAllText(Path.Combine(profile,RegionToolbarSettings.FileName),
                        System.Text.Json.JsonSerializer.Serialize(new { TextButtons=false,
                            Items=old.Select(a=>new { Action=a,
                                Place=a is "Scroll" or "ScrollHorizontal" or "Record" ? "More" : "Bar" }) }));
                }
                string[] Files() => Directory.EnumerateFiles(profile,"*",SearchOption.AllDirectories)
                    .Order(StringComparer.Ordinal).Select(p=>p+"|"+Convert.ToBase64String(File.ReadAllBytes(p))).ToArray();
                var before=Files();
                int frames=0;
                PixelRect area=default;
                testCaptureSource=(display,cancel)=>
                {
                    cancel.ThrowIfCancellationRequested();
                    if (++frames!=1) throw new IOException("Unexpected recapture");
                    area=display;
                    var frame=new SKBitmap(area.Width,area.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
                    using var canvas=new SKCanvas(frame);
                    using var paint=new SKPaint { IsAntialias=false };
                    for (int y=0;y<area.Height;y+=31)
                        for (int x=0;x<area.Width;x+=29)
                        {
                            paint.Color=Tile(x,y);
                            canvas.DrawRect(x,y,29,31,paint);
                        }
                    return Task.FromResult<SKBitmap?>(frame);
                };
                static SKColor Tile(int x,int y)=>new((byte)(44+x/29%170),(byte)(84+y/31%130),176);
                ReadShortcutProfile();
                Show();
                // An empty workbench deliberately hides and disables the memo.
                var field=workbenchHero.Children.OfType<Button>().First();
                await Await(()=>field.Bounds.Width>0 && field.IsEffectivelyVisible,route+" workbench welcome");
                var handle=RegionPicker.ReleaseHandle(this);
                CaptureFocus.SetActiveWindow(handle);
                CaptureFocus.SetFocus(handle);
                field.Focus();
                await Await(()=>CaptureFocus.GetActiveWindow()==handle && CaptureFocus.GetFocus()==handle &&
                    IsActive && field.IsFocused,route+" workbench focus hwnd="+handle);
                RegionPicker.ReleasePost(this,0x100,0x70,0x003b0001);
                RegionPicker.ReleasePost(this,0x101,0x70,unchecked((int)0xc03b0001));
                Window? Picker()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="选择截图区域");
                await Await(()=>Picker() is { ClientSize.Width:>300, ClientSize.Height:>220 },route+" F1 picker");
                var window=Picker()!;
                await Task.Delay(180,token);
                var picker=window.GetVisualDescendants().OfType<RegionPicker>().Single();
                var (box,save)=await picker.CheckReleaseDrag(window,area,route,token);
                Check(capturing && !IsVisible && source==null && pinEditor==null && frames==1 &&
                    copies==0 && attempts==0 && registered.Count==0 && before.SequenceEqual(Files()) &&
                    app.Windows.Where(w=>w.IsVisible && w.Opacity>0).SequenceEqual([window]),
                    $"F01-04 {route} F1 release retains only the picker, no file, copy, editor or global binding");
                var at=save.PointToScreen(new Point(save.Bounds.Width/2,save.Bounds.Height/2));
                var origin=window.PointToScreen(default);
                int point=(at.X-origin.X) | ((at.Y-origin.Y)<<16);
                RegionPicker.ReleasePost(window,0x200,0,point);
                await Task.Delay(70,token);
                RegionPicker.ReleasePost(window,0x201,1,point);
                RegionPicker.ReleasePost(window,0x202,0,point);
                await Await(()=>pinEditor is { IsVisible:true } && !window.IsVisible,route+" click 保存");
                var editor=pinEditor!;
                Check(editor.classicImageSave && editor.Title=="保存图片" && !IsVisible && source==null &&
                    editor.source is { } image && image.Width==box.Width && image.Height==box.Height &&
                    image.GetPixel(0,0)==Tile(box.X,box.Y) &&
                    image.GetPixel(box.Width-1,box.Height-1)==Tile(box.Right-1,box.Bottom-1) &&
                    copies==0 && frames==1 && attempts==0,
                    $"F01-04 {route} one native 保存 click opens the selected pixels in the save window");
                editor.Close();
                await Await(()=>pinEditor==null && !capturing,route+" close save");
            }
            finished=true;
        }
        finally
        {
            pendingSelection?.Cancel();
            pinEditor?.Close();
            if (IsVisible) Hide();
            // Keep the in-memory substitutes installed on any failed route,
            // even if delayed input messages are still queued at shutdown.
            if (finished)
            {
                Portable.Data=original;
                bindShortcut=binder;
                testCaptureTray=null;
                testCaptureOutput=null;
                testCaptureSource=null;
            }
        }
    }
}

internal sealed partial class RegionPicker
{
    internal static nint ReleaseHandle(Window window) =>
        window.IsVisible && window.TryGetPlatformHandle() is { HandleDescriptor:"HWND", Handle:var h } && h!=0 ?
        h : throw new IOException("Missing private HWND");

    internal static void ReleasePost(Window window,uint message,int key,int param)
    {
        if (!PostToTestWindow(ReleaseHandle(window),message,key,param))
            throw new IOException("Posting to test HWND failed");
    }

    internal async Task<(PixelRect,Button)> CheckReleaseDrag(Window window,PixelRect area,string route,
        CancellationToken token)
    {
        window.UpdateLayout();
        var handle=ReleaseHandle(window);
        var origin=window.PointToScreen(default);
        var content=ContentRect();
        int PointAt(double x,double y)=>(int)Math.Round((content.X+x*content.Width)*window.RenderScaling) |
            ((int)Math.Round((content.Y+y*content.Height)*window.RenderScaling)<<16);
        int start=PointAt(.15,.20), end=PointAt(.72,.57);
        foreach (var (message,key,point) in new[] { (0x200u,0,start),(0x201u,1,start),(0x200u,1,end),(0x202u,0,end) })
        {
            ReleasePost(window,message,key,point);
            await Task.Delay(70,token);
        }
        await ClassicDesktopCheck.Snap(window,"windows-release-"+route);
        var box=recalled ?? throw new IOException(route+" no selected rectangle");
        var save=toolButtons[RegionAction.Save];
        ClassicDesktopCheck.Check(ReleaseHandle(window)==handle && origin==area.Position &&
            window.PointToScreen(default)==origin && anchor==null && toolbarOnRelease &&
            Child is { IsEffectivelyVisible:true } && save.IsEffectivelyVisible && save.IsEffectivelyEnabled &&
            toolbar.TextButtons==(route=="legacy") && (route!="legacy" || toolbar.Items[0].Action==RegionAction.Pin) &&
            Math.Abs(box.X-.15*area.Width)<=2 && Math.Abs(box.Y-.20*area.Height)<=2 &&
            Math.Abs(box.Right-.72*area.Width)<=2 && Math.Abs(box.Bottom-.57*area.Height)<=2,
            $"F01-04 {route} original HWND and toolbar after release, origin={origin}, frame={area}, selection={box}");
        return (box,save);
    }
}
#endif
