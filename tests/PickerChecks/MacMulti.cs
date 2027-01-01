using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkiaSharp;

namespace FlyPin.Desktop;

internal static partial class MacPointer
{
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
    internal PixelRect MultiBounds()
    {
        UpdateLayout();
        var image = picture ?? throw new IOException("Missing pin image");
        return new PixelRect(image.PointToScreen(default),PixelSize.FromSize(image.Bounds.Size,MacPointer.DesktopScale(RenderScaling)));
    }
}

public partial class SaveWindow
{
    internal async Task VerifyMacMulti(IClassicDesktopStyleApplicationLifetime app,CancellationToken token)
    {
        var areas = DesktopCapture.Displays(Screens,false).Areas;
        var primary = areas.Single(a=>a.Position==default);
        var side = areas.Single(a=>a.Width==390 && a.Height==840);
        if (areas.Length != 2 || side == primary || side.Intersect(primary).Width > 0)
            throw new IOException("Unexpected layout");
        if (Environment.GetEnvironmentVariable("FLYPIN_MAC_MULTI_ROUTE")=="seam") MacPointer.TraceMultiLayout();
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
        var pattern = new Window { Title="Mac secondary pixels", WindowDecorations=WindowDecorations.None,
            WindowStartupLocation=WindowStartupLocation.Manual, Position=new(side.X,side.Y+128),
            Width=390,Height=440,CanResize=false,Content=patch };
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
            if (state.Area != area || physical != area || state.Combined != (area==DesktopCapture.Combined(areas)))
                throw new IOException("Wrong selector screen "+area);
            return (host,p);
        }
        async Task Drag(RegionPicker p,PixelRect box,PixelRect local)
        {
            await MacMulti.Mouse(5,box.Right,box.Bottom);
            await MacMulti.Mouse(1,box.Right,box.Bottom);
            try
            {
                await MacMulti.Mouse(6,box.X+box.Width/2,box.Y+box.Height/2);
                await MacMulti.Mouse(6,box.X,box.Y);
            }
            finally { await MacMulti.Mouse(2,box.X,box.Y); }
            await Task.Delay(180,token);
            if (p.MultiState.Selection != local) throw new IOException($"drag={box} expected={local} got={p.MultiState}");
        }
        bool shown=false;
        Opened+=(_,_)=>shown=true;
        try
        {
            pattern.Show();
            pattern.Activate();
            await MacMulti.Mouse(5,primary.Width/2,primary.Height/2);
            await Task.Delay(500,token);
            var displays = DesktopCapture.Displays(Screens,out var cursor);
            if (displays.Areas[displays.Current]!=primary) throw new IOException($"Expected primary cursor, got {cursor}");
            using var reference = await CaptureFrame(side,false,token) ?? throw new IOException("No portrait capture");
            if (reference.Width!=390 || reference.Height!=840 ||
                new[] { reference.GetPixel(105,250), reference.GetPixel(258,250), reference.GetPixel(105,410),
                        reference.GetPixel(258,410) }.Distinct().Count()!=4)
                throw new IOException($"Expected four screen swatches on {side} got {reference.Width}x{reference.Height} at {pattern.Position}");
            if (Environment.GetEnvironmentVariable("FLYPIN_MAC_MULTI_ROUTE")!="seam")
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
                var next = Capture(cancel:token);
                var area = DesktopCapture.Combined(areas);
                var both = await Picker(area);
                int seam = side.X<0 ? primary.X : primary.Right;
                int scale = frame.Width/area.Width;
                var cross = new PixelRect(seam-80,Math.Max(side.Y,primary.Y)+240,160,108);
                var expected = new PixelRect((cross.X-area.X)*scale,(cross.Y-area.Y)*scale,160*scale,108*scale);
                if (!both.Picker.MultiState.Combined || both.Picker.MultiState.Pixels!=frame) throw new IOException("No combined frame");
                await Drag(both.Picker,cross,expected);
                var pixels=new SKColor[expected.Width*expected.Height];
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
                        throw new IOException($"Combined clipboard mismatch {x},{y}");
                Console.WriteLine($"MULTI F01-03 cross-display drag={cross} pixels={expected} same-scale={scale}");
            }
        }
        finally
        {
            pendingSelection?.Cancel();
            foreach (var pin in pins.ToArray()) pin.ExitSession(false);
            pattern.Close();
        }
    }
}
