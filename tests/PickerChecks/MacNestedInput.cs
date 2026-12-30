using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.VisualTree;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    [DllImport("libMacStatusInput.dylib")]
    private static extern int statusCursorSnapshot(int x,int y,int scale,out int left,out int top,
        [Out] byte[] output,int capacity);

    private async Task VerifyMacNested(IClassicDesktopStyleApplicationLifetime app,Process peer,string root,
        Window host,RegionPicker parent,PixelRect box,PixelRect expected,MacPeer inactive,Func<MacPeer> state,
        Action<PixelPoint> guard,nint before,Action<string> note,CancellationToken stop)
    {
        var native = MacPointer.PickerInputWindow(host,false);
        var safe = inactive.Safe;
        var scale = expected.Width/box.Width;
        var center = new PixelPoint(box.X+box.Width/2,box.Y+box.Height/2);
        // Never export the whole desktop. Include only the controlled peer's
        // interior and our own parent selection, toolbar, tip and cursor.
        var area = new PixelRect(safe.X+4,safe.Y+8,Math.Min(840,safe.Width-8),Math.Min(470,safe.Height-16));
        var crop = new PixelRect(area.X*scale,area.Y*scale,area.Width*scale,area.Height*scale);
        var child = (RegionPicker?)null;
        RegionPicker? Current() => host.GetVisualDescendants().OfType<RegionPicker>().SingleOrDefault();
        async Task Wait(string step,Func<bool> ready)
        {
            var watch = Stopwatch.StartNew();
            while (!ready())
            {
                if (peer.HasExited || watch.Elapsed.TotalSeconds > 6) throw new IOException("Timeout at "+step);
                await Task.Delay(35,stop);
            }
        }
        void Guard(PixelPoint point)
        {
            stop.ThrowIfCancellationRequested();
            if (native == 0 || native != MacPointer.PickerInputWindow(host,false) ||
                !capturing || state() != inactive || MacPointer.FocusGeneration() != before ||
                !safe.Contains(point) || Current() != (child ?? parent) ||
                !app.Windows.Where(w => w.IsVisible).SequenceEqual([host]))
                throw new IOException("Changed picker or source before nested input");
            if (child == null) guard(point);
            else if (!child.MacChildLayer ||
                !MacPointer.SafeMacTarget(peer.Id,inactive.Number,false,host,point,nested:true))
                throw new IOException("Unsafe child selector input");
        }
        async Task Mouse(uint action,PixelPoint point)
        {
            MacPointer.MacFocusMouse(action,point,() => Guard(point));
            await Task.Delay(100,stop);
        }

        await DrawMacArrow(parent,box,Mouse,stop);
        var (frame,mark) = parent.MacNestedState(expected);
        var sourceColor = frame.GetPixel(expected.X+30,expected.Y+30);
        var save = parent.MacToolButton(RegionAction.Save);
        var target = save.PointToScreen(new Point(save.Bounds.Width/2,save.Bounds.Height/2));
        await Mouse(5,target);
        await Wait("visible Save caption",() => parent.MacSaveCaption(save));
        await Task.Delay(350,stop);
        Guard(target);
        var (bar,tip) = parent.MacNestedOverlay(save,scale);
        if (!crop.Contains(bar) || !crop.Contains(tip) || !crop.Contains(expected))
            throw new IOException($"Unsafe overlay extent, bar={bar} tip={tip} crop={crop}");
        var bytes = new byte[1024*1024];
        int length = statusCursorSnapshot(target.X,target.Y,scale,out int left,out int top,bytes,bytes.Length);
        if (length <= 0) throw new IOException($"AppKit hover cursor unavailable, code={length}");
        using var cursor = SKBitmap.Decode(bytes.AsSpan(0,length));
        if (cursor == null || !crop.Contains(new PixelRect(left,top,cursor.Width,cursor.Height)))
            throw new IOException("Cursor outside controlled crop");
        note($"parent {expected} arrow, save hover {target}, bar {bar}, tip {tip}, cursor {left},{top} {cursor.Width}x{cursor.Height}");
        MacPointer.MacFocusKey(122,() => Guard(target));
        await Wait("second system F1",() => Current()?.MacChildLayer == true &&
            host.Title == "选择截图区域 · 第 1 层");
        child = Current()!;
        await Task.Delay(280,stop);
        Guard(target);
        note("second F1 created exactly one child in the original selector");
        var end = new PixelPoint(area.Right,area.Bottom);
        await Mouse(5,area.Position);
        await Mouse(1,area.Position);
        try
        {
            await Mouse(6,center);
            await Mouse(6,end);
        }
        finally { await Mouse(2,end); }
        await Wait("child crop and toolbar",() => child.StatusToolbar(crop));
        MacPointer.MacFocusKey(36,() => Guard(center));
        var returned = inactive with { Front=1 };
        await Wait("nested image and original source",() => !capturing && !app.Windows.Any(w => w.IsVisible) &&
            state() == returned && MacPointer.FocusGeneration() != before &&
            MacPointer.SafeMacTarget(peer.Id,inactive.Number,false,null,center));
        var generation = MacPointer.FocusGeneration();
        var png = new byte[8*1024*1024];
        int size = statusCopiedPNG(generation,png,png.Length);
        if (size <= 0) throw new IOException($"Missing nested system image, stage={size}");
        using var image = SKBitmap.Decode(png.AsSpan(0,size));
        if (image == null || image.Width != crop.Width || image.Height != crop.Height ||
            MacPointer.FocusGeneration() != generation || state() != returned)
            throw new IOException($"Unstable nested export {image?.Width}x{image?.Height}, expected {crop.Size}");
        SKColor Pixel(int x,int y) => image.GetPixel(x-crop.X,y-crop.Y);
        static bool Near(SKColor a,SKColor b,int tolerance=3) => Math.Abs(a.Red-b.Red)<=tolerance &&
            Math.Abs(a.Blue-b.Blue)<=tolerance && Math.Abs(a.Green-b.Green)<=tolerance;
        foreach (int y in new[] { expected.Y+36,expected.Bottom-36 })
        {
            foreach (int x in new[] { expected.X+60,expected.Right-60 })
                if (!Near(Pixel(x,y),sourceColor)) throw new IOException("Parent selection background changed");
            if (Pixel(expected.X-24,y).Green >= sourceColor.Green-20)
                throw new IOException("Parent selection outer shade missing");
        }
        var arrowColor = new SKColor(mark.Color);
        int shaft = Enumerable.Range(center.Y*scale-3,7).Max(y =>
            Enumerable.Range(center.X*scale-135*scale,270*scale).Count(x => Near(Pixel(x,y),arrowColor)));
        if (shaft < 260*scale) throw new IOException($"Parent arrow missing, shaft={shaft}");
        string Overlay(string name,PixelRect bounds,int minimum)
        {
            int light=0,dark=0,bright=0,dim=0,total=0;
            for (int y=bounds.Y+4*scale;y<bounds.Bottom-4*scale;y++)
            for (int x=bounds.X+4*scale;x<bounds.Right-4*scale;x++)
            {
                var c = Pixel(x,y);
                if (Near(c,new SKColor(243,248,246))) light++;
                if (Near(c,new SKColor(7,29,32))) dark++;
                int sum = c.Red+c.Green+c.Blue;
                if (sum < 300) dim++;
                if (sum > 540) bright++;
                total++;
            }
            int surface = Math.Max(light,dark), glyphs = light>dark ? dim : bright;
            if (total==0 || surface < total*.4 || glyphs < minimum)
                throw new IOException($"{name} missing, solid={surface}/{total} ink={glyphs}");
            return $"{name}={surface}/{glyphs}";
        }
        var toolbar = Overlay("bar",bar,130);
        var caption = Overlay("tip",tip,20);
        int solid = 0, matches = 0;
        for (int y=0;y<cursor.Height;y++)
        for (int x=0;x<cursor.Width;x++)
        {
            var color = cursor.GetPixel(x,y);
            if (color.Alpha < 250) continue;
            solid++;
            if (Near(Pixel(left+x,top+y),color,12)) matches++;
        }
        note($"NSPasteboard {crop.Size}, parent frame and shade, arrow={shaft}/{270*scale}, {toolbar} {caption} cursor={matches}/{solid}");
        if (solid<16 || matches<solid*.96) throw new IOException($"Missing or displaced system cursor {matches}/{solid}");
        File.WriteAllBytes(Path.Combine(root,"nested.png"),png.AsSpan(0,size));
    }
}

internal sealed partial class RegionPicker
{
    internal bool MacChildLayer => depth == 1 && !Browsing && !passive;
    internal (SKBitmap,PinMark) MacNestedState(PixelRect expected)
    {
        if (!StatusToolbar(expected) || !guides.NestedCaptureCursor || snapPixels == null ||
            layerWarning != null || ink?.Marks is not [{ Tool:PinTool.Arrow } arrow])
            throw new IOException("Missing parent selection, arrow or nested cursor preference");
        return (snapPixels,arrow);
    }
    internal bool MacSaveCaption(Button button) => hoverCaption != null && hoverTarget == button &&
        button.IsPointerOver && AutomationProperties.GetHelpText(button) == "保存（Cmd+S）";
    internal (PixelRect,PixelRect) MacNestedOverlay(Button button,int scale)
    {
        if (!MacSaveCaption(button) || Child is not { IsEffectivelyVisible:true } bar ||
            hoverCaption is not { } caption) throw new IOException("Save caption disappeared");
        PixelRect BoundsFor(Rect rect)
        {
            var origin = this.PointToScreen(rect.TopLeft);
            return new(origin.X*scale,origin.Y*scale,(int)Math.Round(rect.Width*scale),(int)Math.Round(rect.Height*scale));
        }
        return (BoundsFor(bar.Bounds),BoundsFor(caption.Box));
    }
}
