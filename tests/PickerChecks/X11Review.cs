using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.Interactivity;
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

internal sealed class X11NoteRetake : Application
{
    public override void Initialize()=>Styles.Add(new Avalonia.Themes.Fluent.FluentTheme());
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime app) throw new IOException("Desktop required");
        app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        Dispatcher.UIThread.Post(async ()=>
        {
            try
            {
                DesktopTheme.Initialize(this);
                var owner=new SaveWindow();
                owner.ConfigureWorkbench();
                app.MainWindow=owner;
                await owner.CheckX11NoteRetake();
                app.Shutdown();
            }
            catch(Exception e) { Console.Error.WriteLine(e); app.Shutdown(1); }
        });
        base.OnFrameworkInitializationCompleted();
    }
}

public partial class SaveWindow
{
    internal async Task CheckX11NoteRetake()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var token=deadline.Token;
        async Task Wait(Func<bool> ready,string reason)
        {
            for(int i=0;i<130 && !ready();i++) await Task.Delay(40,token);
            if (!ready()) throw new IOException(reason+" / "+Message.Text);
        }
        void Click(string name)
        {
            var button=workbenchCommands[name];
            if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled) throw new IOException("Inactive "+name);
            button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        }
        var right=DesktopCapture.ReviewScreens().Single(r=>r.X==1024);
        var box=new PixelRect(196,211,190,80);
        var scene=await SnapTargets.Read(right,right.Size,token,false);
        var target=scene.LiveTarget(box.Position,box) ?? throw new IOException("GTK target absent");
        if (target.Window.Process!=uint.Parse(File.ReadAllText("gtk-pid"))) throw new IOException("Unexpected target");
        var anchor=new ReviewAnchor(right,right.Size,box,"x11") { ActiveWindow=target };
        using var original=await DesktopCapture.Grab(new PixelRect(right.X+box.X,box.Y,box.Width,box.Height),false,token)
            ?? throw new IOException("Missing baseline");
        Show();
        Position=new PixelPoint(10,36);
        Activate();
        await Wait(()=>IsVisible && Bounds.Width>300,"open workbench");
        LoadSelection(original,null,[],null,anchor);
        workbenchNote!.Text="副屏原始记录";
        await pendingPreview.WaitAsync(token);
        Click("保存为基准");
        var path=LegacyReview.BaselinePath;
        await Wait(()=>!savingBaseline && baselineStored && File.Exists(path),"store");
        await baselineWrites.WaitAsync(token);
        var previous=source;
        var stamp=File.GetLastWriteTimeUtc(path);
        var bytes=File.ReadAllBytes(path);
        bool reveal=Environment.GetEnvironmentVariable("FLYPIN_RETAKE_REVEAL")=="1";
        if (reveal && Environment.GetEnvironmentVariable("FLYPIN_RETAKE_TOP_ONLY")!="1")
        {
            Hide();
            File.WriteAllText("request","ordinary");
            await Wait(()=>File.Exists("ordinary.done"),"ordinary cover");
            var screens=DesktopCapture.ReviewScreens();
            var shot=new ReviewCapture(null,anchor);
            var layout=RecordingControlsWin.LayoutOf(this);
            await shot.CheckWindow(screens,false,token,layout,this);
            using var frame=await DesktopCapture.Grab(new PixelRect(right.X+box.X,box.Y,box.Width,box.Height),false,token);
            await shot.CheckWindow(screens,true,token,layout,this);
            if(frame==null || !frame.Pixels.SequenceEqual(original.Pixels) || shot.Fixed?.ActiveWindow?.Window!=target.Window)
                throw new IOException("Retake changed the original client or pixels");
            File.WriteAllText("request","raised");
            await Wait(()=>File.Exists("raised.done"),"original client did not regain focus");
            Console.WriteLine("::notice title=X11 foreground::ordinary cover raised original GTK window, 15200 pixels match");
            Show();
            await Wait(()=>IsVisible && Bounds.Width>300,"return to workbench");
        }
        foreach(var (name,expected) in new[]{
            ("cover","原选区被其他窗口遮挡，请移开遮挡后复拍。"),
            ("resize","原窗口尺寸、缩放或身份已变化，请重新定位复拍。"),
            ("minimize","未找到原窗口，请恢复原窗口后再试，或重新定位复拍。"),
            ("remove","屏幕布局、缩放或截图来源已变化，请使用“重新定位复拍”。")})
        {
            if(reveal && name!="cover") continue;
            if(Environment.GetEnvironmentVariable("FLYPIN_RETAKE_REMOVE_ONLY")=="1" && name!="remove") continue;
            File.WriteAllText("request",name);
            await Wait(()=>File.Exists(name+".done"),name);
            if(name=="remove")
            {
                await Wait(()=>DesktopCapture.ReviewScreens().Length==1,"RandR display list update");
                var remaining=DesktopCapture.ReviewScreens().Single();
                if(remaining.Intersects(right)) throw new IOException($"Right display still present {remaining}");
                Console.WriteLine($"::notice title=RandR removed::remaining {remaining}, Avalonia count {Screens.All.Count}");
            }
            Activate();
            await Wait(()=>IsActive,"activate");
            workbenchNote.Focus();
            await Wait(()=>workbenchNote.IsKeyboardFocusWithin,"note before "+name);
            Click("复拍原位置");
            await Wait(()=>!savingBaseline && !capturing && IsVisible && IsActive &&
                workbenchNote.IsKeyboardFocusWithin,"note after "+name);
            if (Message.Text!="复拍失败。"+expected || !workbenchCommands["重新定位复拍"].IsEffectivelyEnabled ||
                workbenchNote.Text!="副屏原始记录" || previous!=source || CurrentReviewAnchor()!=anchor ||
                File.GetLastWriteTimeUtc(path)!=stamp || !File.ReadAllBytes(path).SequenceEqual(bytes))
                throw new IOException(name+" changed baseline or hint / "+Message.Text);
            Console.WriteLine($"::notice title=X11 workbench::{name} active note and original preserved / {Message.Text}");
        }
    }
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
        if(args is ["--live-window-worker"]) return DesktopCapture.RunWindowWorker();
        if(args is ["--snap-boxes"]) return DesktopCapture.RunSnapWorker();
        if (env("FLYPIN_RETAKE_NOTES")=="1" && args.Length==0)
        {
            Portable.Data=Directory.CreateDirectory(Path.Combine(home,"FlyPin","env","data")).FullName;
            return AppBuilder.Configure<X11NoteRetake>().UsePlatformDetect().StartWithClassicDesktopLifetime([]);
        }
        if (env("FLYPIN_RETAKE_MIXED")=="1")
        {
            if (args.Length!=0 || env("AVALONIA_SCREEN_SCALE_FACTORS")!="1.25;1.5") return 2;
            if (X11MixedRetake.Drag)
                Portable.Data=Directory.CreateDirectory(Path.Combine(home,"FlyPin","env","data")).FullName;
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
    internal static bool Drag=>Environment.GetEnvironmentVariable("FLYPIN_RETAKE_DRAG")=="1";

    public override void Initialize()
    {
        if (Drag) Styles.Add(new Avalonia.Themes.Fluent.FluentTheme());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime app) throw new InvalidOperationException("Desktop required");
        app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        Dispatcher.UIThread.Post(async ()=>
        {
            try { await Run(app); app.Shutdown(); }
            catch (Exception error) { Console.Error.WriteLine(error); app.Shutdown(1); }
        });
        base.OnFrameworkInitializationCompleted();
    }

    private async Task Run(IClassicDesktopStyleApplicationLifetime app)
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
            if (Drag)
            {
                DesktopTheme.Initialize(this);
                var editor=new SaveWindow();
                editor.ConfigureWorkbench();
                app.MainWindow=editor;
                await editor.CheckX11DragRetake(app,desktop,uint.Parse(ids[0]),(nint)long.Parse(ids[1]),Step,token);
                Console.WriteLine($"::notice title=F05-18 X11::X11 drag retake PASS GTK {ids[1]} right scale {factors[1]}, X11 pointer +150,+90, 15200 exact pixels before and after");
                return;
            }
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

internal sealed partial class RegionPicker
{
    internal void SendX11DragToWorkbench(PixelRect expected)
    {
        if (recalled!=expected || snapHit!=null)
            throw new IOException($"Expected free drag {expected}, got {recalled}, snap={snapHit}, content={ContentRect()}");
        var button=toolButtons[RegionAction.Edit];
        if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled) throw new IOException("Inactive workbench action");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
}

public partial class SaveWindow
{
    internal async Task CheckX11DragRetake(IClassicDesktopStyleApplicationLifetime app,PixelRect desktop,
        uint pid,nint xid,Func<string,Task> step,CancellationToken token)
    {
        void CheckFrame(PixelRect expected,SKBitmap? image,SKColor color)
        {
            var anchor=CurrentReviewAnchor();
            var target=anchor?.ActiveWindow;
            if (anchor?.Display!=desktop || anchor.Selection!=expected || target==null ||
                target.Window.Handle!=xid || target.Window.Process!=pid)
                throw new IOException($"Expected GTK {pid}/{xid} {expected}, got {target?.Window} {anchor?.Selection} / {Message.Text}");
            if (image==null || image.Width!=expected.Width || image.Height!=expected.Height ||
                image.Pixels.Any(p=>p!=color)) throw new IOException($"Wrong pixels at {expected}");
        }
        var crop=new PixelRect(1260,240,190,80);
        var capture=Capture(cancel:token);
        RegionPicker? picker;
        while ((picker=app.Windows.Where(w=>w.IsVisible).SelectMany(w=>w.GetVisualDescendants())
            .OfType<RegionPicker>().SingleOrDefault(p=>p.Bounds.Width>0 && p.Bounds.Height>0))==null)
        {
            if (capture.IsCompleted) { await capture; throw new IOException("No X11 picker"); }
            await Task.Delay(25,token);
        }
        await Task.Delay(450,token);
        await step("drag");
        picker.SendX11DragToWorkbench(crop);
        await capture.WaitAsync(token);
        CheckFrame(crop,source,new SKColor(255,119,51));
        await step("return");
        workbenchCommands["复拍原位置"].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        while (savingBaseline) await Task.Delay(25,token);
        using var after=workbenchAfter==null ? null : SKBitmap.Decode(workbenchAfter);
        CheckFrame(new PixelRect(crop.X+150,crop.Y+90,crop.Width,crop.Height),after,new SKColor(19,111,213));
    }
}
