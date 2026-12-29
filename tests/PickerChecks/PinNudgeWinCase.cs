#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckPinNudgeWin(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        if (app.MainWindow!=this || !workbench || IsVisible || canReactivate || capturing || tray!=null ||
            registered.Count!=0 || pins.Count!=0 || source!=null || Portable.Data!=Path.Combine(Root,"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Expected a private empty workbench");
        string[] all=["chain","return"];
        var routes=Environment.GetEnvironmentVariable("FLYPIN_PIN_NUDGE_WIN")?.Split(',') ?? all;
        if (routes.Except(all).Any() || routes.Distinct().Count()!=routes.Length)
            throw new ArgumentException("Expected chain,return");
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(14));
        var token=stop.Token;
        var previous=pinSession;
        var work=(Screens.Primary ?? Screens.All.First()).WorkingArea;
        var at=new PixelRect(work.X+95,work.Y+110,200,120);
        using var pixels=new SKBitmap(at.Width,at.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
        pixels.Erase(SKColors.CornflowerBlue);
        try
        {
            pinSession=new PinSessionSettings(false,false);
            foreach (var route in routes)
            {
                PinSelection(pixels,at,[],null);
                var pin=pins.Single();
                await InkUndoCase.Until(()=>pin.IsVisible && pin.PlacementArea()==at,"show first pin",token);
                if (route=="chain") await pin.CheckSequentialGrips(at,token);
                else
                {
                    // S115 passed the RandR CheckMonitors path. Here invoke the
                    // separate Windows screen-change handler with actual HWNDs.
                    // No display settings are changed and no cable is unplugged.
                    var other=new PixelRect(at.X+280,at.Y,at.Width,at.Height);
                    PinSelection(pixels,other,[],null);
                    var lost=pins.Last();
                    await InkUndoCase.Until(()=>lost.IsVisible && lost.PlacementArea()==other,"show second pin",token);
                    var handle=RegionPicker.ReleaseHandle(lost);
                    int left=Screens.All.Min(s=>s.Bounds.X);
                    lost.Position=new PixelPoint(left-510,work.Y+150);
                    await InkUndoCase.Until(()=>lost.PlacementArea().Right<left,"displace private pin offscreen",token);
                    var displaced=lost.PlacementArea();
                    PinScreensChanged(Screens,EventArgs.Empty);
                    await InkUndoCase.Until(()=>work.Intersect(lost.PlacementArea())==lost.PlacementArea(),
                        "unreachable pin did not return to the work area",token);
                    Check(lost.IsVisible && lost.PlacementArea().Size==other.Size && RegionPicker.ReleaseHandle(lost)==handle &&
                        pin.PlacementArea()==at && pins.Count==2 && !IsVisible,
                        $"F04-07 internal Windows display-change event, displaced HWND {displaced} returned to {lost.PlacementArea()}, visible pin unchanged");
                }
                foreach (var item in pins.ToArray()) item.ExitSession(false);
            }
        }
        finally
        {
            foreach (var item in pins.ToArray()) item.ExitSession(false);
            pinSession=previous;
        }
    }
}

internal sealed partial class PinWindow
{
    internal async Task CheckSequentialGrips(PixelRect area,CancellationToken token)
    {
        var view=(Border)Content!;
        using var mouse=new Pointer(946,PointerType.Mouse,true);
        async Task Drag(bool top,int dx,int dy,PixelRect expected)
        {
            double scale=RenderScaling;
            var start=view.TranslatePoint(new Point(view.Bounds.Width-2/scale,
                top ? 2/scale : view.Bounds.Height-2/scale),this)!.Value;
            var finish=start+new Point(dx/scale,dy/scale);
            view.RaiseEvent(new PointerPressedEventArgs(view,mouse,this,start,1,
                new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),0,1));
            if (resizing?.X!=1 || resizing.Y!=(top ? -1 : 1) || mouse.Captured!=view)
                throw new IOException("Missing corner capture");
            view.RaiseEvent(new PointerEventArgs(PointerMovedEvent,view,mouse,this,finish,2,
                new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.Other),0));
            view.RaiseEvent(new PointerReleasedEventArgs(view,mouse,this,finish,3,
                new(0,PointerUpdateKind.LeftButtonReleased),0,MouseButton.Left));
            await InkUndoCase.Until(()=>Math.Round(ClientSize.Width*scale)==Math.Round(Width*scale) &&
                Math.Round(ClientSize.Height*scale)==Math.Round(Height*scale),"wait for HWND size",token);
            var origin=this.PointToScreen(default);
            int inset=InsetPixels(scale);
            var actual=new PixelRect(origin.X+inset,origin.Y+inset,(int)Math.Round(ClientSize.Width*scale)-2*inset,
                (int)Math.Round(ClientSize.Height*scale)-2*inset);
            Check(actual==expected && resizing==null && mouse.Captured==null,
                $"F04-07 routed {(top ? "top" : "bottom")}-right drag ({dx},{dy}) DPI scale {scale}, client image {actual}, expected {expected}");
        }
        // Pin.cs 5aa87bb, OnMouseMove. First factor 1 + 6960/54400
        // rounds to 226x135. The next begins at 226/200, not 1.127941...,
        // then adds 1840/54400. Retaining the fraction would yield 232x139.
        await Drag(true,27,-13,new PixelRect(area.X,area.Y-15,226,135));
        UpdateLayout();
        await Drag(false,5,7,new PixelRect(area.X,area.Y-15,233,140));
    }
}
#endif
