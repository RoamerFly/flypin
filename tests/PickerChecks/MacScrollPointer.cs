using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    [DllImport("libMacStatusInput.dylib")]
    private static extern int statusScrollCursor(int x,int y,int scale,int width,int height,[Out] byte[] pixels,int capacity);

    private async Task VerifyMacScrollPointer(IClassicDesktopStyleApplicationLifetime app,Process peer,string root,
        Window host,RegionPicker picker,PixelRect box,PixelRect expected,MacPeer inactive,Func<MacPeer> state,
        Action<PixelPoint> guard,nint before,Action<string> note,CancellationToken stop)
    {
        bool inside=MacStatusInput.Case=="status-scroll-inside";
        int scale=expected.Width/box.Width;
        if (!inactive.Safe.Contains(new PixelRect(box.X,box.Y,box.Width,box.Height+120)) ||
            LongCaptureSettings.Read(Portable.Data)!=new LongCaptureSettings(LongTrimReverse:true))
            throw new IOException("Missing source margin or reverse trimming");
        // Keep the original screenshot of the private document, including
        // the rows below the drag. Do not build the oracle from later frames.
        using var clean=picker.ScrollReference(expected,60*scale);
        // A macOS screenshot can carry a display profile. The exported long
        // image consists of raw BGRA rows assembled into an untagged bitmap.
        // Keep the tagged rendering for the Intel colour comparison only.
        using var tagged=clean.Copy(SKColorType.Bgra8888);
        using var reference=new SKBitmap(clean.Width,clean.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
        for (int row=0;row<tagged.Height;row++)
            tagged.GetPixelSpan().Slice(row*tagged.RowBytes,tagged.Width*4)
                .CopyTo(reference.GetPixelSpan().Slice(row*reference.RowBytes,reference.Width*4));
        reference.NotifyPixelsChanged();
        var wheelFile=Path.Combine(root,"wheel");
        int keys=0, wheels=0, copies=0;
        Window? Bar()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="FlyPin 滚动截图");
        TextBlock? dimensions=null;
        async Task Wait(string what,Func<bool> ready,int seconds=14)
        {
            var timer=Stopwatch.StartNew();
            while (!ready())
            {
                if (peer.HasExited || timer.Elapsed.TotalSeconds>seconds)
                    throw new IOException($"Waiting for {what}, L={keys} clicks={copies} height={dimensions?.Text} " +
                        $"status={(dimensions==null ? "-" : AutomationProperties.GetHelpText(dimensions))} " +
                        $"peer={(peer.HasExited ? "exited" : state().Counts)} " +
                        $"wheel={(File.Exists(wheelFile) ? File.ReadAllText(wheelFile) : "-")}");
                await Task.Delay(45,stop);
            }
        }
        host.AddHandler(KeyDownEvent,(_,e)=>{ if (e.Key==Key.L) keys++; },RoutingStrategies.Tunnel,true);
        var end=new PixelPoint(box.Right,box.Bottom);
        MacPointer.ScrollLetter(()=>guard(end));
        await Wait("real L and scroll bar",()=>keys==1 && !host.IsVisible && Bar()!=null);
        var bar=Bar()!;
        T Find<T>(string id) where T:Control =>
            bar.GetVisualDescendants().OfType<T>().Single(c=>c.Name==id);
        dimensions=Find<TextBlock>("dimensions");
        var copy=Find<Button>("copyLong");
        copy.Click+=(_,_)=>copies++;
        bool Layout(int offset)=>Bar()==bar && dimensions.IsEffectivelyVisible &&
            dimensions.Text==$"{expected.Width} × {expected.Height+offset*scale}" &&
            copy.IsEffectivelyVisible && copy.IsEffectivelyEnabled && copy.Bounds.Width>0;
        await Wait("initial viewport",()=>Layout(0));
        await Task.Delay(500,stop);
        var first=new PixelPoint(box.X+138,box.Y+180);
        var outside=new PixelPoint(box.Right,box.Y+110);
        var last=new PixelPoint(box.X+285,box.Y+97);
        void Guard(PixelPoint point,bool activating=false)
        {
            stop.ThrowIfCancellationRequested();
            var s=state();
            if (s.Number!=inactive.Number || s.Safe!=inactive.Safe || !s.Safe.Contains(point) ||
                !activating && (s.Front!=1 || MacPointer.MacFocusOwner(peer.Id)!="source") ||
                s.Wheel!=wheels || s.F1+s.F6+s.Esc+s.Enter!=0 || Bar()!=bar || MacPointer.FocusGeneration()!=before ||
                !MacPointer.ScrollSource(app,peer.Id,inactive.Number,point))
                throw new IOException($"Unsafe document at {point}, {s.Counts}, owner={MacPointer.MacFocusOwner(peer.Id)}");
        }
        if (state().Front!=1)
        {
            // Model the user's return to the actual source if the picker
            // left FlyPin active. Never activate another process by API.
            MacPointer.MacFocusMouse(5,first,()=>Guard(first,true));
            await Task.Delay(160,stop);
            MacPointer.MacFocusMouse(1,first,()=>Guard(first,true));
            MacPointer.MacFocusMouse(2,first,()=>Guard(first,true));
        }
        await Wait("foreground scroll document",()=>state().Front==1 && MacPointer.MacFocusOwner(peer.Id)=="source");
        await Task.Delay(300,stop);
        var focused=state();
        if (MacStatusInput.ScrollLayout)
        {
            await VerifyMacScrollLayout(app,peer,root,bar,dimensions,box,scale,clean,focused,state,
                point=>Guard(point),before,note,stop);
            return;
        }
        var lengths=new List<int>();
        int changed=0;
        bool cursorStable=false;
        async Task Wheel(PixelPoint point,bool up,int offset)
        {
            MacPointer.MacFocusMouse(5,point,()=>Guard(point));
            await Task.Delay(250,stop);
            MacPointer.ChatWheel(point,up,()=>Guard(point));
            wheels++;
            string delivered=$"{wheels} {offset} {point.X} {point.Y}";
            await Wait("peer wheel "+delivered,()=>state().Wheel==wheels && File.Exists(wheelFile) &&
                File.ReadAllText(wheelFile)==delivered,5);
            await Wait("accepted offset "+offset,()=>Layout(offset));
            await Task.Delay(400,stop);
            Guard(point);
            MacPointer.Displays(out var actual);
            if (actual!=point || !Layout(offset) || state()!=(focused with { Wheel=wheels }) ||
                File.ReadAllText(wheelFile)!=delivered)
                throw new IOException("Unstable scroll endpoint or unexpected input");
            lengths.Add(expected.Height+offset*scale);
            if (point==outside) return;
            var frozen=ReadFrozenReference(point,scale);
            using var native=SKBitmap.Decode(frozen.Bytes);
            using var icon=new SKBitmap(native.Width,native.Height,SKColorType.Rgba8888,SKAlphaType.Premul);
            var raw=new byte[icon.ByteCount];
            int code=statusScrollCursor(point.X,point.Y,scale,icon.Width,icon.Height,raw,raw.Length);
            if (code!=1) throw new IOException($"No settled source crosshair at {point}, code={code}, " +
                $"size={icon.Width}x{icon.Height}, origin={frozen.Left},{frozen.Top}");
            Marshal.Copy(raw,0,icon.GetPixels(),raw.Length);
            int left=frozen.Left-expected.X, top=frozen.Top-expected.Y+offset*scale;
            if (point==first && (top>=expected.Height || top+icon.Height<=expected.Height ||
                (first.Y-box.Y+offset)*scale!=expected.Height))
                throw new IOException("First hotspot must be on the first removed row, with the image straddling it");
            if (point!=last) return;
            await Task.Delay(140,stop);
            Guard(point);
            var again=new byte[raw.Length];
            cursorStable=statusScrollCursor(point.X,point.Y,scale,icon.Width,icon.Height,again,again.Length)==1 &&
                raw.AsSpan().SequenceEqual(again);
            using var canvas=new SKCanvas(reference);
            canvas.DrawBitmap(icon,left,top);
            canvas.Flush();
            using var withProfile=new SKCanvas(tagged);
            withProfile.DrawBitmap(icon,left,top);
            withProfile.Flush();
            for (int y=0;y<icon.Height;y++)
            for (int x=0;x<icon.Width;x++)
                if (reference.GetPixel(left+x,top+y)!=clean.GetPixel(left+x,top+y)) changed++;
            if (changed<16) throw new IOException("Indistinct cursor oracle");
        }
        await Wheel(first,false,60);
        if (inside)
        {
            await Wheel(new PixelPoint(box.X+215,box.Y+180),false,120);
            await Wheel(last,true,60);
        }
        else
        {
            // At y=240 the first hotspot is deleted, although the top of
            // its bitmap survives. Stay on the excluded right edge as the
            // document returns to the very same length.
            await Wheel(outside,true,0);
            await Wheel(outside,false,60);
        }
        note($"scroll F1 drag {expected} L={keys}, native wheels={wheels}, lengths={string.Join("/",lengths)}, " +
            $"endpoint={(inside ? last : outside)}, document hotspot={(inside ? "285,157" : "removed at 240")}, scale={scale}");
        PixelPoint ButtonPoint()=>copy.PointToScreen(new Point(copy.Bounds.Width/2,copy.Bounds.Height/2));
        var button=ButtonPoint();
        void CopyGuard()
        {
            stop.ThrowIfCancellationRequested();
            if (button!=ButtonPoint() || !Layout(60) || box.Contains(button) || !focused.Safe.Contains(button) ||
                state()!=(focused with { Wheel=3 }) || MacPointer.FocusGeneration()!=before)
                throw new IOException("Copy destination or scroll state changed");
            MacPointer.CheckPinTarget(bar,peer.Id,inactive.Number,button,false);
        }
        MacPointer.MacFocusMouse(5,button,CopyGuard);
        await Task.Delay(210,stop);
        MacPointer.MacFocusMouse(1,button,CopyGuard);
        MacPointer.MacFocusMouse(2,button,CopyGuard);
        await Wait("native copy and close",()=>copies==1 && MacPointer.FocusGeneration()!=before &&
            !capturing && !app.Windows.Any(w=>w.IsVisible));
        var generation=MacPointer.FocusGeneration();
        var png=new byte[4*1024*1024];
        int size=statusCopiedPNG(generation,png,png.Length);
        if (size<=0) throw new IOException("Missing system long image, code="+size);
        using var output=SKBitmap.Decode(png.AsSpan(0,size));
        if (output==null || output.Width!=reference.Width || output.Height!=reference.Height ||
            MacPointer.FocusGeneration()!=generation || state().Wheel!=3 || copies!=1 || keys!=1)
            throw new IOException($"Unexpected long image {output?.Width}x{output?.Height}, copies={copies}");
        File.WriteAllBytes(Path.Combine(root,"long.png"),png.AsSpan(0,size));
        int mismatch=0, withTag=0, offStamp=0, maxDelta=0;
        string example="";
        for (int y=0;y<output.Height;y++)
        for (int x=0;x<output.Width;x++)
        {
            var a=output.GetPixel(x,y);
            var b=reference.GetPixel(x,y);
            if (a!=tagged.GetPixel(x,y)) withTag++;
            if (a==b) continue;
            if (clean.GetPixel(x,y)==b) offStamp++;
            maxDelta=Math.Max(maxDelta,Math.Max(Math.Abs(a.Red-b.Red),
                Math.Max(Math.Abs(a.Green-b.Green),Math.Abs(a.Blue-b.Blue))));
            if (mismatch++==0) example=$"{x},{y} {a} expected {b}";
        }
        if (inside) note($"scroll display profile={tagged.ColorSpace!=null} sRGB={tagged.ColorSpace?.IsSrgb}, " +
            $"cursor stable={cursorStable}, mismatch tagged={withTag} raw={mismatch} off-stamp={offStamp} maxDelta={maxDelta}");
        if (mismatch!=0) throw new IOException($"Long capture differs at {mismatch} pixels, first {example}");
        note($"scroll copy button {button}, NSPasteboard all {output.Width*output.Height} pixels exact, " +
            $"changed by endpoint cursor={changed}, no ghost");
    }
}

internal sealed partial class RegionPicker
{
    internal SKBitmap ScrollReference(PixelRect box,int extra)
    {
        using var part=new SKBitmap();
        if (!StatusToolbar(box) || snapPixels==null || frameControls?.IncludesCursor!=false ||
            !snapPixels.ExtractSubset(part,new SKRectI(box.X,box.Y,box.Right,box.Bottom+extra)))
            throw new IOException("No clean source below the viewport");
        return part.Copy();
    }
}

internal static partial class MacPointer
{
    internal static void ScrollLetter(Action guard)
    {
        const ushort key=37; // kVK_ANSI_L
        PostChecked(CGEventCreateKeyboardEvent(0,key,1),guard,key);
        PostChecked(CGEventCreateKeyboardEvent(0,key,0),guard,key);
    }

    internal static bool ScrollSource(IClassicDesktopStyleApplicationLifetime app,int pid,int number,PixelPoint at)
    {
        RequireMacInput();
        var native=Send(objc_getClass("NSApplication"),sel_registerName("sharedApplication"));
        if (MacFocusOwner(pid) is not ("source" or "picker-app") || Send(native,sel_registerName("modalWindow"))!=0 ||
            !VisibleWindows().TryGetValue((uint)number,out var owner) || owner.Pid!=pid ||
            ActiveDisplays() is not [var screen] || !screen.Contains(at)) return false;
        if (ScrollWindowAt(at)==number) return true;
        // AppKit may report the top click-through shade. Require the exact
        // native transparent window and the original source immediately below.
        return app.Windows.Any(w=>w.IsVisible && w.Title=="长截图选区外遮罩" &&
            PinTargetStage(w,pid,number,at,true)==2);
    }
}
