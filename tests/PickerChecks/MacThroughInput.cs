using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // F04-15. The More command is the existing routed setup. All subsequent
    // button presses, including the NSMenu selection, go through macOS.
    private async Task TestMacThrough(IClassicDesktopStyleApplicationLifetime app,Process peer,string root,
        CancellationToken stop,MacPeer baseline,Func<MacPeer> state,TrayIcon icon,
        PixelPoint status,Func<PixelPoint> statusPointNow,Action<string> note)
    {
        var safe = baseline.Safe;
        PixelRect[] boxes = [new(safe.X+80,safe.Y+130,240,160),new(safe.X+460,safe.Y+130,240,160)];
        PixelPoint Center(int i) => new(boxes[i].X+120,boxes[i].Y+80);
        if (pins.Count!=0 || !MacPointer.SafeMacTarget(peer.Id,baseline.Number,false,null,Center(0)) ||
            !MacPointer.SafeMacTarget(peer.Id,baseline.Number,false,null,Center(1)))
            throw new IOException("Unsafe initial receiver");
        var batch = icon.Menu!.Items.OfType<NativeMenuItem>().Single(i => i.Header=="退出全部贴图的鼠标穿透");
        int commands=0, received=0;
        int[] pressed=[0,0], expected=[0,0];
        var pair = new PinWindow[2];
        void Count(object? sender,EventArgs args) => commands++;
        string stage="setup";
        string Counts() => $"pin={pressed[0]}/{pressed[1]} peer={state().Down}/{state().Up} " +
            $"batch={commands} menuStage={statusCopyStage()}";
        void Session()
        {
            stop.ThrowIfCancellationRequested();
            if (peer.HasExited || tray!=icon || !icon.IsVisible || capturing || editorOpens!=0 ||
                state().Number!=baseline.Number || state().Safe!=safe || MacPointer.MacFocusOwner(peer.Id) is not ("source" or "picker-app") ||
                !pins.SequenceEqual(pair) || app.Windows.Any(w => w.IsVisible && !pair.Any(p => w==p || w==p.MacRecovery)))
                throw new IOException("Unexpected foreground, pin or source change");
        }
        async Task Wait(Func<bool> done)
        {
            var timer=Stopwatch.StartNew();
            while (!done())
            {
                Session();
                if (timer.ElapsedMilliseconds>2600) throw new IOException("Timeout, "+Counts());
                await Task.Delay(35,stop);
            }
        }
        bool Delivered() => pressed.SequenceEqual(expected) && state() is var s &&
            s.Down==received && s.Up==received && s.Wheel==0 && s.Esc+s.Enter+s.F1+s.F6==0;
        void CheckPair(bool left,bool right)
        {
            Session();
            for (int i=0;i<2;i++)
            {
                var pin=pair[i];
                bool through=i==0 ? left : right;
                double opacity=i==1 ? .35 : through ? .50 : .74;
                if (!pin.IsVisible || !pin.Topmost || pin.MacPicture!=boxes[i] || pin.IsHitTestVisible==through ||
                    Math.Abs(pin.Opacity-opacity)>.001 || !through && pin.MacRecovery!=null)
                    throw new IOException($"Pin {i} area={pin.MacPicture} expected={boxes[i]} " +
                        $"opacity={pin.Opacity} input={pin.IsHitTestVisible} bar={pin.MacRecovery?.IsVisible}");
                MacPointer.CheckPinTarget(pin,peer.Id,baseline.Number,Center(i),through);
            }
            if (!Delivered()) throw new IOException("Unexpected delivery, "+Counts());
        }
        void Mouse(uint action,Window window,PixelPoint point,bool pass=false) =>
            MacPointer.MacFocusMouse(action,point,() =>
            {
                Session();
                if (!safe.Contains(point)) throw new IOException("Outside receiver");
                MacPointer.CheckPinTarget(window,peer.Id,baseline.Number,point,pass);
            });
        async Task Press(int i,bool pass)
        {
            var point=Center(i);
            stage=$"pin {i} through={pass} at {point}";
            Mouse(5,pair[i],point,pass);
            await Task.Delay(180,stop);
            Mouse(1,pair[i],point,pass);
            Mouse(2,pair[i],point,pass);
            if (pass) received++; else expected[i]++;
            await Wait(Delivered);
            if (pass)
            {
                var file=Path.Combine(root,$"click-{received}");
                await Wait(() => File.Exists(file));
                if (File.ReadAllText(file)!=$"{point.X} {point.Y}") throw new IOException("Peer click location changed");
            }
            await Task.Delay(100,stop);
        }

        batch.Click+=Count;
        try
        {
            for (int i=0;i<2;i++)
            {
                using var pixels=new SKBitmap(240,160,SKColorType.Bgra8888,SKAlphaType.Premul);
                pixels.Erase(i==0 ? SKColors.Teal : SKColors.Coral);
                PinSelection(pixels,boxes[i],[],null);
                var pin=pair[i]=pins[i];
                pin.ApplyPreferences(pinSession with { PinOpacity=i==0 ? 74 : 35 });
                // Keep a native move loop from starting on an ordinary press.
                pin.LockForMacThrough();
                int slot=i;
                pin.AddHandler(InputElement.PointerPressedEvent,(_,e) =>
                {
                    if (e.GetCurrentPoint(pin).Properties.IsLeftButtonPressed) pressed[slot]++;
                },RoutingStrategies.Tunnel,true);
            }
            // Window visibility can precede the first composited frame on
            // a transparent AppKit surface. Poll only the original centers.
            // No event is sent until both NSWindow hits and both independent
            // WindowServer stack checks agree for three consecutive samples.
            stage="initial pin targets";
            var ready=Stopwatch.StartNew();
            int consecutive=0;
            var samples=new HashSet<(int,int)>();
            while (consecutive<3)
            {
                await Task.Delay(90,stop);
                Session();
                var hits=(MacPointer.PinTargetStage(pair[0],peer.Id,baseline.Number,Center(0),false),
                    MacPointer.PinTargetStage(pair[1],peer.Id,baseline.Number,Center(1),false));
                samples.Add(hits);
                consecutive=hits==(1,1) ? consecutive+1 : 0;
                if (ready.ElapsedMilliseconds>6000)
                    throw new IOException($"Unstable original AppKit targets {string.Join("/",samples)}, "+
                        $"last={hits}, -10=source -11=none -12=own -4=other, {Counts()}");
            }
            note($"pin targets stable after {ready.ElapsedMilliseconds}ms, samples={string.Join("/",samples)}");
            CheckPair(false,false);
            await Press(0,false);
            await Press(1,false);
            CheckPair(false,false);
            stage="More command";
            foreach (var pin in pair) pin.StartMacThrough();
            await Task.Delay(300,stop);
            CheckPair(true,true);
            await Press(0,true);
            await Press(1,true);
            CheckPair(true,true);
            note($"More routed command, both native windows above peer, 74/35 to 50/35, CGEvent clicks at {Center(0)} and {Center(1)}, {Counts()}");

            stage="left edge";
            var edge=new PixelPoint(boxes[0].X+2,boxes[0].Y+2);
            Mouse(5,pair[0],edge,true);
            await Wait(() => pair[0].MacRecovery?.IsVisible==true && pair[1].MacRecovery?.IsVisible!=true);
            var bar=pair[0].MacRecovery!;
            var button=bar.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string=="退出鼠标穿透");
            await Wait(() => button.IsEffectivelyVisible && button.Bounds.Width>0);
            await Task.Delay(220,stop);
            if (bar.Owner!=pair[0] || !bar.Topmost || bar.ShowActivated || bar.Position!=new PixelPoint(boxes[0].X,boxes[0].Y-34))
                throw new IOException($"Incorrect recovery bar {bar.Position} owner={bar.Owner==pair[0]}");
            var at=button.PointToScreen(new Point(button.Bounds.Width/2,button.Bounds.Height/2));
            stage=$"hover exit at {at}";
            Mouse(5,bar,at);
            await Task.Delay(400,stop);
            // An inactive app may never receive mouse-enter. Require the
            // actual cursor, unchanged button center and AppKit hit instead.
            MacPointer.Displays(out var cursor);
            if (!bar.IsVisible || !button.IsEffectivelyVisible || !button.IsEffectivelyEnabled || cursor!=at ||
                button.PointToScreen(new Point(button.Bounds.Width/2,button.Bounds.Height/2))!=at)
                throw new IOException($"Bar visible={bar.IsVisible}, cursor={cursor} over={bar.IsPointerOver}/{button.IsPointerOver}");
            int exits=0;
            button.Click+=(_,_) => exits++;
            stage="exit current pin";
            Mouse(1,bar,at);
            Mouse(2,bar,at);
            await Wait(() => exits==1 && pair[0].IsHitTestVisible && !bar.IsVisible);
            CheckPair(false,true);
            await Press(0,false);
            await Press(1,true);
            CheckPair(false,true);
            note($"CGEvent left edge {edge}, owned exit button {at}, left restored 74 right still passing 35, {Counts()}");

            stage="status item";
            pair[0].StartMacThrough();
            await Task.Delay(220,stop);
            CheckPair(true,true);
            void Guard()
            {
                Session();
                if (statusPointNow()!=status || pair.Any(p => p.IsHitTestVisible)) throw new IOException("Tray target changed");
            }
            MacPointer.MacFocusMouse(5,status,Guard);
            await Task.Delay(350,stop);
            MacPointer.StatusRightClick(status,Guard);
            stage="NSMenu batch command";
            await Wait(() => commands==1 && pair.All(p => p.IsHitTestVisible));
            await Task.Delay(300,stop);
            statusMenuCounts(out int began,out int ended,out int cancelled,0);
            if ((began,ended,cancelled)!=(1,1,0) || statusCopyStage()!=2 || commands!=1)
                throw new IOException($"Unexpected menu lifecycle {began}/{ended}/{cancelled}, {Counts()}");
            CheckPair(false,false);
            await Press(0,false);
            await Press(1,false);
            CheckPair(false,false);
            note($"CGEvent NSStatusItem and NSMenu batch, both restored 74/35, unchanged geometry {boxes[0]} / {boxes[1]}, {Counts()}");
        }
        catch (Exception e) { throw new IOException($"F04-15 {stage}, {e.Message}",e); }
        finally
        {
            batch.Click-=Count;
            foreach (var pin in pins.ToArray()) pin.ExitSession(false);
        }
    }
}

internal sealed partial class PinWindow
{
    internal void LockForMacThrough() => ToggleLock();
    internal Window? MacRecovery => exitBar;
    internal PixelRect MacPicture => new(Position.X+InsetPixels(1),Position.Y+InsetPixels(1),
        (int)Math.Round(ClientSize.Width)-2*InsetPixels(1),(int)Math.Round(ClientSize.Height)-2*InsetPixels(1));
    internal void StartMacThrough()
    {
        var more=((Border)Content!).ContextMenu!.Items.OfType<MenuItem>().Single(i => i.Header as string=="更多操作");
        more.Items.OfType<MenuItem>().Single(i => i.Header as string=="鼠标穿透" && i.IsEnabled && i.IsVisible)
            .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    }
}

internal static partial class MacPointer
{
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    [DllImport("libMacStatusInput.dylib")] private static extern int statusPinTarget(
        nint window,int sourcePID,int number,int x,int y,int through);

    internal static int PinTargetStage(Window window,int source,int number,PixelPoint point,bool through)
    {
        RequireMacInput();
        return statusPinTarget(NativeWindow(window),source,number,point.X,point.Y,through ? 1 : 0);
    }
    internal static void CheckPinTarget(Window window,int source,int number,PixelPoint point,bool through)
    {
        int stage=PinTargetStage(window,source,number,point,through);
        if (stage!=(through ? 2 : 1))
            throw new IOException($"Unsafe pin target at {point}, code={stage}, through={through} visible={window.IsVisible}");
    }
}
