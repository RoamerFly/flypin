using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using SkiaSharp;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--display-boundaries"]) return CheckDisplayBoundaries();
        var temp = Directory.CreateTempSubdirectory("FlyPin-HistoryPages-");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            Portable.Data = temp.FullName;
            AppBuilder.Configure<Program>().UsePlatformDetect().SetupWithoutStarting();
            var run = VerifyPages(stop.Token);
            _ = run.ContinueWith(_ => stop.Cancel(),TaskScheduler.Default);
            Dispatcher.UIThread.MainLoop(stop.Token);
            run.GetAwaiter().GetResult();
            Console.WriteLine("PASS inline history, independent page drafts, original selection restore, overlay OCR pixels, cursor preference and WASD geometry");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        finally { temp.Delete(true); }
    }

    // No application startup, desktop change, capture, or pointer warp.
    private static int CheckDisplayBoundaries()
    {
        PixelRect left=new(-1280,200,1280,720), right=new(0,0,1920,1080);
        if (DesktopCapture.HasPixel(left,new(0,200)) || !DesktopCapture.HasPixel(right,new(0,200)) ||
            !DesktopCapture.HasPixel(left,new(-1,919)) || DesktopCapture.HasPixel(left,new(-1,920)))
            throw new IOException("Ambiguous pixel ownership at a negative-origin monitor boundary");
        PixelRect[] areas=[left.WithX(0), right.WithX(1280)];
        PixelSize size=new(3200,1080);
        void Step(int x,int y,Key key,int expectedX,int expectedY)
        {
            var actual=NudgePoint(new(x,y),size,key,areas);
            if (actual!=new PixelPoint(expectedX,expectedY))
                throw new IOException($"Unexpected {key} from {x},{y}: {actual}");
        }
        Step(1280,199,Key.A,1280,199);
        Step(1280,920,Key.A,1280,920);
        Step(980,200,Key.W,980,200);
        Step(800,919,Key.S,800,919);
        Step(1280,200,Key.A,1279,200);
        Step(1279,919,Key.D,1280,919);
        (string?,PixelRect,double,bool,int)[] original=[("left",left,1.25,false,0),("main",right,2,true,0)];
        ReviewCapture.RequireOriginalLayout(original,[..original]);
        void Reject(params (string?,PixelRect,double,bool,int)[] changed)
        {
            try { ReviewCapture.RequireOriginalLayout(original,changed); }
            catch (ReviewAnchor.LayoutChangedException) { return; }
            throw new IOException("Stale desktop layout accepted");
        }
        Reject(original[1]);
        Reject(("new",left,1.25,false,0),original[1]);
        Reject(("left",left,1.5,false,0),original[1]);
        Reject(original[0],("main",right,2,true,2));
        // A primary-output switch can leave the raster dimensions unchanged.
        Reject(("left",left,1.25,true,0),("main",right,2,false,0));
        Reject(("left",left.WithY(210),1.25,false,0),original[1]);
        // 125% to 200%, image width 200 -> 227, glow inset 12 -> 20.
        // Reverse drag and an odd image width cover both rounding directions.
        if (PinWindow.MixedDpiOffset(224,267,12,20,-1)!=-35 ||
            PinWindow.MixedDpiOffset(224,267,12,20,1)!=-8 ||
            PinWindow.MixedDpiOffset(224,267,12,20,0)!=-21 ||
            PinWindow.MixedDpiOffset(267,224,20,12,-1)!=35 ||
            PinWindow.MixedDpiOffset(227,200,0,0,0)!=13)
            throw new IOException("Cross-DPI grip moved the opposite image edge");
        Console.WriteLine("PASS negative-origin pixel ownership, steps at 4 gaps and 2 seams; stable retake and 6 changed layouts; 5 DPI grip offsets");
        return 0;
    }

    private static async Task VerifyPages(CancellationToken token)
    {
        static void Check(bool success, string detail)
        {
            if (!success) throw new IOException(detail);
        }
        File.WriteAllText(Path.Combine(Portable.Data,"settings.xml"),
            "<Preferences><CaptureCursor>true</CaptureCursor></Preferences>");
        var toolbar = RegionToolbarSettings.Read(Portable.Data);
        Check(toolbar.IncludeCursor,"CaptureCursor migration");
        (toolbar with { IncludeCursor = false }).Store(Portable.Data);
        Check(!RegionToolbarSettings.Read(Portable.Data).IncludeCursor,"cursor preference not persisted");
        var size = new PixelSize(128,80);
        Check(NudgePoint(new(0,0),size,Key.W) == new PixelPoint(0,0) &&
            NudgePoint(new(127,79),size,Key.D) == new PixelPoint(127,79) &&
            NudgePoint(new(7,5),size,Key.A) == new PixelPoint(6,5) &&
            NudgePoint(new(7,5),size,Key.S) == new PixelPoint(7,6),"WASD one-pixel move and bounds");
        var source = new PixelRect(0,0,1024,768);
        var placement = new ReviewAnchor(source,source.Size,new PixelRect(120,80,128,80),ReviewAnchor.CurrentBackend);
        if (ReviewAnchor.CurrentBackend != "portal")
            Check(HistoryBounds(placement,[source],size,new PixelPoint(0,0)) == placement.Selection,"pin position");
        using var pixels = new SKBitmap(128,80,SKColorType.Bgra8888,SKAlphaType.Premul);
        pixels.Erase(SKColors.White);
        await LegacyReview.Archive(Portable.Data,pixels,placement,token);
        await Task.Delay(10,token);
        pixels.Erase(SKColors.Teal);
        await LegacyReview.Archive(Portable.Data,pixels,placement,token);
        using var background = new RenderTargetBitmap(source.Size);
        var staged = new PixelRect(240,160,320,140);
        var root = new RegionPicker(background,_=>{}) { Focusable = true, regionAction = _=>{}, recalled = staged };
        root.UseTool(PinTool.Arrow);
        root.ink!.Begin(new(245,180));
        root.ink.End(new(310,180));
        var marks = root.ink.Marks;
        var host = new Window { Width = 1024, Height = 768, Opacity = 0, ShowInTaskbar = false, ShowActivated = false,
            Content = root.Surface() };
        RegionPicker current = root;
        using var pages = new HistoryBrowser(host,root,p => { current = p; host.Content = p.Surface(); },token);
        root.browser = pages;
        async Task Browse(int step)
        {
            pages.Browse(step);
            while (pages.Busy) await Task.Delay(10,token);
            if (current.layerWarning != null) throw new IOException(current.layerWarning);
        }
        try
        {
            host.Show();
            await Task.Delay(20,token);
            await Browse(1);
            Check(current.Browsing && !current.CanStartMedia && current.snapPixels!.GetPixel(0,0) == SKColors.Teal,
                "newest in-place history page");
            current.UseTool(PinTool.Cover);
            current.ink!.Begin(new(8,10));
            current.ink.End(new(106,44));
            using (var ocr = current.ReadSelection(current.recalled!.Value))
                Check(ocr.GetPixel(26,22) == SKColors.Black && current.snapPixels!.GetPixel(26,22) == SKColors.Teal,
                    "OCR must use composition without mutating source");
            await Browse(1);
            Check(current.ink!.Marks.Length == 0 && current.snapPixels!.GetPixel(0,0) == SKColors.White,"second page");
            current.UseTool(PinTool.Ellipse);
            current.ink.Begin(new(10,10));
            current.ink.End(new(60,60));
            await Browse(-1);
            Check(current.ink!.Marks.Single().Tool == PinTool.Cover,"first draft retained");
            await Browse(-1);
            Check(current == root && current.recalled == staged && current.ink!.Marks == marks,"desktop selection preserved");
            await Browse(1);
            await Browse(1);
            Check(current.ink!.Marks.Single().Tool == PinTool.Ellipse,"second draft retained");
            using var result = new Layers(_=>{});
            pages.Accept(result);
            Check(result.HistoryPage is { Edited:true } && result.Selected!.GetPixel(8,12) == SKColors.White,"editable result and base image");
            Check(LegacyReview.Scan(Path.Combine(Portable.Data,"history"),token).Item1.Count == 2,"browsing must not write history");
        }
        finally { host.Close(); root.ReleasePreview(); }
    }
}
