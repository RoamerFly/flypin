using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System.IO.Compression;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace FlyPin.Desktop;

// A second process hosts two same-title native windows. Only our small
// synthetic crop is written into temporary review archives.
internal static class WindowsReview
{
    [DllImport("user32")] private static extern int GetSystemMetrics(int key);
    [DllImport("user32")] private static extern nint GetForegroundWindow();
    [DllImport("user32")] private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32")] private static extern bool SetProcessDpiAwarenessContext(nint mode);

    [STAThread]
    public static int Main(string[] args)
    {
        string? Env(string name)=>Environment.GetEnvironmentVariable(name);
        if (!OperatingSystem.IsWindows() || Env("GITHUB_ACTIONS")!="true" ||
            Env("RUNNER_ENVIRONMENT")!="github-hosted" || Env("RUNNER_TEMP") is not { } temp ||
            Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)!=Path.Combine(temp,"flypin-review") ||
            Environment.CurrentDirectory!=Path.Combine(temp,"flypin-review") ||
            args.Length!=2 || !long.TryParse(args[0],out long source) || !long.TryParse(args[1],out long peer))
            return 2;
        try
        {
            SetProcessDpiAwarenessContext(-4);
            using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(45));
            if (Env("FLYPIN_WIN_REVIEW_DRAG")=="1")
            {
                Portable.Data=Directory.CreateDirectory(Path.Combine(temp,"flypin-review","env","data")).FullName;
                DragReviewApp.Run=app=>Exercise((nint)source,(nint)peer,limit.Token,app);
                return AppBuilder.Configure<DragReviewApp>().UsePlatformDetect().StartWithClassicDesktopLifetime([]);
            }
            Exercise((nint)source,(nint)peer,limit.Token).GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception e)
        {
            File.WriteAllText("failure.txt",e.ToString());
            return 1;
        }
    }

    private static async Task Exercise(nint source,nint peer,CancellationToken token,
        IClassicDesktopStyleApplicationLifetime? app=null)
    {
        void Check(bool ok,string reason)
        {
            if (!ok) throw new IOException(reason);
        }
        PixelRect[] Screens()
        {
            Check(GetSystemMetrics(80)==1,"Single runner monitor required");
            return [new PixelRect(0,0,GetSystemMetrics(0),GetSystemMetrics(1))];
        }
        void Report(string line)=>File.AppendAllText("results.txt",line+Environment.NewLine);
        async Task Step(string command)
        {
            File.WriteAllText(command+".request","");
            while (!File.Exists(command+".done")) await Task.Delay(15,token);
            Check(GetForegroundWindow()==peer,command+" peer was not focused");
        }
        void Pixels(SKBitmap pixels,int pass)
        {
            Check(pixels.Width==190 && pixels.Height==80,"Wrong crop size");
            var background=pass==0 ? new SKColor(25,77,161) : new SKColor(22,156,91);
            for (int y=0;y<80;y++)
            for (int x=0;x<190;x++)
            {
                var expected=x>=31 && x<68 && y>=11 && y<36 ? new SKColor(230,61,35) : background;
                if (pixels.GetPixel(x,y)!=expected)
                    throw new IOException($"pass {pass} pixel {x},{y} = {pixels.GetPixel(x,y)} expected {expected}");
            }
        }

        var display=Screens().Single();
        Check(display.Size==new PixelSize(1024,768),"Unexpected initial resolution");
        var crop=new PixelRect(120,150,190,80);
        if (app!=null)
        {
            var editor=new SaveWindow();
            editor.ConfigureWorkbench();
            app.MainWindow=editor;
            await editor.DragReview(app,crop,source,Pixels,Step,token);
            Report("Cross-window rectangle unbound; drag to workbench followed original HWND +420,+160 over same-title peer; 15200 exact pixels per frame");
            return;
        }
        var scene=await SnapTargets.Read(display,display.Size,token,false);
        var target=scene.LiveTarget(crop.Position,crop) ?? throw new IOException("No live target");
        Check(target.Window.Handle==source,"Bound wrong HWND");
        var anchor=new ReviewAnchor(display,display.Size,crop,"win"){ActiveWindow=target};
        var first=new ReviewCapture(null,anchor);
        bool focus=Environment.GetEnvironmentVariable("FLYPIN_WIN_REVIEW_FOCUS")=="1";
        (string?,PixelRect,double,bool,int)[]? layout=focus
            ? [(null,display,GetDpiForWindow(source)/96d,true,0)] : null;
        async Task Capture(ReviewCapture shot,PixelRect expected,int pass)
        {
            var native=new Dictionary<int,SnapWindow>();
            var boxes=DesktopCapture.WindowsBoxes(native);
            Report($"pass {pass} source={source} peer={peer} z-order="+string.Join(" / ",
                native.Where(pair=>boxes[pair.Key].Rect.Intersects(expected) ||
                    pair.Value.Handle==source || pair.Value.Handle==peer)
                      .Take(7).Select(pair=>$"{pair.Value.Handle}@{boxes[pair.Key].Rect}")));
            await shot.CheckWindow(Screens(),false,token,layout);
            var actual=shot.Fixed!.Selection;
            Check(actual==expected,$"Expected {expected}, got {actual}");
            using var part=await DesktopCapture.Grab(actual,false,token) ?? throw new IOException("No GDI image");
            await shot.CheckWindow(Screens(),true,token,layout);
            Pixels(part,pass);
            shot.Capture(part,display,display.Size,actual);
        }
        await Capture(first,crop,0);
        var stored=await first.Save("reviews",token);
        var before=File.ReadAllBytes(stored.Path);
        var seed=stored.Seed();
        var repeat=new ReviewCapture(seed,first.Anchor);
        if (focus)
        {
            var stamp=File.GetLastWriteTimeUtc(stored.Path);
            void Unchanged(ReviewAnchor? baseline,string phase)
            {
                Check(ReferenceEquals(baseline,repeat.Fixed) &&
                    stamp==File.GetLastWriteTimeUtc(stored.Path) &&
                    before.SequenceEqual(File.ReadAllBytes(stored.Path)),phase+" changed anchor or original");
            }
            await Step("ordinary");
            var bound=repeat.Fixed;
            try
            {
                // The same coverage during a post-check must never activate
                // a client and pass off obstructed pixels as a valid retake.
                await repeat.CheckWindow(Screens(),true,token,layout);
                throw new IOException("Post-capture check accepted an obstruction");
            }
            catch (SnapTargets.ObscuredWindow) { }
            Unchanged(bound,"post-check");
            Check(GetForegroundWindow()==peer,"Post-check activated original");
            await Capture(repeat,crop,1);
            Check(GetForegroundWindow()==source && repeat.Fixed?.ActiveWindow?.Window==target.Window,
                "The same-title cover did not yield to the original HWND");
            Report("Ordinary cover: post-check kept focus; pre-check raised original HWND and captured 15200 exact pixels");
            bound=repeat.Fixed;
            await Step("top");
            try
            {
                await repeat.CheckWindow(Screens(),false,token,layout);
                throw new IOException("Topmost cover accepted");
            }
            catch (SnapTargets.ObscuredWindow e) { Report("Topmost cover refused: "+e.Message); }
            Unchanged(bound,"topmost");
            await Step("resize");
            try
            {
                await repeat.CheckWindow(Screens(),false,token,layout);
                throw new InvalidOperationException("Resized window accepted");
            }
            catch (IOException e) when (e.Message.Contains("尺寸")) { Report("Resize refused: "+e.Message); }
            Unchanged(bound,"resize");
            Check(GetForegroundWindow()==peer,"Resized source stole focus");
            Report("Original archive and anchor unchanged; no activation on invalid geometry");
            return;
        }
        await Step("move");
        var moved=new PixelRect(540,310,190,80);
        await Capture(repeat,moved,1);
        var saved=await repeat.Save("reviews",token);
        using (var file=ZipFile.OpenRead(saved.Path))
        {
            foreach (var (name,pass) in new[]{("baseline.png",0),("retake.png",1)})
            {
                using var stream=file.GetEntry(name)!.Open();
                using var image=SKBitmap.Decode(stream) ?? throw new IOException(name);
                Pixels(image,pass);
            }
        }
        Check(GetForegroundWindow()==peer,"Retake stole peer focus");
        Report("moved +420,+160, same title at old position, GDI and archived baseline and retake exact 15200 each");
        var original=repeat.Fixed;
        async Task Block(string command,string expected)
        {
            await Step(command);
            try { await repeat.CheckWindow(Screens(),false,token); }
            catch (IOException e) when (e.Message.Contains(expected))
            {
                Check(ReferenceEquals(repeat.Fixed,original) && GetForegroundWindow()==peer &&
                    before.SequenceEqual(File.ReadAllBytes(stored.Path)),command+" changed focus, anchor or baseline");
                Report(command+" "+e.Message);
                return;
            }
            throw new IOException(command+" accepted unexpectedly");
        }
        await Block("cover","遮挡");
        await Block("minimize","恢复");
        await Block("layout","屏幕布局");
        await Step("restore");
        await Capture(repeat,moved,1);
        Check(GetForegroundWindow()==peer && before.SequenceEqual(File.ReadAllBytes(stored.Path)),"Restore changed focus or baseline");
        Report("restored 1024x768, peer retained focus, original archive unchanged, 15200 exact pixels");
    }
}

internal sealed class DragReviewApp : Application
{
    internal static Func<IClassicDesktopStyleApplicationLifetime,Task> Run = null!;
    public override void Initialize() => Styles.Add(new FluentTheme());
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime app)
            throw new InvalidOperationException("Windows desktop lifetime required");
        app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                DesktopTheme.Initialize(this);
                await Run(app);
                app.Shutdown(0);
            }
            catch (Exception e)
            {
                File.WriteAllText("failure.txt",e.ToString());
                app.Shutdown(1);
            }
        });
        base.OnFrameworkInitializationCompleted();
    }
}

internal sealed partial class RegionPicker
{
    internal void DragToWorkbench(Window selector,PixelRect crop)
    {
        var root=this.GetPresentationSource()?.RootVisual ?? throw new IOException("Detached picker");
        var area=ContentRect();
        Point At(int x,int y)=>this.TranslatePoint(new Point(area.X+area.Width*x/selectionSize.Width,
            area.Y+area.Height*y/selectionSize.Height),root)!.Value;
        using var pointer=new Pointer(821,PointerType.Mouse,true);
        var end=At(crop.Right,crop.Bottom);
        RaiseEvent(new PointerPressedEventArgs(this,pointer,root,At(crop.X,crop.Y),1,
            new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),0,1));
        RaiseEvent(new PointerEventArgs(PointerMovedEvent,this,pointer,root,end,2,
            new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.Other),0));
        RaiseEvent(new PointerReleasedEventArgs(this,pointer,root,end,3,
            new(0,PointerUpdateKind.LeftButtonReleased),0,MouseButton.Left));
        selector.UpdateLayout();
        if (snapHit!=null || recalled!=crop) throw new IOException($"Expected free drag {crop}, got {recalled}");
        toolButtons[RegionAction.Edit].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
}

public partial class SaveWindow
{
    internal async Task DragReview(IClassicDesktopStyleApplicationLifetime app,PixelRect crop,nint hwnd,
        Action<SKBitmap,int> pixels,Func<string,Task> step,CancellationToken token)
    {
        async Task<ReviewAnchor> Drag(PixelRect rect)
        {
            var capture=Capture(cancel:token);
            RegionPicker? picker;
            while ((picker=app.Windows.Where(w=>w.IsVisible).SelectMany(w=>w.GetVisualDescendants())
                .OfType<RegionPicker>().SingleOrDefault(p=>p.Bounds.Width>0 && p.Bounds.Height>0))==null)
            {
                if (capture.IsCompleted) { await capture; throw new IOException("No region picker"); }
                await Task.Delay(25,token);
            }
            picker.DragToWorkbench((Window)TopLevel.GetTopLevel(picker)!,rect);
            await capture.WaitAsync(token);
            var anchor=CurrentReviewAnchor();
            if (anchor?.Selection!=rect) throw new IOException($"No workbench selection for {rect}");
            return anchor;
        }
        // Centre inside the client but right edge outside it.
        if ((await Drag(new PixelRect(270,150,190,80))).ActiveWindow!=null)
            throw new IOException("Cross-window drag followed a partial client");
        if ((await Drag(crop)).ActiveWindow?.Window.Handle!=hwnd)
            throw new IOException("Hand-drawn crop did not bind original HWND");
        pixels(source!,0);
        await step("move");
        workbenchCommands["复拍原位置"].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        while (savingBaseline) await Task.Delay(25,token);
        var moved=CurrentReviewAnchor();
        if (moved?.ActiveWindow?.Window.Handle!=hwnd || moved.Selection!=new PixelRect(540,310,190,80) ||
            workbenchAfter==null) throw new IOException($"Wrong retake anchor {moved?.Selection}");
        using var after=SKBitmap.Decode(workbenchAfter) ?? throw new IOException("Missing retake image");
        pixels(after,1);
    }
}
