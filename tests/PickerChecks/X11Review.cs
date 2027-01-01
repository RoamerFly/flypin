using Avalonia;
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
