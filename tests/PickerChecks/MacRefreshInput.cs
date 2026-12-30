using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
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
        // Only send keys to the same active FlyPin key window in that state.
        void Keys()
        {
            stop.ThrowIfCancellationRequested();
            if (peer.HasExited || state() != inactive || !capturing || MacPointer.FocusGeneration() != before ||
                native == 0 || MacPointer.PickerInputWindow(host,false) != native)
                throw new IOException("Refresh session changed");
            if (host.Opacity == 1) guard(center);
            else if (!picker.MacRefreshing || !MacPointer.RefreshKeyTarget(peer.Id,inactive.Number,host,native,center))
                throw new IOException("Unsafe transparent picker key target");
        }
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
            var tool = picker.MacArrowButton();
            await Mouse(5,tool);
            await Mouse(1,tool);
            await Mouse(2,tool);
            await Wait("select arrow",() => picker.MacArrowSelected);
            phase = "draw arrow";
            var from = new PixelPoint(center.X+156,center.Y);
            var to = new PixelPoint(center.X-156,center.Y);
            await Mouse(5,from);
            await Mouse(1,from);
            await Mouse(6,center);
            await Mouse(6,to);
            await Mouse(2,to);
            await Mouse(5,new PixelPoint(box.X+400,box.Y+185));
            await Task.Delay(200,stop);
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
                phase = "press F5";
                MacPointer.RefreshF5(true,Keys);
                try
                {
                    await Wait("live underlay",() => downs == cycle && picker.MacRefreshing && host.Opacity == 0);
                    await Scroll(cancel ? 1 : 3);
                    phase = "live pixels";
                    await Sample(second,null);
                    note($"F5 cycle {cycle} held, peer scrolled, new page visible without arrow");
                    if (cancel)
                    {
                        MacPointer.MacFocusKey(53,Keys);
                        await Wait("Esc during F5",() => !picker.MacRefreshing && host.Opacity == 1);
                    }
                }
                finally { MacPointer.RefreshF5(false,Keys); }
                await Wait("release F5",() => ups == cycle && !picker.MacRefreshing && host.Opacity == 1,12);
                await Task.Delay(350,stop);
                phase = cancel ? "abandoned frame" : "accepted frame";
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
                downs != 2 || ups != 2 || enter != 1 || state() != returned || MacPointer.FocusGeneration() != generation)
                throw new IOException("Unexpected copy dimensions, input count or focus");
            CheckBand(result,second,ink);
            note($"F5 down/up=2/2, Enter returned to source, NSPasteboard {expected.Size} new pixels and original arrow");
        }
        catch (Exception error)
        {
            throw new IOException($"F5 {phase}, down/up={downs}/{ups}, opacity={host.Opacity}, " +
                $"busy={picker.MacRefreshing}, {error.Message}",error);
        }
    }
}

internal sealed partial class RegionPicker
{
    internal bool MacRefreshing => frameControls?.Busy == true;
    internal bool MacArrowSelected => inkMode && ink?.Tool == PinTool.Arrow;
    internal PixelPoint MacArrowButton()
    {
        if (!toolButtons.TryGetValue(RegionAction.Arrow,out var button) || !button.IsEffectivelyVisible ||
            !button.IsEffectivelyEnabled || button.Bounds.Width <= 0 || button.Bounds.Height <= 0)
            throw new IOException("No arrow toolbar button");
        return button.PointToScreen(new Point(button.Bounds.Width/2,button.Bounds.Height/2));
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
