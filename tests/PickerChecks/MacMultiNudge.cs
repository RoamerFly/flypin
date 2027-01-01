using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using SkiaSharp;
using System.Runtime.InteropServices;

namespace FlyPin.Desktop;

internal static partial class MacPointer
{
    [DllImport(Obj, EntryPoint="objc_msgSend")]
    private static extern double MultiBackingScale(nint obj,nint selector);
    internal static double RetinaBacking(Window window) =>
        MultiBackingScale(NativeWindow(window),sel_registerName("backingScaleFactor"));
}

internal sealed partial class RegionPicker
{
    internal (PixelPoint Point,string? Hex,string? Rgb,bool Local,Point Position) RetinaSample() =>
        (SamplePoint(ContentRect(),image.PixelSize),CursorColor(),CursorColor(true),virtualFrom.HasValue,cursor);
}

public partial class SaveWindow
{
    internal async Task VerifyMacNudge(IClassicDesktopStyleApplicationLifetime app,CancellationToken token)
    {
        var displays = DesktopCapture.Displays(Screens,false).Areas;
        var side = displays.Single(a=>a.Position!=default);
        var logical=RuntimeInformation.ProcessArchitecture==Architecture.Arm64 ? new PixelSize(800,600) : new PixelSize(390,840);
        var pixels=new PixelSize(2*logical.Width,2*logical.Height);
        if (side.Size!=logical) throw new IOException("Unexpected virtual display "+side);
        var main = displays.Single(a=>a.Position==default);
        string layout = string.Join(" ",Screens.All.Select(s=>$"{s.Bounds}@{s.Scaling}"));
        Console.WriteLine($"MULTI screen layout {layout}");
        // Avalonia Screen.Scaling describes desktop coordinates in points
        // on macOS. Check the actual window backing when it has been mapped.
        var desktop=DesktopCapture.Combined(displays);
        var frame=new PixelSize(2*desktop.Width,2*desktop.Height);
        var origin=MacPointer.DisplayPixels(desktop,frame,side).Position;
        if (displays.Length!=2 || main.Intersects(side) || MacPointer.CombinedFrame(displays,out var low)!=frame ||
            low.Length!=1 || low[0]!=main ||
            !Screens.All.Any(s=>s.Bounds==side) || !Screens.All.Any(s=>s.Bounds==main))
            throw new IOException("Expected a mixed 1x and 2x desktop");
        // An opaque image with different neighbours on both axes. The
        // comparison uses a separate WindowServer capture before selection.
        using var sourcePixels = new SKBitmap(560,680,SKColorType.Bgra8888,SKAlphaType.Premul);
        for (int y=0;y<680;y++) for (int x=0;x<560;x++)
            sourcePixels.SetPixel(x,y,new SKColor((byte)(x*67%251),(byte)(y*103%251),(byte)((x+y)*29%251)));
        using var bitmap = new Bitmap(Avalonia.Platform.PixelFormat.Bgra8888,Avalonia.Platform.AlphaFormat.Premul,
            sourcePixels.GetPixels(),new PixelSize(560,680),new Vector(192,192),sourcePixels.RowBytes);
        var image = new Image { Source=bitmap,Stretch=Stretch.Fill };
        RenderOptions.SetBitmapInterpolationMode(image,BitmapInterpolationMode.None);
        var window = new Window { Title="Retina source",WindowDecorations=WindowDecorations.None,
            WindowStartupLocation=WindowStartupLocation.Manual,Position=new(side.X+50,side.Y+180),
            Width=280,Height=340,CanResize=false,Content=image };
        async Task Wait(Func<bool> ready,string reason)
        {
            long until=Environment.TickCount64+7000;
            while (!ready())
            {
                if (Environment.TickCount64>until) throw new IOException($"{reason} {Message.Text}");
                await Task.Delay(40,token);
            }
        }
        try
        {
            window.Show();
            window.Activate();
            await Task.Delay(550,token);
            var start=new PixelPoint(side.X+178,side.Y+325);
            await MacMulti.Mouse(5,start.X-15,start.Y);
            var active=DesktopCapture.Displays(Screens,out var cursor);
            double backing=MacPointer.RetinaBacking(window);
            Console.WriteLine($"MULTI test window={window.Position} RenderScaling={window.RenderScaling} backing={backing}");
            if (active.Areas[active.Current]!=side || window.RenderScaling!=2 || backing!=2)
                throw new IOException($"Wrong screen cursor={cursor} scale={window.RenderScaling}");
            using var reference=await CaptureFrame(side,false,token) ?? throw new IOException("Missing retina reference");
            Console.WriteLine($"MULTI reference={reference.Width}x{reference.Height} pattern={window.Position} cursor={cursor}");
            if (reference.Width!=pixels.Width || reference.Height!=pixels.Height) throw new IOException("Capture lost native pixels");
            var capture=Capture(cancel:token);
            Window? Selector()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="选择截图区域");
            await Wait(()=>Selector() is { IsActive:true,ClientSize.Width:>300 } || capture.IsCompleted,"picker timeout");
            if (capture.IsCompleted) await capture;
            var host=Selector() ?? throw new IOException("No picker");
            await Task.Delay(280,token);
            var p=host.GetVisualDescendants().OfType<RegionPicker>().Single();
            double pickerBacking=MacPointer.RetinaBacking(host);
            double rendering=host.RenderScaling;
            Console.WriteLine($"MULTI picker {p.MultiState} origin={host.PointToScreen(default)} scale={host.RenderScaling} backing={pickerBacking}");
            if (p.MultiState.Area!=desktop || p.MultiState.Pixels!=frame || !p.MultiState.Combined ||
                host.PointToScreen(default)!=desktop.Position ||
                !app.Windows.Any(w=>w.IsVisible && w.Title=="跨屏取景" && MacPointer.RetinaBacking(w)==2))
                throw new IOException("Bad mixed-scale selector transform");
            await MacMulti.Mouse(5,start.X,start.Y);
            var samples=new List<string>();
            var colors=new HashSet<string>();
            void Check(string label,int x,int y,bool local,PixelPoint actualPointer)
            {
                var s=p.RetinaSample();
                var expected=reference.GetPixel(x,y);
                var hex=$"#{expected.Red:X2}{expected.Green:X2}{expected.Blue:X2}";
                var rgb=$"rgb({expected.Red}, {expected.Green}, {expected.Blue})";
                MacPointer.Displays(out var pointer);
                x+=origin.X;
                y+=origin.Y;
                if (s.Point!=new PixelPoint(x,y) || s.Hex!=hex || s.Rgb!=rgb || s.Local!=local ||
                    pointer!=actualPointer || p.MultiState.Selection!=null ||
                    local && (Math.Abs(s.Position.X*2-x-.5)>.001 || Math.Abs(s.Position.Y*2-y-.5)>.001))
                    throw new IOException($"{label} expected={x},{y} {hex} virtual={local} actual={s} pointer={pointer} expectedPointer={actualPointer}");
                samples.Add($"{label}({x},{y}){hex}");
                colors.Add(hex);
            }
            var released=new List<string>();
            host.AddHandler(Avalonia.Input.InputElement.KeyUpEvent,(_,e)=>released.Add(e.Key.ToString()),
                Avalonia.Interactivity.RoutingStrategies.Tunnel,true);
            int x=356,y=650;
            await Wait(()=>p.RetinaSample().Point==new PixelPoint(origin.X+x,origin.Y+y),"start point");
            Check("start",x,y,false,start);
            foreach (var (name,key,dx,dy) in new[]{("W",13,0,-1),("A",0,-1,0),("S",1,0,1),("D",2,1,0)})
            {
                await MacMulti.Key(host,(ushort)key);
                await Wait(()=>released.Contains(name),"missing key release "+name);
                Console.WriteLine($"MULTI released {name} sample={p.RetinaSample()}");
                x+=dx;
                y+=dy;
                Check(name,x,y,true,start);
            }
            if (colors.Count!=4) throw new IOException("Source neighbours not distinct "+string.Join(" ",samples));
            var end = new PixelPoint(start.X+11,start.Y+7);
            await MacMulti.Mouse(5,end.X,end.Y);
            await Wait(()=>!p.RetinaSample().Local,"real pointer did not resume");
            Check("physical",378,664,false,end);
            await MacMulti.Key(host,53);
            await capture.WaitAsync(token);
            if (capturing || IsVisible || source!=null || pins.Count!=0 || Selector()!=null)
                throw new IOException("Escape did not cancel cleanly");
            Console.WriteLine($"MULTI F01-14 PASS 1x + 2x {side} pixels={pixels} RenderScaling={rendering} backing={pickerBacking} hardware pointer retained during virtual WASD, HEX and RGB " +
                string.Join(" ",samples));
        }
        finally { pendingSelection?.Cancel(); window.Close(); }
    }
}
