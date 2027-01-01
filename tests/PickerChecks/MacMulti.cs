using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkiaSharp;

namespace FlyPin.Desktop;

internal static partial class MacPointer
{
    [DllImport(Obj,EntryPoint="objc_msgSend")]
    private static extern double ReadGripScale(nint instance,nint selector);
    [DllImport(Obj,EntryPoint="objc_msgSend")]
    private static extern byte GripFlag(nint window,nint selector);
    [DllImport(Obj,EntryPoint="objc_msgSend")]
    private static extern nint GripSymbol(nint symbols,nint selector,nuint index);

    internal static void TraceGripStack()
    {
        // Read this synchronously inside PositionChanged, while the native
        // windowDidMove: sender can still be on the calling thread's stack.
        var symbols=Send(objc_getClass("NSThread"),sel_registerName("callStackSymbols"));
        var count=(nuint)Send(symbols,sel_registerName("count"));
        var item=sel_registerName("objectAtIndex:");
        var utf8=sel_registerName("UTF8String");
        Console.WriteLine($"MULTI native stack first negative move frames={count}");
        for (nuint i=0;i<count && i<35;i++)
            Console.WriteLine("MULTI native stack "+Marshal.PtrToStringUTF8(Send(GripSymbol(symbols,item,i),utf8)));
    }

    internal static string GripBacking(Window host)
    {
        var window=NativeWindow(host);
        var screen=Send(window,sel_registerName("screen"));
        var selector=sel_registerName("backingScaleFactor");
        var movable=GripFlag(window,sel_registerName("isMovable"));
        var background=GripFlag(window,sel_registerName("isMovableByWindowBackground"));
        return $"NSWindow={ReadGripScale(window,selector)} NSScreen={ReadGripScale(screen,selector)} "+
            $"isMovable={movable} isMovableByWindowBackground={background}";
    }

    internal static void TraceMultiLayout()
    {
        var screens=objc_getClass("NSScreen");
        var selector=sel_registerName("screensHaveSeparateSpaces");
        Console.WriteLine($"MULTI ui={Dispatcher.UIThread.CheckAccess()} responds={Responds(screens,sel_registerName("respondsToSelector:"),selector)} separate={SeparateSpaces(screens,selector)}");
        var ids=new uint[64];
        if (CGGetActiveDisplayList((uint)ids.Length,ids,out var count)!=0) throw new IOException("Display list unavailable");
        foreach (var id in ids.Take((int)count))
        {
            var b=CGDisplayBounds(id);
            var mode=CGDisplayCopyDisplayMode(id);
            if (mode==0) throw new IOException("Missing output mode "+id);
            try { Console.WriteLine($"MULTI mode {id} {b.Size.X}x{b.Size.Y} pixels={CGDisplayModeGetPixelWidth(mode)}x{CGDisplayModeGetPixelHeight(mode)}"); }
            finally { CFRelease(mode); }
        }
    }
}

internal sealed class MacMulti : Application
{
    [STAThread]
    public static int Main(string[] args)
    {
        static string? Env(string key) => Environment.GetEnvironmentVariable(key);
        if (!OperatingSystem.IsMacOS() || (args.Length != 0 && args is not ["--live-window-worker"]) || Env("GITHUB_ACTIONS") != "true" ||
            Env("RUNNER_ENVIRONMENT") != "github-hosted" || Env("FLYPIN_NATIVE_PORTRAIT") != "1" ||
            Env("HOME") is not { } home || !Path.IsPathFullyQualified(home) ||
            Path.GetDirectoryName(home) != Env("RUNNER_TEMP") || Env("CFFIXED_USER_HOME") != home ||
            !Path.GetFileName(home).StartsWith("flypin-multi-", StringComparison.Ordinal) ||
            Environment.ProcessPath != Path.Combine(home,"bin/FlyPin.Save/release/FlyPin.Save") ||
            Directory.GetCurrentDirectory() != home || !CGPreflightScreenCaptureAccess() ||
            !CGPreflightPostEventAccess()) return 2;
        if (args is ["--live-window-worker"])
        {
            if (Env("FLYPIN_MAC_MULTI_ROUTE") is not ("live" or "livefocus" or "livemulti") || !Console.IsInputRedirected || !Console.IsOutputRedirected) return 2;
            File.WriteAllText("reader.pid",Environment.ProcessId.ToString());
            return MacPointer.RunMacWindowWorker();
        }
        return AppBuilder.Configure<MacMulti>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
    }

    internal static Task Disconnect(CancellationToken token) => MacDisconnect.Run(token);

    public override void Initialize() => Styles.Add(new FluentTheme());
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime app) throw new IOException();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                DesktopTheme.Initialize(this);
                var host = new SaveWindow();
                app.MainWindow = host;
                host.ConfigureWorkbench();
                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                if (Environment.GetEnvironmentVariable("FLYPIN_MAC_MULTI_ROUTE")=="retake")
                    await host.VerifyMacRetake(stop.Token);
                else if (Environment.GetEnvironmentVariable("FLYPIN_MAC_MULTI_ROUTE")=="nudge2x")
                    await host.VerifyMacNudge(app,stop.Token);
                else if (Environment.GetEnvironmentVariable("FLYPIN_MAC_MULTI_ROUTE") is "scroll" or "edgekey")
                    await host.VerifyMacEdges(app,stop.Token);
                else if (Environment.GetEnvironmentVariable("FLYPIN_MAC_MULTI_ROUTE")=="retakecombined")
                    await host.VerifyRetakeCombined(stop.Token);
                else if (Environment.GetEnvironmentVariable("FLYPIN_MAC_MULTI_ROUTE") is "retakechange" or "retakereturn")
                    await host.VerifyRetakeChange(stop.Token);
                else if (Environment.GetEnvironmentVariable("FLYPIN_MAC_MULTI_ROUTE") is "pinchange" or "pinreturn")
                    await host.VerifyPinChange(stop.Token);
                else if (Environment.GetEnvironmentVariable("FLYPIN_MAC_MULTI_ROUTE") is "live" or "livefocus" or "livemulti")
                    await host.VerifyMacMultiLive(stop.Token);
                else await host.VerifyMacMulti(app, stop.Token);
                app.Shutdown();
            }
            catch (Exception e) { Console.Error.WriteLine(e); app.Shutdown(1); }
        });
        base.OnFrameworkInitializationCompleted();
    }

    private const string CG = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    [StructLayout(LayoutKind.Sequential)] private struct Pair { internal double X, Y; }
    [DllImport(CG)] [return:MarshalAs(UnmanagedType.I1)] private static extern bool CGPreflightScreenCaptureAccess();
    [DllImport(CG)] [return:MarshalAs(UnmanagedType.I1)] private static extern bool CGPreflightPostEventAccess();
    [DllImport(CG)] private static extern nint CGEventCreateMouseEvent(nint source,uint kind,Pair point,uint button);
    [DllImport(CG)] private static extern nint CGEventCreateKeyboardEvent(nint source,ushort key,byte down);
    [DllImport(CG)] private static extern void CGEventSetFlags(nint value,ulong flags);
    [DllImport(CG)] private static extern void CGEventSetIntegerValueField(nint value,uint field,long n);
    [DllImport(CG)] private static extern void CGEventPost(uint tap,nint value);
    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static extern void CFRelease(nint value);

    internal static async Task Mouse(uint kind,int x,int y)
    {
        var value = CGEventCreateMouseEvent(0,kind,new Pair { X=x,Y=y },0);
        if (value == 0) throw new IOException("Mouse event unavailable");
        try
        {
            CGEventSetFlags(value,0);
            if (kind != 5) CGEventSetIntegerValueField(value,1,1);
            CGEventPost(0,value);
        }
        finally { CFRelease(value); }
        await Task.Delay(95);
    }

    internal static async Task Key(Window host,ushort code,ulong modifiers = 0)
    {
        if (!host.IsVisible || !host.IsActive || !MacPointer.MultiTarget(host))
            throw new IOException("Picker is not the foreground key window");
        foreach (byte down in new byte[] { 1,0 })
        {
            var value = CGEventCreateKeyboardEvent(0,code,down);
            if (value == 0) throw new IOException("Keyboard event unavailable");
            try { CGEventSetFlags(value,modifiers); CGEventPost(0,value); }
            finally { CFRelease(value); }
            await Task.Delay(60);
        }
    }
}

internal static partial class MacPointer
{
    internal static bool MultiTarget(Window host)
    {
        var front = Send(Send(objc_getClass("NSWorkspace"),sel_registerName("sharedWorkspace")),
            sel_registerName("frontmostApplication"));
        var key = Send(Send(objc_getClass("NSApplication"),sel_registerName("sharedApplication")),
            sel_registerName("keyWindow"));
        bool own = GetInteger(front,sel_registerName("processIdentifier")) == Environment.ProcessId;
        Console.WriteLine($"MULTI foreground={own} keyWindow={key!=0 && key==NativeWindow(host)}");
        return own && key!=0 && key==NativeWindow(host);
    }
}

internal sealed partial class RegionPicker
{
    internal (PixelRect? Area,PixelSize Pixels,PixelRect? Selection,bool Combined) MultiState =>
        (physicalBounds,selectionSize,recalled,combinedDisplay);
    internal SKColor MultiPixel(int x,int y) => (snapPixels ?? throw new IOException("Missing frame")).GetPixel(x,y);
}

internal sealed partial class PinWindow
{
    internal string GripState => resizing is { } grip ? $"{grip.X},{grip.Y} down={grip.Down}" : $"idle locked={locked}";

    internal static void CheckMacGripScale()
    {
        foreach (var (start,end) in new[]{(1d,2d),(2d,1d)})
        {
            // For a 200-pixel source initially 200 points wide, the old
            // mixed-unit formula returned 140 or 440 points after +40.
            double Width(double dx)=>200*MacGripZoom(start,start,dx/200,end);
            if (Width(40)!=240 || Width(0)!=200 || Width(-300)*end!=20 || Width(2000)*end!=1600)
                throw new IOException($"Grip projection {start}x->{end}x: +40 became {Width(40)}");
        }
    }

    internal PixelRect MultiBounds()
    {
        UpdateLayout();
        var image = picture ?? throw new IOException("Missing pin image");
        return new PixelRect(image.PointToScreen(default),PixelSize.FromSize(image.Bounds.Size,MacPointer.DesktopScale(RenderScaling)));
    }
}

public partial class SaveWindow
{
    private async Task VerifyMacGrip(PixelRect primary,PixelRect side,CancellationToken token)
    {
        if (pins.Count!=0 || !workbench || IsVisible || side.Y!=0)
            throw new IOException($"Expected adjacent screens with an empty pin session: {primary} / {side}");
        PinWindow.CheckMacGripScale();
        int seam=side.X<0 ? primary.X : primary.Right;
        using var pixels=new SKBitmap(200,100,SKColorType.Bgra8888,SKAlphaType.Premul);
        for (int y=0;y<100;y++) for (int x=0;x<200;x++)
            pixels.SetPixel(x,y,y<50 ? SKColors.Red : SKColors.Blue);
        var previous=pinSession;
        try
        {
            pinSession=new PinSessionSettings(false,false);
            foreach (var (from,to,start,end) in new[]{(primary,side,1,2),(side,primary,2,1)})
            {
                if (start==1 && Environment.GetEnvironmentVariable("FLYPIN_GRIP_RETURN_ONLY")=="1") continue;
                int sign=from.X<to.X ? 1 : -1;
                var box=new PixelRect(sign>0 ? seam-212 : seam+12,148,200,100);
                var down=new PixelPoint(sign>0 ? box.Right-2 : box.X+2,box.Bottom-2);
                if (!from.Contains(box)) throw new IOException($"Grip setup outside {from}: {box}");
                PinSelection(pixels,box,[],null);
                var pin=pins.Single();
                pin.Activate();
                PixelRect Expected(int dx)=>new(sign>0 ? box.X : box.X-dx,box.Y,box.Width+dx,box.Height+dx/2);
                async Task Check(int dx,int density)
                {
                    long until=Environment.TickCount64+3000;
                    bool ScaleReady()=>density==0 ? pin.RenderScaling is 1 or 2 : pin.RenderScaling==density;
                    while (!pin.IsVisible || !pin.IsActive || !ScaleReady() || pin.MultiBounds()!=Expected(dx))
                    {
                        if (Environment.TickCount64>until)
                            throw new IOException($"Grip {start}x->{end}x dx={dx} expected={Expected(dx)}@{density} actual={pin.MultiBounds()}@{pin.RenderScaling} active={pin.IsActive} grip={pin.GripState}");
                        await Task.Delay(40,token);
                    }
                    Console.WriteLine($"MULTI grip {start}x->{end}x dx={dx} actual={pin.MultiBounds()}@{pin.RenderScaling} {MacPointer.GripBacking(pin)}");
                }
                // On a fresh runner Activate() may leave the process in the
                // background. Focus only the verified test window by click.
                await Task.Delay(250,token);
                if (!pin.IsActive && pin.IsVisible && pin.MultiBounds()==box)
                {
                    int x=box.X+box.Width/2,y=box.Y+box.Height/2;
                    await MacMulti.Mouse(5,x,y);
                    MacPointer.CheckTarget(MacPointer.PinChangeNumber(pin),true);
                    await Task.Run(async () =>
                    {
                        try { await MacMulti.Mouse(1,x,y); }
                        finally { await MacMulti.Mouse(2,x,y); }
                    },token);
                }
                await Check(0,start);
                await Task.Delay(300,token);
                await Check(0,start);
                void TraceGrip(object? _,PointerEventArgs e) =>
                    Console.WriteLine($"MULTI grip {e.RoutedEvent?.Name} at={e.GetPosition(pin)} capture={e.Pointer.Captured?.GetType().Name} state={pin.GripState} origin={pin.PointToScreen(default)} position={pin.Position}");
                bool tracedNegative=false;
                pin.PositionChanged+=(_,e)=>
                {
                    if (!tracedNegative && start==2 && e.Point.X<0 && primary.X==0 && side.X>0)
                    {
                        tracedNegative=true;
                        MacPointer.TraceGripStack();
                    }
                    Console.WriteLine($"MULTI native moved={e.Point} {MacPointer.GripBacking(pin)}");
                };
                var tunnel=Avalonia.Interactivity.RoutingStrategies.Tunnel;
                pin.AddHandler(InputElement.PointerPressedEvent,TraceGrip,tunnel,true);
                pin.AddHandler(InputElement.PointerMovedEvent,TraceGrip,tunnel,true);
                pin.AddHandler(InputElement.PointerReleasedEvent,TraceGrip,tunnel,true);
                await MacMulti.Mouse(5,down.X,down.Y);
                MacPointer.CheckTarget(MacPointer.PinChangeNumber(pin),true);
                await MacMulti.Mouse(1,down.X,down.Y);
                int moved=0;
                try
                {
                    // Cross the seam, switch the NSWindow backing by moving
                    // its majority to the other screen, then move again.
                    foreach (int dx in new[]{8,40,160,280,320})
                    {
                        moved=dx;
                        await MacMulti.Mouse(6,down.X+sign*dx,down.Y+dx/2);
                        // AppKit chooses the switch point, sometimes before
                        // the majority crosses the seam. Require the new
                        // backing before the final 40-point drag increment.
                        try { await Check(dx,dx>=280 ? end : 0); }
                        catch (IOException) when (dx==280)
                        {
                            // Query the actual displays separately. Each pair of
                            // probes belongs to the same red/blue pin and falls
                            // well inside its image, away from the shadow.
                            async Task ProbeDisplay(PixelRect area,int scale,string label)
                            {
                                using var image=await CaptureFrame(area,false,token)
                                    ?? throw new IOException("Missing grip output "+area);
                                if (image.Width!=area.Width*scale || image.Height!=area.Height*scale)
                                    throw new IOException($"Grip output {area} has wrong scale {image.Info}");
                                foreach (var (kind,rect) in new[]{("expected",Expected(dx)),("reported",pin.MultiBounds())})
                                {
                                    var visible=area.Intersect(rect);
                                    if (visible.Width<20 || visible.Height<20) continue;
                                    int x=(visible.X+visible.Width/2-area.X)*scale;
                                    var top=image.GetPixel(x,(visible.Y+10-area.Y)*scale);
                                    var bottom=image.GetPixel(x,(visible.Bottom-10-area.Y)*scale);
                                    Console.WriteLine($"MULTI exposed {label} {kind} rect={rect} output={area} owner={MacPointer.PickerOutput(pin)} top={top} bottom={bottom}");
                                }
                            }
                            await ProbeDisplay(from,start,"held-source");
                            await ProbeDisplay(to,end,"held-target");
                            // Preserve the failure, but distinguish OS backing
                            // selection from a stale Avalonia render scale.
                            foreach (int probe in new[]{280,320,440,520,560})
                            {
                                if (probe!=dx)
                                {
                                    moved=probe;
                                    await MacMulti.Mouse(6,down.X+sign*probe,down.Y+probe/2);
                                    await Task.Delay(300,token);
                                }
                                Console.WriteLine($"MULTI backing dx={probe} expected={Expected(probe)} actual={pin.MultiBounds()}@{pin.RenderScaling} {MacPointer.GripBacking(pin)}");
                            }
                            throw;
                        }
                    }
                }
                finally { await MacMulti.Mouse(2,down.X+sign*moved,down.Y+moved/2); }
                await Task.Delay(300,token);
                await Check(320,end);
                using var live=await CaptureFrame(to,false,token) ?? throw new IOException("Missing pin display");
                if (live.Width!=to.Width*end || live.Height!=to.Height*end)
                    throw new IOException($"Unexpected target backing {live.Info}");
                var final=Expected(320);
                int sampleX=(sign>0 ? final.Right-18 : final.X+18)-to.X;
                foreach (int y in new[]{final.Y+18,final.Bottom-18})
                {
                    var actual=live.GetPixel(sampleX*end,(y-to.Y)*end);
                    if (actual!=(y==final.Y+18 ? SKColors.Red : SKColors.Blue))
                        throw new IOException($"Missing resized pin at {sampleX},{y} on {to}: {actual}");
                }
                pin.ExitSession(false);
                await Task.Delay(250,token);
            }
            Console.WriteLine(Environment.GetEnvironmentVariable("FLYPIN_GRIP_RETURN_ONLY")=="1"
                ? "MULTI F04-07 grip PASS 2x->1x only, fixed opposite corner and live edge colors"
                : "MULTI F04-07 grip PASS 1x->2x and 2x->1x through real backing changes, fixed opposite corner and live edge colors");
        }
        finally
        {
            foreach (var pin in pins.ToArray()) pin.ExitSession(false);
            pinSession=previous;
        }
    }

    internal async Task VerifyMacMulti(IClassicDesktopStyleApplicationLifetime app,CancellationToken token)
    {
        var areas = DesktopCapture.Displays(Screens,false).Areas;
        var primary = areas.Single(a=>a.Position==default);
        bool seamTest=Environment.GetEnvironmentVariable("FLYPIN_MAC_MULTI_ROUTE")=="seam";
        bool mixed=seamTest && Environment.GetEnvironmentVariable("FLYPIN_SEAM_MIXED")=="1";
#if MAC_SEAM_RECORD
        var recordScreen=Environment.GetEnvironmentVariable("FLYPIN_SEAM_RECORD");
        if (!mixed || recordScreen is not ("primary" or "side") || testCaptureSource!=null ||
            testMediaSelection!=null || testRepairSelection!=null || TestRecordDialog || RecordingHost.Fixture)
            throw new IOException("Expected an isolated mixed-density recording selection");
#endif
        int sideScale=mixed ? 2 : 1;
        var side = areas.Single(a=>a.Position!=default);
        var logical=mixed && RuntimeInformation.ProcessArchitecture==Architecture.Arm64
            ? new PixelSize(800,600) : new PixelSize(390,840);
        if (areas.Length != 2 || side.Size!=logical || side.Intersects(primary) ||
            (seamTest && (side.X<0 ? side.Right!=primary.X : side.X!=primary.Right)))
            throw new IOException($"Unexpected layout {primary} / {side}");
        if (seamTest) MacPointer.TraceMultiLayout();
        if (mixed && Environment.GetEnvironmentVariable("FLYPIN_SEAM_PIN_GRIP")=="1")
        {
            await VerifyMacGrip(primary,side,token);
            return;
        }
        var combined = MacPointer.CombinedFrame(areas);
        Console.WriteLine($"MULTI CG primary={primary} portrait={side} combined={combined?.ToString() ?? "unavailable"}");
        var patch = new Grid { ColumnDefinitions=new("*,*"), RowDefinitions=new("*,*") };
        for (int i=0;i<4;i++)
        {
            var block = new Border { Background = new IBrush[] { Brushes.Red,Brushes.Blue,Brushes.Lime,Brushes.Gold }[i] };
            Grid.SetColumn(block,i%2);
            Grid.SetRow(block,i/2);
            patch.Children.Add(block);
        }
        // A native detail band crosses both halves of the secondary window.
        // Uniform swatches alone cannot expose a 2x -> 1x -> 2x round trip.
        Bitmap MakeDetail()
        {
            // One native backing image fixes the phase of all four samples
            // relative to the 390x440 test window, without Grid positioning.
            using var bitmap=new SKBitmap(780,880,SKColorType.Bgra8888,SKAlphaType.Premul);
            SKColor[] colors=[SKColors.Red,SKColors.Blue,SKColors.Lime,SKColors.Gold];
            for (int y=0;y<880;y++) for (int x=0;x<780;x++)
            {
                var color=y>=364 && y<434
                    ? new SKColor((byte)(x*67%251),(byte)(y*103%251),(byte)((x+y)*29%251))
                    : colors[y/440*2+x/390];
                bitmap.SetPixel(x,y,color);
            }
            return new Bitmap(Avalonia.Platform.PixelFormat.Bgra8888,Avalonia.Platform.AlphaFormat.Premul,
                bitmap.GetPixels(),new PixelSize(780,880),new Vector(96,96),bitmap.RowBytes);
        }
        using var detail=mixed ? MakeDetail() : null;
        Control content=patch;
        if (detail!=null)
        {
            // Keep the source in raw pixels. Apply backing scale only at the destination.
            content=new Image { Source=detail,Stretch=Stretch.Fill };
            RenderOptions.SetBitmapInterpolationMode(content,BitmapInterpolationMode.None);
        }
        int patchX=side.X<0 ? side.Width-390 : 0;
        var pattern = new Window { Title="Mac secondary pixels", WindowDecorations=WindowDecorations.None,
            WindowStartupLocation=WindowStartupLocation.Manual, Position=new(side.X+patchX,side.Y+128),
            Width=390,Height=440,CanResize=false,Content=content };
        Window? primaryPattern=null;
        Window? Selector() => app.Windows.SingleOrDefault(w=>w.Title=="选择截图区域" && w.IsVisible);
        async Task Wait(Func<bool> ready,string phase)
        {
            long deadline = Environment.TickCount64+8500;
            while (!ready())
            {
                if (Environment.TickCount64 > deadline)
                    throw new IOException($"{phase} selector={Selector()?.Position} active={Selector()?.IsActive} " +
                        $"capturing={capturing} pins={pins.Count} status={Message.Text}");
                await Task.Delay(40,token);
            }
        }
        async Task<(Window Host,RegionPicker Picker)> Picker(PixelRect area,Window? prior=null)
        {
            await Wait(()=>Selector() is { IsActive:true,ClientSize.Width:>300 } w && w!=prior,"open "+area);
            await Task.Delay(250,token);
            var host = Selector()!;
            var p = host.GetVisualDescendants().OfType<RegionPicker>().Single();
            host.AddHandler(Avalonia.Input.InputElement.KeyDownEvent, (_, e) =>
                Console.WriteLine($"MULTI picker key={e.Key} modifiers={e.KeyModifiers} handled={e.Handled}"),
                Avalonia.Interactivity.RoutingStrategies.Tunnel,true);
            var state = p.MultiState;
            var physical = new PixelRect(host.PointToScreen(default),PixelSize.FromSize(host.ClientSize,1));
            Console.WriteLine($"MULTI selector={physical} display={state.Area} frame={state.Pixels} scale={host.RenderScaling}");
            if (seamTest)
                foreach (var overlay in app.Windows.Where(w=>w.IsVisible && w.Title=="跨屏取景"))
                    Console.WriteLine($"MULTI mirror={overlay.PointToScreen(default)}/{overlay.ClientSize} active={overlay.IsActive}");
            if (state.Area != area || (!seamTest && physical != area) || state.Combined != (area==DesktopCapture.Combined(areas)))
                throw new IOException("Wrong selector screen "+area);
            return (host,p);
        }
        async Task Drag(RegionPicker p,PixelRect box,PixelRect local)
        {
            bool reverse=Environment.GetEnvironmentVariable("FLYPIN_SEAM_REVERSE")=="1";
            int from=seamTest && (side.X>0)!=reverse ? box.X : box.Right;
            if (seamTest) Console.WriteLine($"MULTI reverse={reverse} from={from},{box.Bottom}");
            int to=from==box.X ? box.Right : box.X;
#if MAC_SEAM_RECORD
            foreach (var window in app.Windows.Where(w=>w.IsVisible && (w.Title=="跨屏取景" || w==Selector())))
            {
                void TracePointer(object? sender,Avalonia.Input.PointerEventArgs e) =>
                    Console.WriteLine($"MULTI drag {window.Title} {e.RoutedEvent?.Name} at {e.GetPosition(window)} capture={e.Pointer.Captured?.GetType().Name} active={window.IsActive}");
                var route=Avalonia.Interactivity.RoutingStrategies.Tunnel;
                window.AddHandler(Avalonia.Input.InputElement.PointerPressedEvent,TracePointer,route,true);
                window.AddHandler(Avalonia.Input.InputElement.PointerMovedEvent,TracePointer,route,true);
                window.AddHandler(Avalonia.Input.InputElement.PointerReleasedEvent,TracePointer,route,true);
                window.Activated+=(_,_)=>Console.WriteLine($"MULTI drag activate {window.Title}");
            }
            p.PointerCaptureLost+=(_,_)=>Console.WriteLine("MULTI drag picker lost capture");
#endif
            await MacMulti.Mouse(5,from,box.Bottom);
            await MacMulti.Mouse(1,from,box.Bottom);
            try
            {
                await MacMulti.Mouse(6,box.X+box.Width/2,box.Y+box.Height/2);
                await MacMulti.Mouse(6,to,box.Y);
            }
            finally { await MacMulti.Mouse(2,to,box.Y); }
            await Task.Delay(180,token);
            if (p.MultiState.Selection != local) throw new IOException($"drag={box} expected={local} got={p.MultiState}");
        }
        bool shown=false;
        Opened+=(_,_)=>shown=true;
        try
        {
            if (seamTest)
            {
                // Keep both halves of the seam deterministic. A stripe and
                // the secondary's horizontal swatch edge catch x/y shifts.
                var main=new Grid { Background=Brushes.Cyan };
                main.Children.Add(new Border { Width=5, Background=Brushes.White, Margin=new Thickness(19,0),
                    HorizontalAlignment=side.X<0 ? Avalonia.Layout.HorizontalAlignment.Left : Avalonia.Layout.HorizontalAlignment.Right });
                primaryPattern=new Window { Title="Mac primary pixels", WindowDecorations=WindowDecorations.None,
                    WindowStartupLocation=WindowStartupLocation.Manual, Position=new(side.X<0 ? 0 : primary.Right-390,side.Y+128),
                    Width=390, Height=440, CanResize=false, Content=main };
                primaryPattern.Show();
            }
            pattern.Show();
            pattern.Activate();
            await MacMulti.Mouse(5,primary.Width/2,primary.Height/2);
            await Task.Delay(mixed ? 1000 : 500,token);
            var displays = DesktopCapture.Displays(Screens,out var cursor);
            if (displays.Areas[displays.Current]!=primary) throw new IOException($"Expected primary cursor, got {cursor}");
            using var reference = await CaptureFrame(side,false,token) ?? throw new IOException("No portrait capture");
            SKColor Swatch(int x,int y)=>reference.GetPixel((patchX+x)*sideScale,y*sideScale);
            Console.WriteLine($"MULTI pattern window={pattern.Position}/{pattern.ClientSize} content={content.Bounds} backing={pattern.RenderScaling} values={Swatch(105,250)} {Swatch(258,250)} {Swatch(105,410)} {Swatch(258,410)}");
            if (reference.Width!=side.Width*sideScale || reference.Height!=side.Height*sideScale ||
                new[] { Swatch(105,250),Swatch(258,250),Swatch(105,410),Swatch(258,410) }.Distinct().Count()!=4)
                throw new IOException($"Expected four screen swatches on {side} got {reference.Width}x{reference.Height} at {pattern.Position}");
            if (mixed)
            {
                int x=(side.X<0 ? side.Width-40 : 40)*2, y=332*2;
                Console.WriteLine($"MULTI Retina detail {x},{y} {reference.GetPixel(x,y)} {reference.GetPixel(x+1,y)} {reference.GetPixel(x,y+1)} {reference.GetPixel(x+1,y+1)} client={pattern.ClientSize}");
                if (new[]{reference.GetPixel(x,y),reference.GetPixel(x+1,y),reference.GetPixel(x,y+1),
                    reference.GetPixel(x+1,y+1)}.Distinct().Count()!=4)
                    throw new IOException($"Missing Retina detail at {x},{y} window={pattern.Position}@{pattern.RenderScaling}");
            }
            if (!seamTest)
            {
                var session = Capture(cancel:token);
                var first = await Picker(combined==null ? primary : DesktopCapture.Combined(areas));
                // Shape-enabled screenshot mode reserves plain Tab for the next
                // shape. The in-app switcher uses physical Control, not Command.
                await MacMulti.Key(first.Host,48,1UL<<18);
                var portrait = await Picker(side,first.Host);
                if (portrait.Picker.MultiState.Pixels!=side.Size) throw new IOException("Portrait scale changed");
                var local = new PixelRect(3,260,307,173);
                var box = new PixelRect(side.X+local.X,side.Y+local.Y,local.Width,local.Height);
                for (int y=local.Y;y<local.Bottom;y++) for (int x=local.X;x<local.Right;x++)
                    if (reference.GetPixel(x,y)!=portrait.Picker.MultiPixel(x,y)) throw new IOException($"Frozen frame mismatch {x},{y}");
                await Drag(portrait.Picker,box,local);
                Console.WriteLine($"MULTI F01-03 Ctrl+Tab switched primary to portrait, absolute={box} local={local} 53111 pixels");
                if (combined == null)
                    Console.WriteLine("MULTI F01-03 partial, unified picker unavailable under current Spaces/scale configuration");
                await MacMulti.Key(portrait.Host,17,1UL<<20);
                await Wait(()=>session.IsCompleted,"Cmd+T");
                await session;
                await Wait(()=>pins.Count==1 && pins.Single().IsVisible && pins.Single().ClientSize.Width>0,"pin");
                await MacMulti.Mouse(5,primary.Width/2,primary.Height/2);
                pattern.Hide();
                await Task.Delay(450,token);
                var pin = pins.Single();
                if (pin.MultiBounds()!=box || !pin.Topmost || pin.Owner!=null || shown || IsVisible || source!=null ||
                    pinEditor!=null || app.Windows.Any(w=>w!=pin && w.IsVisible && w.Opacity>0))
                    throw new IOException($"Expected pin={box} actual={pin.MultiBounds()} outer={pin.Position} topmost={pin.Topmost} editor={shown}");
                using var image = SKBitmap.Decode(pin.ExportSnapshot(PinOutput.Original).Png);
                if (image.Width!=box.Width || image.Height!=box.Height) throw new IOException("Pin resized");
                for (int y=0;y<image.Height;y++) for (int x=0;x<image.Width;x++)
                    if (reference.GetPixel(local.X+x,local.Y+y)!=image.GetPixel(x,y)) throw new IOException($"Pin pixel mismatch {x},{y}");
                using var live = await CaptureFrame(side,false,token) ?? throw new IOException("No live image");
                foreach (int x in new[]{105,258}) foreach (int y in new[]{280,410})
                    if (live.GetPixel(x,y)!=reference.GetPixel(x,y)) throw new IOException($"Display pixel mismatch {x},{y}");
                Console.WriteLine($"MULTI F04-01 PASS Cmd+T topmost={pin.MultiBounds()} 53111 original pixels, four live swatches, editor hidden");
                pin.ExitSession(false);
            }
            else if (combined==null)
                throw new IOException("No unified overlay available with this Spaces layout or scale");
            if (combined is { } frame)
            {
                pattern.Show();
                await Task.Delay(450,token);
                using var primarySource=seamTest ? await CaptureFrame(primary,false,token)
                    ?? throw new IOException("No primary reference") : null;
#if MAC_SEAM_RECORD
                // Observe the actual handoff immediately before RecordingToolbar.Run.
                // Only component availability and device enumeration use the
                // existing dialog fixture. No worker starts in this scenario.
                var display=recordScreen=="primary" ? primary : side;
                var original=recordScreen=="primary" ? primarySource! : reference;
                int density=display==primary ? 1 : 2;
                bool leftEdge=display==primary ? side.X<0 : side.X>0;
                var box=new PixelRect(leftEdge ? display.X+8 : display.Right-224,display.Y+226,216,148);
                var desktop=DesktopCapture.Combined(areas);
                var picked=new PixelRect((box.X-desktop.X)*2,(box.Y-desktop.Y)*2,box.Width*2,box.Height*2);
                var local=new PixelRect((box.X-display.X)*density,(box.Y-display.Y)*density,
                    box.Width*density,box.Height*density);
                int visits=0;
                TestRecordDialog=true;
                testRepairSelection=(input,screen,crop)=>
                {
                    Console.WriteLine($"MULTI record handoff display={screen} pixels={input.Width}x{input.Height} crop={crop}");
                    if (++visits!=1 || screen!=display || crop!=local ||
                        input.Width!=original.Width || input.Height!=original.Height)
                        throw new IOException($"Expected {display} @{density}x crop={local}");
                    for (int y=crop.Y;y<crop.Bottom;y++) for (int x=crop.X;x<crop.Right;x++)
                        if (input.GetPixel(x,y)!=original.GetPixel(x,y))
                            throw new IOException($"Recording preview shifted at {x},{y}");
                };
                var operation=Capture(cancel:token);
                var picker=await Picker(desktop);
                if (picker.Picker.MultiState.Pixels!=new PixelSize(desktop.Width*2,desktop.Height*2))
                    throw new IOException("Missing mixed-density combined frame");
                await Drag(picker.Picker,box,picked);
                await MacMulti.Key(picker.Host,5); // G
                RecordingOptions? Dialog()=>app.Windows.OfType<RecordingOptions>().SingleOrDefault(w=>w.IsVisible);
                await Wait(()=>operation.IsCompleted || Dialog() is { IsActive:true },"recording options");
                if (operation.IsCompleted) await operation;
                await Task.Delay(350,token);
                var dialog=Dialog() ?? throw new IOException($"No recording options after G: {Message.Text}");
                var buttons=dialog.GetVisualDescendants().OfType<Button>().Where(b=>b.IsEffectivelyVisible &&
                    b.IsEffectivelyEnabled && (b.IsDefault || b.IsCancel)).ToArray();
                if (visits!=1 || Selector()!=null || app.Windows.Any(w=>w.IsVisible && w.Title=="跨屏取景") ||
                    dialog.Source!=0 || dialog.Camera!=null || !buttons.Any(b=>b.IsDefault && b.Content is "开始录制") ||
                    !buttons.Any(b=>b.IsCancel && b.Content is "取消"))
                    throw new IOException($"Incomplete recording options at {dialog.Position} buttons={buttons.Length}");
                foreach (var button in buttons)
                {
                    // FitControls puts the content in a Viewbox on narrow displays.
                    // Both corners need the same transform into screen points.
                    var end=button.PointToScreen(new Point(button.Bounds.Width,button.Bounds.Height));
                    var bounds=new PixelRect(button.PointToScreen(default),end);
                    Console.WriteLine($"MULTI record action {button.Name} screen={bounds} layout={button.Bounds.Size}");
                    if (bounds.Width<=0 || bounds.Height<=0 ||
                        dialog.InputHitTest(dialog.PointToClient(bounds.Center)) is not Visual hit ||
                        (hit!=button && !hit.GetVisualAncestors().Contains(button)))
                        throw new IOException($"Recording action {button.Name} not hittable at {bounds.Center}");
                    if (!areas.Any(a=>a.Contains(bounds)) || display.Width<455 && !display.Contains(bounds))
                        throw new IOException($"Recording action {button.Name} outside screen: {bounds}");
                }
                Console.WriteLine($"MULTI G opened options at {dialog.Position} size={dialog.ClientSize} target={box}");
                await MacMulti.Key(dialog,53); // Escape
                await operation.WaitAsync(token);
                if (Dialog()!=null || capturing || visits!=1 || pins.Count!=0 || source!=null)
                    throw new IOException("Recording options did not cancel cleanly");

                // Separately exercise the projection used after confirmation.
                // The source is our own test window, so no external identity is bound.
                var nativeSize=new PixelSize(original.Width,original.Height);
                var anchor=new ReviewAnchor(desktop,frame,picked,ReviewAnchor.CurrentBackend);
                var projected=ResolveRecordingRegion(anchor,areas,display,nativeSize,local,null,null);
                var layout=RecordingToolbar.Layout(display,nativeSize,projected,1);
                if (projected!=local || layout.Actual!=box)
                    throw new IOException($"Recording projection changed {box} to {layout.Actual} ({projected})");
                if (layout.Placement is { } point)
                {
                    var controls=new PixelRect(point,new PixelSize(RecordingControlsWin.Width,RecordingControlsWin.Height));
                    if (!display.Contains(controls) || controls.Intersects(box))
                        throw new IOException($"Unexpected control bar geometry {controls} for {box}");
                }
                else if (display.Width>=RecordingControlsWin.Width)
                    throw new IOException($"Unexpected compact controls on {display}");
                Console.WriteLine($"MULTI F09-09 options PASS {recordScreen} G/Esc @{density}x crop={local} "+
                    $"projection={layout.Actual} calculated bar={layout.Placement?.ToString() ?? "compact"}");
#else
                var next = Capture(cancel:token);
                var area = DesktopCapture.Combined(areas);
                var both = await Picker(area);
                int seam = side.X<0 ? primary.X : primary.Right;
                int scale = frame.Width/area.Width;
                var cross = new PixelRect(seam-80,Math.Max(side.Y,primary.Y)+(seamTest ? 260 : 240),160,108);
                var expected = new PixelRect((cross.X-area.X)*scale,(cross.Y-area.Y)*scale,160*scale,108*scale);
                if (!both.Picker.MultiState.Combined || both.Picker.MultiState.Pixels!=frame) throw new IOException("No combined frame");
                await Drag(both.Picker,cross,expected);
                if (seamTest && (!both.Host.IsActive || !MacPointer.MultiTarget(both.Host)))
                    throw new IOException("Secondary display drag stole picker focus");
                var pixels=new SKColor[expected.Width*expected.Height];
                bool painted=true;
                if (primarySource!=null)
                {
                    if (frame!=new PixelSize(area.Width*sideScale,area.Height*sideScale) ||
                        primarySource.Width!=primary.Width || primarySource.Height!=primary.Height)
                        throw new IOException($"Expected 1x primary and {sideScale}x combined frame, got {primarySource.Info} / {frame}");
                    await MacMulti.Mouse(5,primary.Width/2,primary.Height/2);
                    long started=Environment.TickCount64;
                    await Task.Delay(320,token);
                    // Read the compositor output, never the picker's backing
                    // bitmap. Check each display even if the other looks good.
                    static int Delta(SKColor a,SKColor b)=>Math.Max(Math.Abs(a.Red-b.Red),
                        Math.Max(Math.Abs(a.Green-b.Green),Math.Abs(a.Blue-b.Blue)));
                    // Capture both displays in the same pass. Keep the first
                    // sample in the log so delayed rendering remains visible.
                    for (int pass=1;pass<=3;pass++)
                    {
                        if (pass>1) await Task.Delay(pass==2 ? 650 : 1100,token);
                        painted=true;
                        Console.WriteLine($"MULTI seam sample {pass} after {Environment.TickCount64-started}ms");
                        foreach (var (display,original) in new[]{(primary,primarySource),(side,reference)})
                        {
                            using var live=await CaptureFrame(display,false,token) ?? throw new IOException("No displayed picker");
                            int native=display==side ? sideScale : 1;
                            if (live.Width!=display.Width*native || live.Height!=display.Height*native)
                                throw new IOException($"Display changed {display} -> {live.Width}x{live.Height}");
                            var part=cross.Intersect(display);
                            if (part.Width!=80 || part.Height!=108) throw new IOException($"Bad seam coverage {part}");
                            SKColor At(SKBitmap image,int x,int y)=>image.GetPixel((x-display.X)*native,(y-display.Y)*native);
                            // Build the oracle from the independent captures. Repeat each
                            // primary pixel in a 2x2 block and retain every Retina pixel.
                            for (int y=0;y<expected.Height;y++)
                                for (int x=(part.X-cross.X)*scale;x<(part.Right-cross.X)*scale;x++)
                                    pixels[y*expected.Width+x]=original.GetPixel((cross.X-display.X)*native+x*native/scale,
                                        (cross.Y-display.Y)*native+y*native/scale);
                            int inner=0,masked=0,line=0;
                            for (int x=part.X+12;x<part.Right-12;x++)
                            {
                                for (int j=0;j<8;j++)
                                {
                                    int y=part.Y+32+j;
                                    if (Delta(At(live,x,y),At(original,x,y))<=12) inner++;
                                    y=part.Y-52+j;
                                    var before=At(original,x,y);
                                    var after=At(live,x,y);
                                    if (Math.Max(before.Red,Math.Max(before.Green,before.Blue))-
                                        Math.Max(after.Red,Math.Max(after.Green,after.Blue))>=24) masked++;
                                }
                                // The two-pixel accent straddles the top edge.
                                int edge=(part.Y-display.Y)*native;
                                for (int y=edge-1;y<=edge;y++)
                                {
                                    var color=live.GetPixel((x-display.X)*native,y);
                                    if (Delta(color,new SKColor(124,238,192))<=22 ||
                                        Delta(color,new SKColor(20,104,79))<=22) { line++; break; }
                                }
                            }
                            Console.WriteLine($"MULTI F01-03 visible {part} native={native}x original={inner}/448 shade={masked}/448 border={line}/56 "+
                                $"source={At(original,part.X+40,part.Y+32)} live={At(live,part.X+40,part.Y+32)} "+
                                $"mask={At(live,part.X+40,part.Y-48)} edge={At(live,part.X+40,part.Y)}");
                            painted &= inner==448 && masked==448 && line==56;
                        }
                        if (painted) break;
                    }
                    if (pixels.Take(expected.Width).Distinct().Count()<3 ||
                        pixels.AsSpan(0,expected.Width).SequenceEqual(pixels.AsSpan(expected.Width*100*scale,expected.Width)))
                        throw new IOException("Seam reference missing primary stripe or secondary color transition");
                }
                else
                    for (int y=0;y<expected.Height;y++) for (int x=0;x<expected.Width;x++)
                        pixels[y*expected.Width+x]=both.Picker.MultiPixel(expected.X+x,expected.Y+y);
                await MacMulti.Key(both.Host,36);
                await next.WaitAsync(token);
                using var read=await Clipboard!.TryGetBitmapAsync() ?? throw new IOException("No cross-display copy");
                using var stream=new MemoryStream();
                read.Save(stream,new PngBitmapEncoderOptions());
                using var copy=SKBitmap.Decode(stream.ToArray());
                if (copy.Width!=expected.Width || copy.Height!=expected.Height)
                    throw new IOException("Combined clipboard size changed");
                for (int y=0;y<expected.Height;y++) for (int x=0;x<expected.Width;x++)
                    if (copy.GetPixel(x,y)!=pixels[y*expected.Width+x])
                        throw new IOException($"Combined clipboard mismatch {x},{y}: {copy.GetPixel(x,y)} != {pixels[y*expected.Width+x]}");
                if (seamTest && (shown || IsVisible || pins.Count!=0 ||
                    app.Windows.Any(w=>w.IsVisible && (w.Title is "跨屏取景" or "选择截图区域"))))
                    throw new IOException("Enter left a picker, pin or editor open");
                if (!painted) throw new IOException($"Enter copied {pixels.Length} source pixels but displayed seam overlay is incomplete");
                // Reverse runs isolate the secondary-to-primary gesture.
                if (mixed && primarySource!=null && Environment.GetEnvironmentVariable("FLYPIN_SEAM_REVERSE")!="1")
                {
                    // An ordinary crop confined to the low-density screen must
                    // retain native pixels while R remembers the desktop region.
                    var box=new PixelRect(side.X<0 ? 8 : primary.Right-128,260,120,108);
                    var region=new PixelRect((box.X-area.X)*scale,(box.Y-area.Y)*scale,box.Width*scale,box.Height*scale);
                    var capture=Capture(cancel:token);
                    var again=await Picker(area);
                    await Drag(again.Picker,box,region);
                    await MacMulti.Key(again.Host,36);
                    await capture.WaitAsync(token);
                    using var native=await Clipboard!.TryGetBitmapAsync() ?? throw new IOException("Missing native primary crop");
                    using var saved=new MemoryStream();
                    native.Save(saved,new PngBitmapEncoderOptions());
                    using var actual=SKBitmap.Decode(saved.ToArray());
                    if (actual.Width!=box.Width || actual.Height!=box.Height)
                        throw new IOException($"Low-density crop enlarged: {actual.Info}");
                    for (int y=0;y<box.Height;y++) for (int x=0;x<box.Width;x++)
                        if (actual.GetPixel(x,y)!=primarySource.GetPixel(box.X+x,box.Y+y))
                            throw new IOException($"Primary crop shifted at {x},{y}");
                    var space=new RegionSpace(area,frame,areas,ReviewAnchor.CurrentBackend);
                    if (!RegionHistory.Load(Portable.Data,space).Areas.Contains(region))
                        throw new IOException($"Primary selection not remembered in combined pixels {region}");
                    Console.WriteLine($"MULTI F01-03 1x native copy {box}, history {region} exact");
                }
                Console.WriteLine($"MULTI F01-03 cross-display drag={cross} pixels={expected} primary=1x secondary={sideScale}x output={scale}x Enter copy={pixels.Length}");
#endif
            }
        }
        finally
        {
#if MAC_SEAM_RECORD
            TestRecordDialog=false;
            testRepairSelection=null;
#endif
            pendingSelection?.Cancel();
            foreach (var pin in pins.ToArray()) pin.ExitSession(false);
            pattern.Close();
            primaryPattern?.Close();
        }
    }
}
