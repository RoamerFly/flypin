using Avalonia;
using SkiaSharp;

namespace FlyPin.Desktop;

internal static partial class MacPointer
{
    internal static nint PinChangeNumber(PinWindow pin) => Send(NativeWindow(pin),sel_registerName("windowNumber"));
}

internal sealed partial class PinWindow
{
    internal bool PinChangeLocked => locked;
}

public partial class SaveWindow
{
    internal async Task VerifyPinChange(CancellationToken token)
    {
        var screens=DesktopCapture.Displays(Screens,false).Areas;
        var side=screens.Single(r=>r.Width==390 && r.Height==840);
        var primary=screens.Single(r=>r.Position==default);
        if (screens.Length!=2 || side.Intersect(primary).Width>0 || pins.Count!=0 ||
            Screens.All.Count!=2 || Screens.All.Any(s=>s.Scaling!=1) || IsVisible || !workbench)
            throw new IOException("Expected two independent 1x displays and a private empty workbench");

        var start=new PixelRect(side.X+64,side.Y+250,200,120);
        using var pixels=new SKBitmap(200,120,SKColorType.Bgra8888,SKAlphaType.Premul);
        for(int y=0;y<120;y++)
        for(int x=0;x<200;x++)
            pixels.SetPixel(x,y,(x<100)==(y<60)?SKColors.Black:SKColors.White);
        bool returning=Environment.GetEnvironmentVariable("FLYPIN_MAC_MULTI_ROUTE")=="pinreturn";
        bool resume=returning && Environment.GetEnvironmentVariable("FLYPIN_PIN_RESUME")=="1";
        var moved=resume ? new PixelRect(-160,250,50,30) : new PixelRect(start.X+22,start.Y+36,220,132);
        if(resume && !side.Contains(moved)) throw new IOException("Need a negative X display");
        var initial=returning ? moved : start;
        var previous=pinSession;
        try
        {
            pinSession=new PinSessionSettings(false,false);
            PinSelection(pixels,initial,[],null);
            var pin=pins.Single();
            pin.Activate();
            async Task Wait(Func<bool> ready,string step,int ms=2400)
            {
                var end=Environment.TickCount64+ms;
                while(!ready())
                {
                    if(Environment.TickCount64>end)
                        throw new IOException($"{step} bounds={pin.MultiBounds()} outer={pin.Position} size={pin.ClientSize} lock={pin.PinChangeLocked} active={pin.IsActive} screens={Screens.All.Count}");
                    await Task.Delay(40,token);
                }
            }
            await Wait(()=>pin.IsVisible && pin.IsActive && pin.MultiBounds()==initial,"initial "+initial,5000);
            nint number=MacPointer.PinChangeNumber(pin);
            if(number<=0 || pin.RenderScaling!=1) throw new IOException("Expected 1x pin NSWindow");
            async Task CheckPixels(PixelRect display,PixelRect rect,bool exact)
            {
                await Task.Delay(180,token);
                using var live=await CaptureFrame(display,false,token) ?? throw new IOException("Missing live desktop");
                if(live.Width!=display.Width || live.Height!=display.Height || pin.MultiBounds()!=rect)
                    throw new IOException($"Unstable pin or scaling: {pin.MultiBounds()} on {display} got {live.Width}x{live.Height}");
                // In the unscaled image these are four adjacent physical pixels.
                // A one-pixel error reverses at least one pair of quadrants.
                foreach(int dy in exact ? new[]{-1,0} : new[]{-12,12})
                foreach(int dx in exact ? new[]{-1,0} : new[]{-12,12})
                {
                    int x=rect.X-display.X+rect.Width/2+dx, y=rect.Y-display.Y+rect.Height/2+dy;
                    var c=live.GetPixel(x,y);
                    if ((dx<0)==(dy<0) ? c.Red>45 || c.Green>45 || c.Blue>45 : c.Red<210 || c.Green<210 || c.Blue<210)
                        throw new IOException($"Screen {display} pin {rect} pixel {x},{y}={c}");
                }
            }
            async Task Drag(int x,int y,int dx,int dy,PixelRect expected,string phase)
            {
                await MacMulti.Mouse(5,x,y);
                if(!pin.IsVisible || MacPointer.PinChangeNumber(pin)!=number)
                    throw new IOException("Expected original pin");
                MacPointer.CheckTarget(number,true);
                // performWindowDragWithEvent can block the UI thread until up.
                await Task.Run(async ()=>{
                    await MacMulti.Mouse(1,x,y);
                    try
                    {
                        await MacMulti.Mouse(6,x+dx/2,y+dy/2);
                        await MacMulti.Mouse(6,x+dx,y+dy);
                    }
                    finally { await MacMulti.Mouse(2,x+dx,y+dy); }
                },token);
                await Task.Delay(230,token);
                await Wait(()=>pin.MultiBounds()==expected,phase+" expected="+expected);
                Console.WriteLine($"MULTI pin {phase} {expected}");
            }
            if(!returning)
            {
                await MacMulti.Mouse(5,primary.Width/2,primary.Height/2);
                await CheckPixels(side,start,true);
                var rect=start;
                foreach(var (key,dx,dy) in new[]{(123,-1,0),(126,0,-1),(124,1,0),(125,0,1)})
                {
                    await MacMulti.Key(pin,(ushort)key);
                    rect=new(rect.X+dx,rect.Y+dy,rect.Width,rect.Height);
                    await Wait(()=>pin.MultiBounds()==rect,"nudge "+rect);
                    await CheckPixels(side,rect,true);
                    Console.WriteLine($"MULTI pin {key} {rect} four center pixels");
                }
                await MacMulti.Key(pin,37); // L
                await Wait(()=>pin.PinChangeLocked,"lock");
                await MacMulti.Key(pin,123);
                await Wait(()=>pin.MultiBounds()==start,"locked left");
                await Drag(start.X+100,start.Y+60,20,18,start,"locked center");
                await Drag(start.Right-2,start.Bottom-2,40,24,start,"locked corner");
                await MacMulti.Key(pin,37);
                await Wait(()=>!pin.PinChangeLocked,"unlock");
                var big=new PixelRect(start.X,start.Y,240,144);
                await Drag(start.Right-2,start.Bottom-2,40,24,big,"corner");
                var edge=new PixelRect(big.X,big.Y+6,220,132);
                await Drag(big.Right-2,big.Y+72,-20,0,edge,"edge");
                await Drag(edge.X+110,edge.Y+66,22,30,moved,"center");
            }
            await CheckPixels(side,moved,false);
            await MacMulti.Mouse(5,primary.Width/2,primary.Height/2);
            if(resume)
            {
                pin.TogglePersistence();
                pin.ExitSession();
                await Wait(()=>pins.Count==0,"close saved pin");
                var path=Directory.GetFiles(Path.Combine(Portable.Data,"pin-prototype"),"*.json").Single();
                using var saved=System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(path));
                var layout=saved.RootElement;
                int x=layout.GetProperty("X").GetInt32();
                if(layout.GetProperty("Scale").GetDouble()!=.25 || x+200<16 || x+70>=0)
                    throw new IOException("Wrong negative X pin layout "+layout);
                Console.WriteLine($"Saved 25% image {moved} at outer X={x}, closed before disconnect");
            }
            await MacMulti.Disconnect(token);
            await Wait(()=>Screens.All.Count==1 && (resume || pin.Screens.All.Count==1),"Avalonia removal",6000);
            if(resume)
            {
                RestorePins();
                pin=pins.Single();
                number=MacPointer.PinChangeNumber(pin);
                await Wait(()=>pin.IsVisible && pin.MultiBounds().Size==moved.Size,"restore saved 25% size");
                var area=Screens.All.Single().WorkingArea;
                Console.WriteLine($"MULTI restore initial outer={pin.Position} image={pin.MultiBounds()} work={area}");
                await Wait(()=>pin.MultiBounds().Position==area.Position,"restore work origin "+area.Position);
                var actual=pin.MultiBounds();
                if(number<=0 || !area.Contains(actual) || actual.Position!=area.Position)
                    throw new IOException($"Expected saved image at primary work origin {area}, got {actual}");
            }
            await Task.Delay(450,token);
            var work=pin.Screens.All.Single().WorkingArea;
            var returned=pin.MultiBounds();
            if (resume && returned.Position!=work.Position)
                throw new IOException($"Restored image moved off the primary work origin: {returned} / {work}");
            var visible=work.Intersect(returned);
            if(visible.Width<16 || visible.Height<16 || pin.PinChangeLocked || !pin.Topmost ||
                MacPointer.PinChangeNumber(pin)!=number || pins.Single()!=pin || IsVisible)
                throw new IOException($"Pin not reachable after removal {returned} on {work}");
            var final=new PixelRect(work.X+110,work.Y+140,returned.Width,returned.Height);
            await Drag(visible.X+visible.Width/2,visible.Y+visible.Height/2,
                final.X-returned.X,final.Y-returned.Y,final,"recovered");
            var remaining=DesktopCapture.Displays(Screens,false).Areas.Single();
            if (resume)
            {
                await Wait(()=>pin.MultiBounds()==final && pin.Position.Y==final.Y-10,"full glow after dragging from work origin");
                await Task.Delay(450,token);
                if (pin.MultiBounds()!=final) throw new IOException("Recovered pin jumped after layout");
            }
            await CheckPixels(remaining,final,false);
            using var original=SKBitmap.Decode(pin.ExportSnapshot(PinOutput.Original).Png);
            if(original.Width!=200 || original.Height!=120) throw new IOException("Original size changed");
            for(int y=0;y<120;y++)
            for(int x=0;x<200;x++)
                if(original.GetPixel(x,y)!=pixels.GetPixel(x,y)) throw new IOException("Source mutated");
            string steps=resume ? "saved at 25%, closed, restored from disk after disconnect" :
                returning ? "return only" : "four physical nudges, lock blocks arrow/move/resize, corner 240x144 edge 220x132, drag";
            Console.WriteLine($"MULTI F04-07 PASS 1x NSWindow {number}, {steps} {moved}, disconnected {side}, returned {returned}, actual drag to {final}, 24000 original pixels");
        }
        finally
        {
            foreach(var pin in pins.ToArray()) pin.ExitSession(false);
            pinSession=previous;
        }
    }
}
