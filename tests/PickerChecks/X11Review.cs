using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using SkiaSharp;
using System.Xml.Linq;

namespace FlyPin.Desktop;

internal static partial class DesktopCapture
{
    internal static PixelRect[] ReviewScreens()
    {
        var d=XOpenDisplay(0);
        if(d==0) throw new IOException("X11");
        try { return XMonitors(d,XDefaultRootWindow(d)); }
        finally { XCloseDisplay(d); }
    }
}

internal sealed partial class SnapTargets
{
    internal string ReviewTargets()=>string.Join(" / ",windows.Select(k=>$"{k.Key} {k.Value.Bounds} -> {boxes[k.Key].Rect}").Take(8));
}

internal static class X11Review
{
    public static async Task<int> Main(string[] args)
    {
        string? env(string name)=>Environment.GetEnvironmentVariable(name);
        if (!OperatingSystem.IsLinux() || DesktopCapture.UsesPortal || env("GITHUB_ACTIONS")!="true" ||
            env("RUNNER_ENVIRONMENT")!="github-hosted" || env("HOME") is not { } home ||
            Path.GetDirectoryName(home)!=env("RUNNER_TEMP") || env("XAUTHORITY")?.Contains("xvfb-run.")!=true ||
            Environment.CurrentDirectory!=Path.Combine(home,"FlyPin")) return 2;
        if(args is ["--snap-boxes"]) return DesktopCapture.RunSnapWorker();
        if (env("FLYPIN_RETAKE_MIXED")=="1")
        {
            if (args.Length!=0 || env("AVALONIA_SCREEN_SCALE_FACTORS")!="1.25;1.5") return 2;
            return AppBuilder.Configure<X11MixedRetake>().UsePlatformDetect().StartWithClassicDesktopLifetime([]);
        }
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token=limit.Token;
        async Task Step(string name)
        {
            File.WriteAllText("request",name);
            while (!File.Exists(name+".done")) await Task.Delay(15,token);
        }
        var screens=DesktopCapture.ReviewScreens();
        var screen=screens.Single(r=>r.X==1024);
        var crop=new PixelRect(196,211,190,80);
        var scene=await SnapTargets.Read(screen,screen.Size,token,true);
        Console.WriteLine($"::notice title=X11 client::{scene.ReviewTargets()}");
        var target=scene.LiveTarget(crop.Position,crop) ?? throw new IOException("no source");
        scene.Elements=false;
        var full=new PixelRect(176,180,480,300);
        var whole=scene.LiveTarget(crop.Position,full);
        if(whole?.Window!=target.Window || scene.LiveTarget(crop.Position,new PixelRect(175,180,481,300))!=null)
            throw new IOException("F2: client identity mismatch or frame overreach");
        Console.WriteLine("::notice title=Retake F2::480x300 exact client identity, overreach refused");
        if(Environment.GetEnvironmentVariable("FLYPIN_RETAKE_F2")=="1") return 0;
        var anchor=new ReviewAnchor(screen,screen.Size,crop,"x11") { ActiveWindow=target };
        var saved=ReviewAnchor.Read(new XElement("ReviewInfo",anchor.Xml()),screens);
        try { saved.Resolve(screens); throw new InvalidOperationException("stale archive"); }
        catch(IOException) { }
        var shot=new ReviewCapture(null,anchor);
        async Task Check(string name,bool after=false,string? expected=null)
        {
            await Step(name);
            try { await shot.CheckWindow(DesktopCapture.ReviewScreens(),after,token); }
            catch(IOException e) when(expected!=null && e.Message.Contains(expected))
            {
                Console.WriteLine($"::notice title=Retake {name}::{e.Message}");
                return;
            }
            if(expected!=null) throw new InvalidOperationException(name+" should be blocked");
        }
        await Check("move");
        var moved=shot.Fixed!.Selection;
        if(moved!=new PixelRect(346,301,190,80)) throw new IOException($"wrong target {moved}");
        using(var pixels=await DesktopCapture.Grab(screen,false,token) ?? throw new IOException("capture"))
        {
            await shot.CheckWindow(screens,true,token);
            for(int y=moved.Y;y<moved.Bottom;y++)
            for(int x=moved.X;x<moved.Right;x++)
                if(pixels.GetPixel(x,y)!=new SkiaSharp.SKColor(19,111,213)) throw new IOException($"pixel {x},{y}");
        }
        Console.WriteLine("::notice title=Retake move::archive refused, GTK moved +150,+90 and changed color, 15200 exact pixels");
        await Check("shift",true,"移动");
        await Check("cover",false,"遮挡");
        await Check("resize",false,"尺寸");
        await Check("minimize",false,"恢复");
        await Check("restore");
        await Check("remove",false,"屏幕布局");
        return 0;
    }
}

// Use the application display backend for the scale proof. RandR monitor
// millimetres alone cannot demonstrate the rendering scale of a real window.
internal sealed class X11MixedRetake : Application
{
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime app) throw new InvalidOperationException("Desktop required");
        app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        Dispatcher.UIThread.Post(async ()=>
        {
            try { await Run(); app.Shutdown(); }
            catch (Exception error) { Console.Error.WriteLine(error); app.Shutdown(1); }
        });
        base.OnFrameworkInitializationCompleted();
    }

    private static async Task Run()
    {
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(42));
        var token=limit.Token;
        async Task Step(string name)
        {
            File.WriteAllText("request",name);
            while (!File.Exists(name+".done")) await Task.Delay(25,token);
        }
        var screens=DesktopCapture.ReviewScreens().OrderBy(r=>r.X).ToArray();
        if (!screens.SequenceEqual(new[]{new PixelRect(0,0,1024,768),new PixelRect(1024,0,1024,768)}))
            throw new IOException("Expected two live RandR monitors");
        var probe=new Window { WindowDecorations=WindowDecorations.None, Width=96, Height=48,
            WindowStartupLocation=WindowStartupLocation.Manual, ShowActivated=false };
        probe.Show();
        try
        {
            var factors=new List<double>();
            foreach (var monitor in screens)
            {
                probe.Position=new PixelPoint(monitor.X+52,62);
                await Task.Delay(600,token);
                var current=probe.Screens.ScreenFromWindow(probe);
                Console.WriteLine($"::notice title=X11 scale::at {probe.Position} window={probe.RenderScaling}, screen={current?.Bounds} scale={current?.Scaling}; "+
                    string.Join(" / ",probe.Screens.All.Select(s=>$"{s.Bounds} scale={s.Scaling}")));
                if (probe.Screens.All.Count!=2 || current?.Bounds!=monitor || current.Scaling!=probe.RenderScaling)
                    throw new IOException("LIMITED X11 backend did not expose two matching screens and window scales");
                factors.Add(probe.RenderScaling);
            }
            if (!factors.Order().SequenceEqual(new[]{1.25,1.5}))
                throw new IOException("LIMITED X11 backend did not apply 125% and 150% to the two windows");
            probe.Hide();
            await Step("ready");
            var desktop=DesktopCapture.Combined(screens);
            var crop=new PixelRect(1220,211,190,80);
            var ids=File.ReadAllText("gtk-window").Split(' ');
            async Task<LivePinTarget> At(PixelRect box)
            {
                var scene=await SnapTargets.Read(desktop,desktop.Size,token,false);
                var client=scene.LiveTarget(box.Position,box) ?? throw new IOException("No GTK client");
                var id=client.Window;
                if (id.Process!=uint.Parse(ids[0]) || id.Handle!=(nint)long.Parse(ids[1]) || id.Width!=480 || id.Height!=300)
                    throw new IOException($"Unexpected GTK client {id}");
                return client;
            }
            var target=await At(crop);
            var anchor=new ReviewAnchor(desktop,desktop.Size,crop,"x11") { ActiveWindow=target };
            var baseline=new ReviewCapture(null,anchor);
            async Task Capture(ReviewCapture shot,PixelRect box,SKColor color)
            {
                await shot.CheckWindow(screens,false,token,RecordingControlsWin.LayoutOf(probe));
                if (shot.Fixed?.Selection!=box) throw new IOException("Wrong selection after window move");
                using var frame=await DesktopCapture.Grab(box,false,token) ?? throw new IOException("X11 frame unavailable");
                await shot.CheckWindow(screens,true,token,RecordingControlsWin.LayoutOf(probe));
                if (frame.Pixels.Any(p=>p!=color)) throw new IOException("Unexpected retake pixels");
                shot.Capture(frame,desktop,desktop.Size,box);
            }
            await Capture(baseline,crop,new SKColor(255,119,51));
            var file=await baseline.Save("reviews",token);
            var bytes=File.ReadAllBytes(file.Path);
            var stamp=File.GetLastWriteTimeUtc(file.Path);
            var repeat=new ReviewCapture(file.Seed(),baseline.Anchor);
            await Step("cross");
            await At(new PixelRect(196,211,190,80));
            try
            {
                await repeat.CheckWindow(screens,false,token,RecordingControlsWin.LayoutOf(probe));
                throw new InvalidOperationException("Different X11 display scale accepted");
            }
            catch(IOException e) when(e.Message.Contains("缩放比例不同"))
            {
                Console.WriteLine($"::notice title=X11 mixed refusal::{e.Message}");
            }
            if (!ReferenceEquals(repeat.Fixed,baseline.Anchor) || repeat.Png!=null || !File.ReadAllBytes(file.Path).SequenceEqual(bytes) ||
                File.GetLastWriteTimeUtc(file.Path)!=stamp) throw new IOException("Rejected retake changed baseline");
            await Step("return");
            var moved=new PixelRect(1370,301,190,80);
            await At(moved);
            await Capture(repeat,moved,new SKColor(19,111,213));
            Console.WriteLine($"::notice title=F05-18 X11::X11 mixed retake PASS GTK {target.Window} "+
                $"{factors[1]} -> {factors[0]} rejected, original archive unchanged, returned {factors[1]} exact 15200 pixels");
        }
        finally { probe.Close(); }
    }
}
