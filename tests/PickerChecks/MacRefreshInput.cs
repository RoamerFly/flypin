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
    private static async Task DrawMacArrow(RegionPicker picker,PixelRect box,Func<uint,PixelPoint,Task> mouse,
        CancellationToken stop)
    {
        var tool = picker.MacToolButton(RegionAction.Arrow);
        var at = tool.PointToScreen(new Point(tool.Bounds.Width/2,tool.Bounds.Height/2));
        await mouse(5,at);
        await mouse(1,at);
        await mouse(2,at);
        var timer = Stopwatch.StartNew();
        while (!picker.MacArrowSelected)
        {
            if (timer.Elapsed.TotalSeconds > 4) throw new IOException("Arrow was not selected");
            await Task.Delay(35,stop);
        }
        var center = new PixelPoint(box.X+box.Width/2,box.Y+box.Height/2);
        var from = new PixelPoint(center.X+156,center.Y);
        var to = new PixelPoint(center.X-156,center.Y);
        await mouse(5,from);
        await mouse(1,from);
        await mouse(6,center);
        await mouse(6,to);
        await mouse(2,to);
        await mouse(5,new PixelPoint(box.X+400,box.Y+185));
        await Task.Delay(200,stop);
    }

    private async Task VerifyMacRefresh(IClassicDesktopStyleApplicationLifetime app, Process peer, string root,
        Window host, RegionPicker picker, PixelRect box, PixelRect expected, MacPeer inactive, Func<MacPeer> state,
        Action<PixelPoint> guard, nint before, Action<string> note, CancellationToken stop)
    {
        var center = new PixelPoint(box.X + box.Width/2,box.Y + box.Height/2);
        var band = new PixelRect(center.X-42,center.Y-26,84,52);
        var native = MacPointer.PickerInputWindow(host,false);
        var first = new SKColor(46,184,145);
        var second = new SKColor(41,61,204);
        string phase = "arrow button";
        int downs = 0, ups = 0, enter = 0;
        bool buttonCase = MacStatusInput.Case == "status-refresh-button";
        int presses = 0, releases = 0;
        IPointer? heldPointer = null;
        host.AddHandler(KeyDownEvent,(_,e) => {
            if (e.Key == Key.F5) downs++;
            if (e.Key == Key.Enter) enter++;
        },RoutingStrategies.Tunnel,true);
        host.AddHandler(KeyUpEvent,(_,e) => { if (e.Key == Key.F5) ups++; },RoutingStrategies.Tunnel,true);
        async Task Wait(string step,Func<bool> ready,int seconds=4)
        {
            phase = step;
            var timer = Stopwatch.StartNew();
            while (!ready())
            {
                if (peer.HasExited || timer.Elapsed.TotalSeconds > seconds)
                    throw new IOException("No response at " + phase);
                await Task.Delay(35,stop);
            }
        }
        async Task Mouse(uint action,PixelPoint point)
        {
            MacPointer.MacFocusMouse(action,point,() => guard(point));
            await Task.Delay(100,stop);
        }
        // Opacity zero can expose the NSScrollView to mouse hit testing.
        // Only send keys to that same picker. A toolbar gesture ends with
        // one matching up event at the original captured button location.
        void VerifyTarget(PixelPoint point)
        {
            stop.ThrowIfCancellationRequested();
            if (peer.HasExited || state() != inactive || !capturing || MacPointer.FocusGeneration() != before ||
                native == 0 || MacPointer.PickerInputWindow(host,false) != native)
                throw new IOException("Refresh session changed");
            if (host.Opacity == 1) guard(point);
            else if (!inactive.Safe.Contains(point) || !picker.MacRefreshing ||
                     !MacPointer.RefreshKeyTarget(peer.Id,inactive.Number,host,native,point))
                throw new IOException("Unsafe transparent picker key target");
        }
        void Keys() => VerifyTarget(center);
        async Task Scroll(int step)
        {
            Keys();
            string name = "scroll-" + step, ack = Path.Combine(root,"scrolled");
            File.WriteAllText(Path.Combine(root,name),"scroll");
            await Wait(name,() => File.Exists(ack) && File.ReadAllText(ack) == name);
            await Task.Delay(200,stop);
            Keys();
        }
        static bool Near(SKColor a,SKColor b) => Math.Abs(a.Red-b.Red) <= 32 &&
            Math.Abs(a.Green-b.Green) <= 32 && Math.Abs(a.Blue-b.Blue) <= 32;
        static void CheckBand(SKBitmap pixels,SKColor background,SKColor? ink)
        {
            int x = pixels.Width/2, y = pixels.Height/2;
            if (!Near(pixels.GetPixel(6,6),background) || !Near(pixels.GetPixel(pixels.Width-7,pixels.Height-7),background))
                throw new IOException($"Wrong backing color, expected={background}, actual={pixels.GetPixel(6,6)}, " +
                    $"center={pixels.GetPixel(x,y)}");
            if (ink is not SKColor arrow)
            {
                if (pixels.Pixels.Any(pixel => !Near(pixel,background))) throw new IOException("Overlay remained visible");
                return;
            }
            // A continuous section across the arrow shaft survives both
            // display scales, regardless of rounding at its antialiased edges.
            if (!Enumerable.Range(y-3,7).Any(row =>
                Enumerable.Range(x-20,40).All(col => Near(pixels.GetPixel(col,row),arrow))))
                throw new IOException("Missing original arrow across selection center");
        }
        async Task Sample(SKColor background,SKColor? arrow)
        {
            Keys();
            using var pixels = await DesktopCapture.Grab(band,true,stop);
            Keys();
            if (pixels == null || pixels.Width != band.Width * (expected.Width/box.Width) ||
                pixels.Height != band.Height * (expected.Height/box.Height))
                throw new IOException("Unexpected screen sample bounds");
            try { CheckBand(pixels,background,arrow); }
            catch (IOException error)
            {
                string proof = Path.Combine(root,"peer-color");
                var page = File.Exists(proof) ? File.ReadAllText(proof) : "initial";
                throw new IOException($"{error.Message}, peer={page}, {MacPointer.RefreshLayer(native)}",error);
            }
        }

        try
        {
            await DrawMacArrow(picker,box,Mouse,stop);
            var (original,mark) = picker.MacRefreshState(expected);
            var ink = new SKColor(mark.Color);
            var initial = original.GetPixel(expected.X+60,expected.Y+60);
            if (!Near(initial,first) || Near(ink,first) || Near(ink,second)) throw new IOException("Bad test colors");
            await Sample(first,ink);
            note($"F5 real F1 drag {expected}, toolbar arrow drawn and initial screen verified");
            foreach (int cycle in new[] { 1,2 })
            {
                bool cancel = cycle == 1;
                if (!cancel) await Scroll(2);
                bool viaButton = buttonCase && !cancel;
                bool keyHeld = !viaButton;
                var refresh = picker.MacToolButton(RegionAction.Refresh);
                var buttonPoint = refresh.PointToScreen(new Point(refresh.Bounds.Width/2,refresh.Bounds.Height/2));
                if (viaButton)
                {
                    phase = "press refresh button";
                    refresh.AddHandler(PointerPressedEvent,(_,e) => {
                        if (!e.GetCurrentPoint(refresh).Properties.IsLeftButtonPressed) return;
                        heldPointer = e.Pointer;
                        presses++;
                    },RoutingStrategies.Tunnel,true);
                    refresh.AddHandler(PointerReleasedEvent,(_,_) => releases++,RoutingStrategies.Tunnel,true);
                    await Mouse(5,buttonPoint);
                    MacPointer.MacFocusMouse(1,buttonPoint,() => guard(buttonPoint));
                }
                else
                {
                    phase = "press F5";
                    MacPointer.RefreshF5(true,Keys);
                }
                try
                {
                    await Wait("live underlay",() => downs + presses == cycle && picker.MacRefreshing && host.Opacity == 0);
                    await Scroll(cancel ? 1 : 3);
                    phase = "live pixels";
                    await Sample(second,null);
                    note($"F5 cycle {cycle} {(viaButton ? "refresh button" : "key")} held, peer scrolled, new page visible without arrow");
                    if (cancel)
                    {
                        if (buttonCase)
                        {
                            // Esc arrives after release while the production
                            // refresh task is pending, never via a test hook.
                            MacPointer.RefreshF5(false,Keys);
                            keyHeld = false;
                            await Wait("F5 up",() => ups == 1);
                            if (!picker.MacRefreshing || host.Opacity != 0)
                                throw new IOException("Refresh completed before Esc");
                        }
                        MacPointer.MacFocusKey(53,Keys);
                        await Wait("Esc",() => !picker.MacRefreshing && host.Opacity == 1);
                    }
                }
                finally
                {
                    if (keyHeld) MacPointer.RefreshF5(false,Keys);
                    if (viaButton) MacPointer.MacFocusMouse(2,buttonPoint,() => {
                        VerifyTarget(buttonPoint);
                        if (presses != 1 || releases != 0 || !refresh.IsPressed ||
                            heldPointer?.Captured is not Visual captured ||
                            captured != refresh && !captured.GetVisualAncestors().Contains(refresh) ||
                            refresh.PointToScreen(new Point(refresh.Bounds.Width/2,refresh.Bounds.Height/2)) != buttonPoint)
                            throw new IOException("No matching captured refresh button");
                    });
                }
                await Wait("release",() => ups + releases == cycle && !picker.MacRefreshing && host.Opacity == 1,12);
                await Task.Delay(350,stop);
                phase = buttonCase
                    ? cancel ? "Esc after F5 key-up" : "refresh button accepted frame"
                    : cancel ? "abandoned frame" : "accepted frame";
                var (frame,retained) = picker.MacRefreshState(expected);
                var color = frame.GetPixel(expected.X+60,expected.Y+60);
                if (ReferenceEquals(original,frame) != cancel || !ReferenceEquals(mark,retained) ||
                    (cancel ? color != initial : !Near(color,second)))
                    throw new IOException("Selection frame or arrow changed unexpectedly");
                await Sample(cancel ? first : second,ink);
                note($"F5 {phase}, same picker, bounds, toolbar and arrow, backing pixels verified");
            }
            phase = "copy";
            MacPointer.MacFocusKey(36,Keys);
            var returned = inactive with { Front=1 };
            await Wait("Enter copy and return",() => !capturing && !app.Windows.Any(w => w.IsVisible) &&
                MacPointer.FocusGeneration() != before && state() == returned &&
                MacPointer.SafeMacTarget(peer.Id,inactive.Number,false,null,center));
            var generation = MacPointer.FocusGeneration();
            var png = new byte[4 * 1024 * 1024];
            int size = statusCopiedPNG(generation,png,png.Length);
            if (size <= 0) throw new IOException($"No stable native image, stage={size}");
            using var result = SKBitmap.Decode(png.AsSpan(0,size));
            if (result == null || result.Width != expected.Width || result.Height != expected.Height ||
                downs != (buttonCase ? 1 : 2) || downs != ups || presses != (buttonCase ? 1 : 0) || releases != presses ||
                enter != 1 || state() != returned || MacPointer.FocusGeneration() != generation)
                throw new IOException("Unexpected copy dimensions, input count or focus");
            CheckBand(result,second,ink);
            note($"F5 down/up={downs}/{ups}, button={presses}/{releases}, Enter returned to source, NSPasteboard {expected.Size} new pixels and original arrow");
        }
        catch (Exception error)
        {
            throw new IOException($"F5 {phase}, down/up={downs}/{ups}, button={presses}/{releases}, opacity={host.Opacity}, " +
                $"busy={picker.MacRefreshing}, {error.Message}",error);
        }
    }
}

internal sealed partial class RegionPicker
{
    internal bool MacRefreshing => frameControls?.Busy == true;
    internal bool MacArrowSelected => inkMode && ink?.Tool == PinTool.Arrow;
    internal Button MacToolButton(RegionAction action)
    {
        if (!toolButtons.TryGetValue(action,out var button) || !button.IsEffectivelyVisible ||
            !button.IsEffectivelyEnabled || button.Bounds.Width <= 0 || button.Bounds.Height <= 0)
            throw new IOException("No toolbar button for " + action);
        return button;
    }
    internal (SKBitmap,PinMark) MacRefreshState(PixelRect expected)
    {
        if (!StatusToolbar(expected) || frameControls is not { Busy:false,IncludesCursor:false } ||
            !toolButtons.TryGetValue(RegionAction.Refresh,out var button) || !button.IsEffectivelyVisible ||
            !button.IsEffectivelyEnabled || snapPixels == null || layerWarning != null ||
            ink?.Marks is not [{ Tool:PinTool.Arrow } arrow])
            throw new IOException($"Invalid picker after drawing, marks={ink?.Marks.Length}, warning={layerWarning != null}");
        return (snapPixels,arrow);
    }
}

internal static partial class MacPointer
{
    [DllImport(Obj,EntryPoint="objc_msgSend")]
    private static extern double RefreshAlpha(nint window,nint selector);
    internal static string RefreshLayer(nint native) =>
        $"alpha={RefreshAlpha(native,sel_registerName("alphaValue"))} opaque={CanKey(native,sel_registerName("isOpaque"))}";

    internal static void RefreshF5(bool down,Action guard) =>
        PostChecked(CGEventCreateKeyboardEvent(0,96,down ? (byte)1 : (byte)0),guard,96);

    internal static bool RefreshKeyTarget(int source,int number,Window host,nint native,PixelPoint point)
    {
        RequireMacInput();
        if (source <= 0 || number <= 0 || !VisibleWindows().TryGetValue((uint)number,out var owner) ||
            owner.Pid != source || ActiveDisplays() is not [var area] || !area.Contains(point) ||
            MacFocusOwner(source) != "picker-app" || !host.IsActive || !host.IsVisible || host.Opacity != 0 ||
            host.Title != "选择截图区域" || native == 0 || PickerInputWindow(host,false) != native) return false;
        var app = Send(objc_getClass("NSApplication"),sel_registerName("sharedApplication"));
        if (Send(app,sel_registerName("keyWindow")) != native || Send(app,sel_registerName("modalWindow")) != 0)
            return false;
        var target = AtPoint(objc_getClass("NSWindow"),
            sel_registerName("windowNumberAtPoint:belowWindowWithWindowNumber:"),
            new Pair { X = point.X, Y = area.Height - point.Y },0);
        return target > 0 && (target == number || target == Send(native,sel_registerName("windowNumber")));
    }
}
