#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckPinEdges(IClassicDesktopStyleApplicationLifetime app)
    {
        if (!workbench || IsVisible || canReactivate || tray!=null || pins.Count!=0 ||
            Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data"))
            throw new IOException("Detached edge test profile required");
        string[] all=DesktopCapture.UsesPortal ? ["glow","edge"] : ["glow","edge","return"];
        var runs=Environment.GetEnvironmentVariable("FLYPIN_PIN_EDGES")?.Split(',') ?? all;
        if (runs.Except(all).Any() || runs.Distinct().Count()!=runs.Length)
            throw new ArgumentException("Unknown or unsupported pin edge case");
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var old=pinSession;
        pinSession=new PinSessionSettings(false,false);
        var screen=(Screens.Primary ?? Screens.All.First()).WorkingArea;
        var first=new PixelRect(screen.X,screen.Y,screen.Width/2,screen.Height);
        var second=new PixelRect(first.Right,screen.Y,screen.Width-first.Width,screen.Height);
        using var frame=new SKBitmap(200,120,SKColorType.Bgra8888,SKAlphaType.Premul);
        frame.Erase(SKColors.CornflowerBlue);
        try
        {
            foreach (string route in runs)
            foreach (string side in route=="edge" ? new[]{"left","right","top","bottom"} : new[]{route})
            {
                // Only 12 pixels of the picture remain on display one. Counting
                // its glow would hide the loss of display two from recovery.
                int left=route=="return" ? first.Right-12 : screen.X+100;
                var area=new PixelRect(left,screen.Y+100,frame.Width,frame.Height);
                PinSelection(frame,area,[],null);
                var pin=pins.Single();
                try
                {
                    await InkUndoCase.Until(()=>pin.IsVisible && app.Windows.Contains(pin) &&
                        pin.ClientSize.Width>0 && pin.ClientSize.Height>0,"show "+side,stop.Token);
                    pin.UpdateLayout();
                    if (route=="glow") await pin.CheckGlowSurface(stop.Token);
                    else if (route=="edge") await pin.CheckSideDrag(side,stop.Token);
                    else
                    {
                        var start=pin.Position;
                        pin.CheckMonitors([first,second],0);
                        if (pin.Position!=start) throw new IOException("Moved while still reachable on display two");
                        pin.CheckMonitors([first],0);
                        await InkUndoCase.Until(()=>pin.Position!=start &&
                            first.Contains(pin.Position) && first.Contains(new PixelPoint(pin.Position.X+
                            (int)Math.Round(pin.Width*pin.RenderScaling)-1,pin.Position.Y+
                            (int)Math.Round(pin.Height*pin.RenderScaling)-1)),"re-home on display one",stop.Token);
                        Check(pin.IsVisible && pins.Single()==pin && IsVisible==false,
                            "F04-07 simulated display removal: ignore glow in 16px reachability, recover same pin on remaining work area");
                    }
                }
                finally { pin.ExitSession(false); }
            }
        }
        finally { pinSession=old; }
    }
}

internal sealed partial class PinWindow
{
    internal async Task CheckGlowSurface(CancellationToken token)
    {
        double scale=RenderScaling;
        int pad=Math.Max(9,(int)Math.Round(10*scale));
        int width=200+2*pad, height=120+2*pad;
        bool Matches(int w,int h)=>Math.Round(ClientSize.Width*scale)==w && Math.Round(ClientSize.Height*scale)==h;
        await InkUndoCase.Until(()=>Matches(width,height),"glow surface size "+ClientSize,token);
        UpdateLayout();
        var before=picture!.PointToScreen(default);
        using var image=new RenderTargetBitmap(new PixelSize(width,height),new Vector(96*scale,96*scale));
        image.Render(this);
        using var stream=new MemoryStream();
        image.Save(stream,new PngBitmapEncoderOptions());
        using var captured=SKBitmap.Decode(stream.ToArray()) ?? throw new IOException("Glow surface missing");
        foreach (var (name,background) in new[]{("light",new SKColor(245,246,249)),("dark",new SKColor(27,34,40))})
        {
            using var result=new SKBitmap(width,height,SKColorType.Bgra8888,SKAlphaType.Premul);
            using (var canvas=new SKCanvas(result))
            {
                canvas.Clear(background);
                canvas.DrawBitmap(captured,0,0);
            }
            File.WriteAllBytes(Path.Combine(Root,"pin-glow-"+name+".png"),EditorInkRenderer.Png(result));
            for (int y=0;y<height;y++)
            for (int x=0;x<width;x++)
            {
                // Independent reference from 5aa87bb PinGlow.Edge.Place and Tint.
                int i=pad-1-Math.Min(y,height-1-y),j=pad-1-Math.Min(x,width-1-x);
                var expected=SKColors.CornflowerBlue;
                if (i>=0 || j>=0)
                {
                    double distance=i<0 ? j : j<0 ? i : Math.Sqrt(i*i+(j+1)*(j+1));
                    double d=distance*10/pad;
                    int alpha=(int)Math.Round(130*Math.Exp(-d*d/16)+90*Math.Exp(-d*d/.8));
                    byte Blend(int fg,int bg)=>(byte)Math.Round((fg*alpha+bg*(255-alpha))/255d);
                    expected=new SKColor(Blend(0,background.Red),Blend(117,background.Green),Blend(81,background.Blue));
                    if (captured.GetPixel(x,y).Alpha!=alpha)
                        throw new IOException($"Glow alpha ({x},{y}) expected {alpha}, got {captured.GetPixel(x,y).Alpha}");
                }
                var actual=result.GetPixel(x,y);
                // Premultiplication and compositing each round an 8-bit channel.
                if (Math.Abs(expected.Red-actual.Red)>2 || Math.Abs(expected.Green-actual.Green)>2 ||
                    Math.Abs(expected.Blue-actual.Blue)>2 || actual.Alpha!=255)
                    throw new IOException($"{name} ({x},{y}) expected {expected}, got {actual}");
            }
            Check(true,$"F04-06 {name} surface {width}x{height}: {pad}px sides and four rounded corners, exact 1.0.1 alpha and RGB within 2");
        }
        // The previous checks covered position on platforms that can move a
        // window. A compositor-owned origin needs a stable margin as well.
        if (DesktopCapture.UsesPortal)
        {
            var offset=picture!.TranslatePoint(default,this);
            InkUndoCase.KeyPress(this,Key.Y);
            UpdateLayout();
            Check(!shadowEnabled && Matches(width,height) && picture!.TranslatePoint(default,this)==offset &&
                picture!.PointToScreen(default)==before,"F04-06 Y keeps Wayland surface size and image origin");
        }
    }

    internal async Task CheckSideDrag(string side,CancellationToken token)
    {
        var view=(Border)Content!;
        int sx=side=="left"?-1:side=="right"?1:0,sy=side=="top"?-1:side=="bottom"?1:0;
        using var mouse=new Pointer(971,PointerType.Mouse,true);
        double scale=RenderScaling;
        var origin=Position;
        var start=view.TranslatePoint(new Point(sx<0?2/scale:sx>0?view.Bounds.Width-2/scale:view.Bounds.Width/2,
            sy<0?2/scale:sy>0?view.Bounds.Height-2/scale:view.Bounds.Height/2),this)!.Value;
        var finish=start+new Point(sx*5/scale,sy*4/scale);
        view.RaiseEvent(new PointerPressedEventArgs(view,mouse,this,start,1,
            new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),0,1));
        if (resizing?.X!=sx || resizing.Y!=sy || mouse.Captured!=view)
            throw new IOException(side+" grip was not captured");
        view.RaiseEvent(new PointerEventArgs(PointerMovedEvent,view,mouse,this,finish,2,
            new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.Other),0));
        view.RaiseEvent(new PointerReleasedEventArgs(view,mouse,this,finish,3,
            new(0,PointerUpdateKind.LeftButtonReleased),0,MouseButton.Left));
        int dw=sx!=0?5:7, dh=sx!=0?3:4;
        var expected=new PixelPoint(origin.X-(sx<0?dw:sx==0?dw/2:0),origin.Y-(sy<0?dh:sy==0?dh/2:0));
        await InkUndoCase.Until(()=>DesktopCapture.UsesPortal || Position==expected,
            $"{side} {origin} expected {expected} got {Position}",token);
        Check(resizing==null && mouse.Captured==null && (int)Math.Round(zoom*scale*200)==200+dw &&
            (int)Math.Round(zoom*scale*120)==120+dh,
            $"F04-07 {side} grip {200+dw}x{120+dh}, released"+(DesktopCapture.UsesPortal ?
                ", compositor owns position":", opposite edge anchored and odd pixel centred"));
    }
}
#endif
