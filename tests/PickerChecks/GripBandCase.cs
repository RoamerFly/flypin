using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    internal static async Task CheckGripBand(IClassicDesktopStyleApplicationLifetime app)
    {
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(19));
        var token=stop.Token;
        using var frame=new SKBitmap(960,640,SKColorType.Bgra8888,SKAlphaType.Premul);
        frame.Erase(SKColors.White);
        var box=new PixelRect(220,154,370,181);
        string part=Environment.GetEnvironmentVariable("FLYPIN_GRIP_BAND") ?? "both";
        var result=Select(frame,new(0,0,960,640),initial:box,action:_=>{},revoked:token);
        Window? Current()=>app.Windows.FirstOrDefault(w=>w.IsVisible && w.Title=="选择截图区域");
        await InkUndoCase.Until(()=>Current()!=null,"missing selector",token);
        var host=Current()!;
        try
        {
            RegionPicker? Surface()=>host.GetVisualDescendants().OfType<RegionPicker>().FirstOrDefault();
            await InkUndoCase.Until(()=>Surface()?.Bounds.Width>300 &&
                (!DesktopCapture.UsesPortal || host.Screens.All.Any(s=>
                    Math.Abs(s.Bounds.Width-host.ClientSize.Width*host.RenderScaling)<=1 &&
                    Math.Abs(s.Bounds.Height-host.ClientSize.Height*host.RenderScaling)<=1)),"mapped selector",token);
            async Task Activate(Window target,string phase)
            {
                // Openbox may ignore activation sent before it manages the new
                // X window. Request it again only after mapping and layout.
                for (int i=0;i<5 && !target.IsActive;i++)
                {
                    await Task.Delay(70,token);
                    if (!target.IsActive) target.Activate();
                }
                if (!target.IsActive && OperatingSystem.IsLinux() && !DesktopCapture.UsesPortal &&
                    Environment.GetEnvironmentVariable("GITHUB_ACTIONS")=="true" &&
                    Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")=="github-hosted" &&
                    Environment.GetEnvironmentVariable("FLYPIN_XVFB")=="1" &&
                    Environment.GetEnvironmentVariable("XDG_SESSION_TYPE")=="x11" &&
                    target.TryGetPlatformHandle() is {Handle:var xid} && xid!=0)
                    await SaveWindow.XInput("windowfocus "+xid,token);
                await InkUndoCase.Until(()=>target.IsActive,phase,token);
            }
            await Activate(host,"active selector");
            // Drain the compositor's initial enter/configure events before
            // deriving the hit coordinates for the synthetic pointer.
            if (OperatingSystem.IsLinux()) await Task.Delay(140,token);
            host.UpdateLayout();
            var p=Surface()!;
            var root=p.GetPresentationSource()?.RootVisual ?? throw new IOException("detached");
            using var pointer=new Pointer(407,PointerType.Mouse,true);
            var scale=host.RenderScaling;
            var bounds=p.SelectionBounds(box);
            int Px(double x)=>(int)Math.Floor(x*scale+1e-6);
            int left=Px(bounds.Left),right=Px(bounds.Right),top=Px(bounds.Top),bottom=Px(bounds.Bottom);
            Point At(int x,int y)=>p.TranslatePoint(new Point((x+.15)/scale,(y+.15)/scale),root)!.Value;
            void Move(int x,int y,bool held=false)=>p.RaiseEvent(new PointerEventArgs(PointerMovedEvent,
                p,pointer,root,At(x,y),17,new(held?RawInputModifiers.LeftMouseButton:0,PointerUpdateKind.Other),0));
            void Down(int x,int y)=>p.RaiseEvent(new PointerPressedEventArgs(p,pointer,root,At(x,y),19,
                new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),0,1));
            bool Icon(StandardCursorType kind)=>p.Cursor==GripCursor(kind,scale);
            if (part is "band" or "both")
            {
                // Independent transcription of SelectionToolbar.Hit and GripCursor.
                const StandardCursorType cross=StandardCursorType.Cross;
                int count=0;
                foreach (int sx in new[]{-1,0,1}) foreach (int sy in new[]{-1,0,1})
                {
                    if(sx==0 && sy==0) continue;
                    int cx=sx==0?(left+right)/2:sx==-1?left:right;
                    int cy=sy==0?(top+bottom)/2:sy==-1?top:bottom;
                    for(int dx=-8;dx<=8;dx++) for(int dy=-8;dy<=8;dy++)
                    {
                        int x=cx+dx,y=cy+dy;
                        Move(x,y);
                        bool hit=x>=left-6 && x<right+6 && y>=top-6 && y<bottom+6;
                        int h=hit && Math.Abs(dx)<=5?sx:0, v=hit && Math.Abs(dy)<=5?sy:0;
                        var expected=h==0 && v==0 ?
                            (x>=left && x<right && y>=top && y<bottom?StandardCursorType.SizeAll:cross) :
                            h==0 ? StandardCursorType.SizeNorthSouth : v==0 ? StandardCursorType.SizeWestEast :
                            h==v ? StandardCursorType.TopLeftCorner : StandardCursorType.TopRightCorner;
                        if(!Icon(expected)) throw new IOException($"hover {x},{y} at {sx},{sy} delta={dx},{dy} expected {expected}, cursor {p.cursor}, {bounds} scale={scale}");
                        count++;
                    }
                }
                Check(count==2312 && p.recalled==box && !result.IsCompleted,
                    $"F01-37 all {count} physical edge transitions including outer six-pixel guard, scale={scale}");
                foreach(double factor in new[]{1d,1.25,1.5,2})
                {
                    var tiny=new Rect(50/factor,30/factor,8/factor,9/factor);
                    Check(HitGrip(new(55/factor,35/factor),tiny,factor)==(-1,-1) &&
                          HitGrip(new(56/factor,36/factor),tiny,factor)==(1,1) &&
                          HitGrip(new(64/factor,36/factor),tiny,factor)==default,
                          $"F01-37 narrow corner priority at {factor}");
                }
            }
            if (part is "focus" or "both")
            {
                // A real seat pointer can get a motion event when Weston maps
                // the other surface. It is not the synthetic pointer holding
                // the grip. Keep native focus/capture events fully enabled.
                void ExcludeSeatMotion(object? sender,PointerEventArgs e)
                {
                    if (pointer.Captured==p && e.Pointer!=pointer) e.Handled=true;
                }
                host.AddHandler(PointerMovedEvent,ExcludeSeatMotion,RoutingStrategies.Tunnel);
                int y=(top+bottom)/2;
                Move(left-5,y);
                Down(left-5,y);
                Move(left+27,y,true);
                if (pointer.Captured!=p || p.moving?.Horizontal!=-1 || p.Child?.IsVisible!=false)
                    throw new IOException("outside grip did not capture");
                var adjusted=p.recalled;
                var other=new Window { Width=150,Height=80,Title="焦点检查",Topmost=true };
                try
                {
                    other.Show(host);
                    other.Activate();
                    await Activate(other,"focus fixture mapped");
                    await InkUndoCase.Until(()=>!host.IsActive && other.IsActive,"native focus transfer",token);
                    bool Released()=>pointer.Captured==null && p.moving==null && p.draftPointer==null &&
                        p.Child?.IsVisible==true;
                    for (int i=0;i<60 && !Released();i++) await Task.Delay(16,token);
                    Check(pointer.Captured==null && p.moving==null && p.draftPointer==null &&
                        p.Child?.IsVisible==true && adjusted!=box && adjusted==p.recalled && !result.IsCompleted,
                        "F01-37 deactivation released the grip, kept current bounds and restored actions"+
                        $" captured={pointer.Captured!=null} moving={p.moving!=null} draft={p.draftPointer!=null}"+
                        $" toolbar={p.Child?.IsVisible} adjusted={adjusted} final={p.recalled} done={result.IsCompleted}");
                }
                finally
                {
                    host.RemoveHandler(PointerMovedEvent,ExcludeSeatMotion);
                    other.Close();
                }
                host.Activate();
                await Activate(host,"selector focus");
                Move(right+5,y);
                Check(Icon(StandardCursorType.SizeWestEast) && adjusted==p.recalled && !result.IsCompleted,
                    "F01-37 reactivation tracks the opposite edge without resuming a drag");
            }
        }
        finally
        {
            if (host.IsVisible) host.Close();
            await result.WaitAsync(token);
        }
    }
}
