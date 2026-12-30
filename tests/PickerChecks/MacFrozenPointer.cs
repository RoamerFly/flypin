using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.VisualTree;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private sealed record FrozenReference(int Scale,int Left,int Top,byte[] Bytes);

    private static FrozenReference ReadFrozenReference(PixelPoint hotspot,int scale)
    {
        var bytes = new byte[1024*1024];
        int size = statusCursorSnapshot(hotspot.X,hotspot.Y,scale,out int x,out int y,bytes,bytes.Length);
        if (size <= 0) throw new IOException($"No native source cursor, code={size} scale={scale}");
        return new(scale,x,y,bytes[..size]);
    }

    private async Task VerifyMacPointer(IClassicDesktopStyleApplicationLifetime app,Process peer,string root,
        Window host,RegionPicker picker,PixelRect box,PixelRect expected,MacPeer inactive,Func<MacPeer> state,
        Action<PixelPoint> guard,nint before,FrozenReference reference,Action<string> note,CancellationToken stop)
    {
        bool menu = MacStatusInput.Case == "status-pointer-menu";
        var later = new PixelPoint(box.X+392,box.Y+114);
        var native = MacPointer.PickerInputWindow(host,false);
        int toggles=0, commands=0, enter=0;
        Key received=Key.None;
        host.AddHandler(KeyDownEvent,(_,e) => {
            received=e.Key;
            if (e.Key == Key.OemTilde) toggles++;
            if (e.Key == Key.Enter) enter++;
        },RoutingStrategies.Tunnel,true);
        async Task Wait(string step,Func<bool> ready)
        {
            var timer=Stopwatch.StartNew();
            while (!ready())
            {
                if (peer.HasExited || timer.Elapsed.TotalSeconds>5)
                    throw new IOException($"No {step}, key={received}, toggles={toggles}, command={commands}, " +
                        $"menu={picker.FrozenMenuOpen}, includes={picker.FrozenEnabled}");
                await Task.Delay(35,stop);
            }
        }
        void Session()
        {
            stop.ThrowIfCancellationRequested();
            if (!capturing || native==0 || native!=MacPointer.PickerInputWindow(host,false) || state()!=inactive ||
                !picker.StatusToolbar(expected) || MacPointer.FocusGeneration()!=before ||
                host.GetVisualDescendants().OfType<RegionPicker>().SingleOrDefault()!=picker)
                throw new IOException("Cursor session changed");
        }
        async Task Mouse(uint type,PixelPoint point,Action? special=null)
        {
            MacPointer.MacFocusMouse(type,point,() => {
                Session();
                if (special==null) guard(point);
                else special();
            });
            await Task.Delay(120,stop);
        }
        var original = picker.FrozenPixels(false,expected);
        using var icon = SKBitmap.Decode(reference.Bytes);
        int sx=reference.Left-expected.X, sy=reference.Top-expected.Y;
        if (icon==null || reference.Scale*box.Width!=expected.Width || sx<0 || sy<0 ||
            sx+icon.Width>expected.Width || sy+icon.Height>expected.Height ||
            RegionToolbarSettings.Read(Portable.Data).IncludeCursor)
            throw new IOException("Bad default pointer setting or source dimensions");
        if (original.Any(p => p!=original[0])) throw new IOException("Initial crop not cursor-free");
        await Mouse(5,later);
        // Require the real pointer to have moved into a different part of
        // the very same crop, so sampling at toggle time cannot pass.
        var current=ReadFrozenReference(later,reference.Scale);
        if (Math.Abs(current.Left-reference.Left)<140*reference.Scale) throw new IOException("Cursor did not move");
        note($"cursor default off, {icon.Width}x{icon.Height} original at {sx},{sy}, now at {current.Left-expected.X},{current.Top-expected.Y}");
        if (menu)
        {
            var (more,item)=picker.FrozenMenu();
            item.Click+=(_,_)=>commands++;
            static PixelPoint Center(Control c)=>c.PointToScreen(new Point(c.Bounds.Width/2,c.Bounds.Height/2));
            var point = Center(more);
            await Mouse(5,point);
            await Mouse(1,point);
            await Mouse(2,point);
            await Wait("open cursor option",()=>picker.FrozenMenuOpen && item.IsEffectivelyVisible &&
                item.IsEffectivelyEnabled && item.Bounds.Width>0 && item.Bounds.Height>0);
            await Task.Delay(200,stop);
            if (item.IsChecked) throw new IOException("Cursor option not initially clear");
            var at=Center(item);
            void PopupGuard()
            {
                if (!picker.FrozenMenuOpen || !inactive.Safe.Contains(at) || at!=Center(item) ||
                    !MacPointer.FrozenMenuTarget(host,item,at,peer.Id,inactive.Number))
                    throw new IOException($"Unsafe cursor menu target {at}, popup={TopLevel.GetTopLevel(item)?.GetType().Name}");
            }
            await Mouse(5,at,PopupGuard);
            if (!item.IsPointerOver) throw new IOException("Native hover missed cursor option");
            await Mouse(1,at,PopupGuard);
            await Mouse(2,at,PopupGuard);
            await Wait("cursor menu command",()=>!picker.FrozenMenuOpen && commands==1 && picker.FrozenEnabled);
        }
        else
        {
            for (int i=1;i<=3;i++)
            {
                MacPointer.FrozenGrave(() => { Session(); guard(later); });
                await Wait("grave change",()=>toggles==i && picker.FrozenEnabled==(i!=2));
                if (i==2 && !picker.FrozenPixels(false,expected).AsSpan().SequenceEqual(original))
                    throw new IOException("Toggling off did not restore the original crop");
            }
        }
        var shown=picker.FrozenPixels(true,expected);
        await Task.Delay(240,stop);
        MacPointer.MacFocusKey(36,() => { Session(); guard(later); });
        var restored=inactive with { Front=1 };
        await Wait("copy and source return",()=>!capturing && !app.Windows.Any(w=>w.IsVisible) &&
            MacPointer.FocusGeneration()!=before && state()==restored &&
            MacPointer.SafeMacTarget(peer.Id,inactive.Number,false,null,later));
        var generation=MacPointer.FocusGeneration();
        var png=new byte[4*1024*1024];
        int length=statusCopiedPNG(generation,png,png.Length);
        if (length<=0) throw new IOException($"Missing system image, stage={length}");
        using var output=SKBitmap.Decode(png.AsSpan(0,length));
        if (output==null || output.Width!=expected.Width || output.Height!=expected.Height ||
            !output.Pixels.AsSpan().SequenceEqual(shown) || enter!=1 || commands!=(menu?1:0) || toggles!=(menu?0:3) ||
            MacPointer.FocusGeneration()!=generation || state()!=restored || RegionToolbarSettings.Read(Portable.Data).IncludeCursor)
            throw new IOException("Preview, system pixels, input counts or saved preferences differ");
        int visible=0,solid=0,matched=0;
        for (int y=0;y<output.Height;y++)
        for (int x=0;x<output.Width;x++)
        {
            var pixel=output.GetPixel(x,y);
            if (x<sx || y<sy || x>=sx+icon.Width || y>=sy+icon.Height)
            {
                if (pixel!=original[y*output.Width+x]) throw new IOException($"Unexpected UI or later cursor at {x},{y}");
                continue;
            }
            if (pixel!=original[y*output.Width+x]) visible++;
            var color=icon.GetPixel(x-sx,y-sy);
            if (color.Alpha<250) continue;
            solid++;
            if (Math.Abs(pixel.Red-color.Red)<=12 && Math.Abs(pixel.Green-color.Green)<=12 &&
                Math.Abs(pixel.Blue-color.Blue)<=12) matched++;
        }
        note($"cursor grave={toggles} menu={commands}, native={matched}/{solid}, visible={visible}, " +
            $"NSPasteboard {shown.Length} pixels matched preview, clean elsewhere, preference off, source restored");
        if (solid<16 || visible<16 || matched<solid*.96) throw new IOException($"Incorrect original cursor {matched}/{solid}");
        File.WriteAllBytes(Path.Combine(root,"pointer.png"),png.AsSpan(0,length));
    }
}

internal sealed partial class RegionPicker
{
    internal bool FrozenEnabled => frameControls?.IncludesCursor==true;
    internal bool FrozenMenuOpen => moreMenu?.IsOpen==true;
    internal (Button,MenuItem) FrozenMenu()
    {
        if (moreButton is not { IsEffectivelyVisible:true,IsEffectivelyEnabled:true } button ||
            moreMenu?.ItemsSource==null) throw new IOException("Missing More menu");
        return (button,moreMenu.ItemsSource.OfType<MenuItem>().Single(i=>i.Header?.ToString()=="在截图中显示鼠标指针"));
    }
    internal SKColor[] FrozenPixels(bool active,PixelRect area)
    {
        if (depth!=0 || guideWarning || !StatusToolbar(area) || frameControls is not { Busy:false } ||
            FrozenEnabled!=active || layerWarning!=null || snapPixels==null)
            throw new IOException("Invalid frozen pointer frame");
        var pixels=new SKColor[area.Width*area.Height];
        for (int y=0;y<area.Height;y++)
        for (int x=0;x<area.Width;x++) pixels[y*area.Width+x]=snapPixels.GetPixel(area.X+x,area.Y+y);
        return pixels;
    }
}

internal static partial class MacPointer
{
    internal static void FrozenGrave(Action guard)
    {
        const ushort key=50; // kVK_ANSI_Grave
        PostChecked(CGEventCreateKeyboardEvent(0,key,1),guard,key);
        PostChecked(CGEventCreateKeyboardEvent(0,key,0),guard,key);
    }

    internal static bool FrozenMenuTarget(Window host,MenuItem item,PixelPoint at,int source,int number)
    {
        RequireMacInput();
        if (!host.IsVisible || host.Title!="选择截图区域" || !item.IsEffectivelyVisible || !item.IsEffectivelyEnabled ||
            MacFocusOwner(source)!="picker-app" || !VisibleWindows().TryGetValue((uint)number,out var owner) ||
            owner.Pid!=source || ActiveDisplays() is not [var area] || !area.Contains(at)) return false;
        var root=TopLevel.GetTopLevel(item);
        if (root==host) return SafeMacTarget(source,number,false,host,at);
        var handle=root?.TryGetPlatformHandle();
        var popup=handle switch {
            IMacOSTopLevelPlatformHandle mac => Send(mac.NSView,sel_registerName("window")),
            {HandleDescriptor:"NSWindow"} => handle.Handle,
            {HandleDescriptor:"NSView"} => Send(handle.Handle,sel_registerName("window")),
            _ => 0
        };
        var app=Send(objc_getClass("NSApplication"),sel_registerName("sharedApplication"));
        var key=Send(app,sel_registerName("keyWindow"));
        if (popup==0 || key==0 || key!=popup && key!=NativeWindow(host) ||
            Send(app,sel_registerName("modalWindow"))!=0) return false;
        var hit=AtPoint(objc_getClass("NSWindow"),sel_registerName("windowNumberAtPoint:belowWindowWithWindowNumber:"),
            new Pair { X=at.X,Y=area.Height-at.Y },0);
        return hit>0 && hit==Send(popup,sel_registerName("windowNumber")) &&
            WithObject(app,sel_registerName("windowWithWindowNumber:"),hit)==popup;
    }
}
