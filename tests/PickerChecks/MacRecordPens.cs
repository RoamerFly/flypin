#if CLASSIC_NATIVE
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

internal sealed partial class RecordPensCase
{
    private sealed class MacInkRig(Window owner,Window bar,PixelRect region,CancellationToken token) : IInkRig
    {
        private RecordingInkBoard? layer;
        private Grid? canvas;
        public string Input=>"Mac CGEvent";
        public MemoryStream Movie { get; }=new();
        private Task Wait(Func<bool> ready,string step)=>InkUndoCase.Until(ready,"Mac ink "+step,token);

        internal static PixelRect Position(Window owner,Window bar,PixelPoint origin)
        {
            if (MacPointer.ActiveDisplays() is not [var area] || area.Position!=default ||
                owner.Screens.All is not [var screen] || screen.Bounds!=area ||
                owner.RenderScaling is not (1 or 2) || screen.Scaling!=owner.RenderScaling)
                throw new IOException("Expected a single native Mac desktop at 1x or 2x");
            // Same physical-pixel region and point-space overlay as RecordingToolbar.Run.
            int scale=(int)owner.RenderScaling;
            var preview=new PixelSize(area.Width*scale,area.Height*scale);
            var pixels=new PixelRect(origin.X*scale,origin.Y*scale,Width,Height);
            var target=new PixelRect(origin.X,origin.Y,Width/scale,Height/scale);
            var layout=RecordingToolbar.Layout(area,preview,pixels,1);
            if (layout.Actual!=target || !screen.WorkingArea.Contains(target) ||
                !new PixelRect(owner.Position,PixelSize.FromSize(owner.ClientSize,1)).Contains(target) ||
                layout.Placement is not {} placement ||
                !screen.WorkingArea.Contains(new PixelRect(placement,new PixelSize(446,192))))
                throw new IOException($"Unsafe Mac ink layout: work={screen.WorkingArea}, actual={layout.Actual}, bar={layout.Placement}");
            bar.Position=placement;
            return target;
        }

        private bool Stacked() =>
            layer is { IsVisible:true,Topmost:true } && canvas!=null && owner.IsVisible && bar.IsVisible &&
            owner.PointToScreen(new Point(24,24))==region.Position && bar.RenderScaling==owner.RenderScaling &&
            canvas.PointToScreen(default)==region.Position && canvas.PointToScreen(new(Width,Height))==region.BottomRight &&
            !new PixelRect(bar.PointToScreen(default),PixelSize.FromSize(bar.ClientSize,1)).Intersects(region) &&
            MacPointer.InkStack(owner,layer,region);

        public async Task Ready(RecordingInkBoard ink,Grid surface)
        {
            layer=ink;
            canvas=surface;
            await Wait(Stacked,"layer above receiver, toolbar outside recording");
            Check(!ink.ShowActivated && ink.ActualTransparencyLevel!=WindowTransparencyLevel.None &&
                ink.IsHitTestVisible && surface.Background is ISolidColorBrush { Color.A:1 },
                $"F09-12/13 Mac scale={owner.RenderScaling} desktop={region} pixels={Width}x{Height} "+
                $"toolbar={bar.Position} transparent={ink.ActualTransparencyLevel}");
        }

        private void Guard(Control target,PixelPoint at)
        {
            token.ThrowIfCancellationRequested();
            var host=TopLevel.GetTopLevel(target);
            if (host is not Window window || window!=owner && window!=bar && window!=layer ||
                !target.IsEffectivelyVisible || !target.IsEffectivelyEnabled || !window.IsVisible ||
                !new Rect(target.Bounds.Size).Contains(target.PointToClient(at)) ||
                window!=bar && (!Stacked() || !region.Contains(at) || layer!.IsHitTestVisible!=(window==layer)))
                throw new IOException($"Mac ink target changed at {at}");
            MacPointer.GuardInkPoint(window,at,window==owner ? layer : null);
        }

        private void Post(Control target,PixelPoint at,uint type) =>
            MacPointer.InkMouse(type,at,()=>Guard(target,at));

        private async Task Move(Control target,PixelPoint at)
        {
            await Wait(()=>MacPointer.InkAt((Window)TopLevel.GetTopLevel(target)!,at,
                TopLevel.GetTopLevel(target)==owner ? layer : null),"waiting for original hit at "+at);
            Post(target,at,5);
            await Wait(()=>target.IsPointerOver && MacPointer.InkCursor()==at,"pointer at "+at);
        }

        public async Task Click(Button button,string name,PixelPoint? point=null)
        {
            var at=point ?? button.PointToScreen(new Point(button.Bounds.Width/2,button.Bounds.Height/2));
            await Move(button,at);
            int clicks=0;
            void Count(object? sender,RoutedEventArgs e)=>clicks++;
            button.Click+=Count;
            try
            {
                Post(button,at,1);
                Post(button,at,2);
                await Wait(()=>clicks==1 && MacPointer.InkCursor()==at,"single click "+name);
            }
            finally { button.Click-=Count; }
        }

        public async Task Drag(int x,int y,int u,int v,Func<Task> beforeRelease)
        {
            var grid=canvas ?? throw new IOException("No drawing surface");
            var start=grid.PointToScreen(new(x,y));
            var end=grid.PointToScreen(new(u,v));
            var scale=(int)owner.RenderScaling;
            if (start!=new PixelPoint(region.X+x/scale,region.Y+y/scale) ||
                end!=new PixelPoint(region.X+u/scale,region.Y+v/scale))
                throw new IOException("Mac ink movie pixels no longer map to original desktop points");
            await Move(grid,start);
            int down=0,up=0;
            void Down(object? sender,PointerPressedEventArgs e)=>down++;
            void Up(object? sender,PointerReleasedEventArgs e)=>up++;
            grid.AddHandler(InputElement.PointerPressedEvent,Down,RoutingStrategies.Tunnel,true);
            grid.AddHandler(InputElement.PointerReleasedEvent,Up,RoutingStrategies.Tunnel,true);
            try
            {
                Post(grid,start,1);
                var release=start;
                try
                {
                    await Wait(()=>down==1,"press at "+start);
                    Post(grid,end,6);
                    release=end;
                    await Wait(()=>MacPointer.InkCursor()==end,"drag to "+end);
                    await Task.Delay(85,token);
                    await beforeRelease();
                }
                finally { Post(grid,release,2); }
                await Wait(()=>up==1 && down==1,"single release at "+end);
            }
            finally
            {
                grid.RemoveHandler(InputElement.PointerPressedEvent,Down);
                grid.RemoveHandler(InputElement.PointerReleasedEvent,Up);
            }
        }

        public async Task History(bool redo)
        {
            var drawing=layer ?? throw new IOException("Missing Mac ink layer");
            await Wait(()=>drawing.IsActive || bar.IsActive,"keyboard focus on tools");
            var target=drawing.IsActive ? (Window)drawing : bar;
            MacPointer.InkHistory(target,redo);
            await Wait(()=>drawing.CanRedo!=redo,redo ? "Cmd+Y" : "Cmd+Z");
        }

        public Task Sample(int first,byte[]? published,bool arrow=false) =>
            ReadFrames(first,published,arrow,region,Movie,Stacked,token,true);
    }
}

internal static partial class MacPointer
{
    [DllImport("libSystem.dylib")] private static extern uint geteuid();
    [DllImport(Obj,EntryPoint="objc_msgSend")] private static extern byte InkFlag(nint window,nint selector);
    [DllImport(CG)] private static extern nint CGEventCreateMouseEvent(nint source,uint kind,Pair at,uint button);
    [DllImport(CG)] private static extern nint CGEventCreateKeyboardEvent(nint source,ushort key,byte down);
    [DllImport(CG)] private static extern void CGEventSetIntegerValueField(nint evt,uint field,long value);
    [DllImport(CG)] private static extern void CGEventPost(uint tap,nint evt);

    internal static void RequireInkDesktop()
    {
        string work=Environment.GetEnvironmentVariable("GITHUB_WORKSPACE") ?? "";
        if (!OperatingSystem.IsMacOS() || geteuid()==0 ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
            !Path.IsPathFullyQualified(work) || Path.GetFileName(Root) is not ("ink-mac-tools" or "ink-mac-overlay") ||
            Path.GetDirectoryName(Root)!=Path.Combine(work,"artifacts","parity",RuntimeInformation.RuntimeIdentifier) ||
            CGPreflightScreenCaptureAccess()==0 || CGPreflightPostEventAccess()==0 || !CanReadControls())
            throw new IOException("Mac ink requires a native hosted runner and pre-existing screen and input access");
    }

    private static nint InkApplication()
    {
        RequireInkDesktop();
        var app=Send(objc_getClass("NSApplication"),sel_registerName("sharedApplication"));
        var front=Send(Send(objc_getClass("NSWorkspace"),sel_registerName("sharedWorkspace")),
            sel_registerName("frontmostApplication"));
        if (GetInteger(front,sel_registerName("processIdentifier"))!=Environment.ProcessId ||
            Send(app,sel_registerName("modalWindow"))!=0 || InkFlag(app,sel_registerName("isActive"))==0)
            throw new IOException("Mac ink foreground changed");
        return app;
    }

    private static nint InkNumber(Window host)
    {
        var window=NativeWindow(host);
        if (window==0 || !host.IsVisible || InkFlag(window,sel_registerName("isVisible"))==0) return 0;
        var number=Send(window,sel_registerName("windowNumber"));
        return number>0 && WithObject(InkApplication(),sel_registerName("windowWithWindowNumber:"),number)==window
            ? number : 0;
    }

    internal static bool InkAt(Window host,PixelPoint at,Window? through)
    {
        nint expected=InkNumber(host);
        if (expected<=0 || ActiveDisplays() is not [var area] || !area.Contains(at) ||
            InkFlag(NativeWindow(host),sel_registerName("ignoresMouseEvents"))!=0) return false;
        var hit=ScrollWindowAt(at);
        if (through==null) return hit==expected;
        var upper=InkNumber(through);
        if (upper<=0 || InkFlag(NativeWindow(through),sel_registerName("ignoresMouseEvents"))==0) return false;
        return hit==expected || hit==upper && AtPoint(objc_getClass("NSWindow"),
            sel_registerName("windowNumberAtPoint:belowWindowWithWindowNumber:"),
            new Pair { X=at.X,Y=area.Height-at.Y },upper)==expected;
    }

    internal static void GuardInkPoint(Window host,PixelPoint point,Window? through)
    {
        if (!InkAt(host,point,through)) throw new IOException($"Unsafe Mac ink input at {point}");
    }

    internal static bool InkStack(Window owner,Window layer,PixelRect region)
    {
        var below=InkNumber(owner);
        var above=InkNumber(layer);
        if (below<=0 || above<=0 || below==above) return false;
        var center=new PixelPoint(region.X+region.Width/2,region.Y+region.Height/2);
        if (layer.IsHitTestVisible ? !InkAt(layer,center,null) : !InkAt(owner,center,layer)) return false;
        var list=CGWindowListCopyWindowInfo(1|16,0);
        if (list==0) return false;
        try
        {
            var integer=sel_registerName("intValue");
            bool seen=false;
            nint count=CFArrayGetCount(list);
            for (int i=0;i<count;i++)
            {
                var row=CFArrayGetValueAtIndex(list,i);
                var id=GetInteger(CFDictionaryGetValue(row,WindowKeys.Number),integer);
                if (id!=below && id!=above) continue;
                if (GetInteger(CFDictionaryGetValue(row,WindowKeys.Owner),integer)!=Environment.ProcessId ||
                    CGRectMakeWithDictionaryRepresentation(CFDictionaryGetValue(row,WindowKeys.Frame),out var rect)==0 ||
                    !new PixelRect((int)rect.Origin.X,(int)rect.Origin.Y,(int)rect.Size.X,(int)rect.Size.Y).Contains(region))
                    return false;
                if (id==below) return seen;
                seen=true;
            }
            return false;
        }
        finally { CFRelease(list); }
    }

    internal static PixelPoint? InkCursor()
    {
        Displays(out var point);
        return point;
    }

    internal static void InkMouse(uint type,PixelPoint at,Action guard)
    {
        if (type is not (5 or 1 or 6 or 2)) throw new IOException("Unexpected Mac ink input");
        var evt=CGEventCreateMouseEvent(0,type,new Pair { X=at.X,Y=at.Y },0);
        if (evt==0) throw new IOException("Cannot create Mac ink event");
        try
        {
            CGEventSetFlags(evt,0);
            if (type!=5) CGEventSetIntegerValueField(evt,1,1);
            guard();
            CGEventPost(0,evt);
        }
        finally { CFRelease(evt); }
    }

    internal static void InkHistory(Window host,bool redo)
    {
        ushort code=redo ? (ushort)16 : (ushort)6; // ANSI Y, Z
        foreach (byte down in new byte[]{1,0})
        {
            var evt=CGEventCreateKeyboardEvent(0,code,down);
            if (evt==0) throw new IOException("Cannot create Mac history event");
            try
            {
                CGEventSetFlags(evt,1UL<<20);
                if (!host.IsActive || InkNumber(host)<=0 || Send(InkApplication(),sel_registerName("keyWindow"))!=NativeWindow(host))
                    throw new IOException("Unexpected Mac history key target");
                CGEventPost(0,evt);
            }
            finally { CFRelease(evt); }
        }
    }
}
#endif
