using Avalonia;
using FlyPin.Core;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace FlyPin.Desktop;

internal sealed partial class LivePinTarget
{
    private readonly WindowProof? proof;
    internal PixelRect Selected => selected;
    private int? macBacking;
    private double? x11Scale;

    // X11 window geometry is in root pixels. Moving to another output can
    // change its effective DPI without changing the client pixel dimensions.
    private double? X11WindowScale(PixelRect display, (string?,PixelRect,double,bool,int)[] layout)
    {
        var bounds = new PixelRect(display.X + frame.X, display.Y + frame.Y, frame.Width, frame.Height);
        long largest = 0;
        double? scale = null;
        foreach (var (_,screen,dpi,_,_) in layout)
        {
            var part = bounds.Intersect(screen);
            long overlap = (long)part.Width * part.Height;
            if (overlap <= 0 || overlap < largest) continue;
            if (overlap == largest && scale != dpi) { scale = null; continue; }
            largest = overlap;
            scale = dpi;
        }
        return scale;
    }

    internal void BindX11Scale(PixelRect display, (string?,PixelRect,double,bool,int)[] layout) =>
        x11Scale = X11WindowScale(display,layout);

    internal void CheckX11Scale(LivePinTarget moved, PixelRect display, (string?,PixelRect,double,bool,int)[] layout)
    {
        var original = x11Scale ?? X11WindowScale(display,layout);
        if (original != moved.X11WindowScale(display,layout))
            throw new IOException("原窗口已移到缩放比例不同的屏幕，请移回原屏幕或重新定位复拍。");
        moved.x11Scale = original;
    }

    // The picker sees a common raster. A native crop must rebase both the
    // window and its selection, preserving the original client identity.
    internal LivePinTarget MacSelection(PixelRect desktop, PixelSize size, PixelRect nativeArea, PixelRect nativeBox)
    {
        int scale = size.Width / desktop.Width;
        var window = new PixelRect(desktop.X + frame.X / scale, desktop.Y + frame.Y / scale,
            Window.Width, Window.Height);
        var result = this;
        if (nativeArea.Width > 0)
        {
            var tile = MacPointer.DisplayPixels(desktop,size,nativeArea);
            var local = MacPointer.NativeBox(new PixelRect(frame.X-tile.X,frame.Y-tile.Y,frame.Width,frame.Height));
            if (!local.Contains(nativeBox) || local.Size != window.Size) throw new ReviewAnchor.LayoutChangedException();
            result = new LivePinTarget(Window,local,nativeBox);
        }
        result.macBacking = MacPointer.RetakeBacking(window);
        return result;
    }

    internal bool ChangedRetakeScale(PixelRect window, ReviewAnchor anchor)
    {
        if (macBacking == null && anchor.Display.Intersects(window)) return false;
        var current = MacPointer.RetakeBacking(window);
        return macBacking is int original ? current != original :
            current * anchor.Display.Width != anchor.Frame.Width || current * anchor.Display.Height != anchor.Frame.Height;
    }

    private readonly record struct WindowProof(long Started, uint Dpi, string Kind)
    {
        [DllImport("user32")] private static extern uint GetDpiForWindow(nint window);
        [DllImport("user32", CharSet = CharSet.Unicode)]
        private static extern int GetClassNameW(nint window, StringBuilder buffer, int size);

        internal static WindowProof? Read(Identity identity)
        {
            try
            {
                if (!OperatingSystem.IsWindows()) return new(0,0,"");
                using var process = Process.GetProcessById(checked((int)identity.Process));
                uint dpi = GetDpiForWindow(identity.Handle);
                var name = new StringBuilder(256);
                if (dpi == 0 || GetClassNameW(identity.Handle,name,name.Capacity) == 0) return null;
                return new(process.StartTime.ToUniversalTime().Ticks,dpi,name.ToString());
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or
                System.ComponentModel.Win32Exception or EntryPointNotFoundException or OverflowException or NotSupportedException)
            {
                return null;
            }
        }
    }

    internal bool RevealWindowsRetake()
    {
        // Recheck the process epoch, window class and DPI immediately before
        // asking Windows to activate the exact HWND. FocusSource separately
        // verifies the PID, thread, visibility and raw window size.
        return OperatingSystem.IsWindows() && proof!=null && WindowProof.Read(Window)==proof &&
            DesktopCapture.FocusSource(new(Window.Handle,Window.Process,Window.Thread,Window.Width,Window.Height));
    }

    internal LivePinTarget Moved(SnapWindow client, PixelTransform transform)
    {
        const string gone = "原窗口已关闭、隐藏或最小化，请恢复原窗口或重新定位复拍。";
        if (client.Handle != Window.Handle || client.ProcessId != Window.Process ||
            client.ThreadId != Window.Thread || proof == null) throw new IOException(gone);
        var bounds = OperatingSystem.IsWindows()
            ? DesktopCapture.LiveClient(client)?.Rect ?? throw new IOException(gone) : client.Bounds;
        var position = new PixelPoint(checked(transform.X(bounds.X) + selected.X - frame.X),
            checked(transform.Y(bounds.Y) + selected.Y - frame.Y));
        var moved = FromHit(client,transform,new PixelRect(position,selected.Size));
        if (moved == null || moved.Window != Window || moved.proof != proof || moved.frame.Size != frame.Size)
            throw new IOException("原窗口尺寸、缩放或身份已变化，请重新定位复拍。");
        moved.macBacking = macBacking;
        return moved;
    }
}

internal static partial class MacPointer
{
    // Use the display containing the largest part of the window, not the
    // maximum density of a combined capture.
    internal static int RetakeBacking(PixelRect window)
    {
        var ids = new uint[64];
        if (CGGetActiveDisplayList((uint)ids.Length,ids,out var count)!=0) throw new ReviewAnchor.LayoutChangedException();
        long largest = 0;
        int scale = 0;
        foreach (var id in ids.Take((int)count))
        {
            var b=CGDisplayBounds(id);
            var display=new PixelRect((int)b.Origin.X,(int)b.Origin.Y,(int)b.Size.X,(int)b.Size.Y);
            var part = display.Intersect(window);
            long area = (long)part.Width * part.Height;
            if (area <= largest) continue;
            var mode=CGDisplayCopyDisplayMode(id);
            if (mode==0) throw new ReviewAnchor.LayoutChangedException();
            try
            {
                int width = checked((int)CGDisplayModeGetPixelWidth(mode));
                scale = width / display.Width;
                if (scale < 1 || width != scale * display.Width ||
                    (long)CGDisplayModeGetPixelHeight(mode) != (long)scale * display.Height)
                    throw new ReviewAnchor.LayoutChangedException();
                largest = area;
            }
            finally { CFRelease(mode); }
        }
        return largest > 0 ? scale : throw new ReviewAnchor.LayoutChangedException();
    }
}

internal sealed partial class SnapTargets
{
    internal sealed class ObscuredWindow(LivePinTarget client)
        : IOException("原选区被其他窗口遮挡，请移开遮挡后复拍。")
    {
        internal LivePinTarget Client { get; } = client;
    }

    // The ordered native tree is sampled before and after reading the desktop.
    // A matching coordinate without the same client is never sufficient.
    internal LivePinTarget FollowWindow(LivePinTarget target, ReviewAnchor? retake = null)
    {
        foreach (var (index,window) in windows)
        {
            if (window.Handle != target.Window.Handle || window.ProcessId != target.Window.Process) continue;
            if (OperatingSystem.IsMacOS() && retake!=null && target.ChangedRetakeScale(window.Bounds,retake))
                throw new IOException("原窗口已移到缩放比例不同的屏幕，请移回原屏幕或重新定位复拍。");
            var moved = target.Moved(window,map);
            if (index >= boxes.Count || boxes[index].Rect.Intersect(moved.Selected) != moved.Selected)
                throw new IOException("原选区已超出屏幕，请移动原窗口后再试。");
            int outer = index;
            while (boxes[outer].Parent >= 0) outer = boxes[outer].Parent;
            for (int i=0; i<outer; i++)
            {
                if (boxes[i].Parent >= 0) continue;
                var overlap = boxes[i].Rect.Intersect(moved.Selected);
                if (overlap.Width > 0 && overlap.Height > 0)
                    throw new ObscuredWindow(moved);
            }
            return moved;
        }
        throw new IOException("未找到原窗口，请恢复原窗口后再试，或重新定位复拍。");
    }
}

internal sealed partial class ReviewCapture
{
    // The same pixel extent can outlive a rotated, disconnected or rescaled
    // display. A fixed retake must not attach new pixels to the old baseline.
    internal static void RequireOriginalLayout((string?,PixelRect,double,bool,int)[] original,
        (string?,PixelRect,double,bool,int)[] current)
    {
        if (original.Length == 0 || !original.SequenceEqual(current))
            throw new ReviewAnchor.LayoutChangedException();
    }

    internal async Task CheckWindow(PixelRect[] displays, bool after, CancellationToken token,
        (string?,PixelRect,double,bool,int)[]? layout = null, Avalonia.Controls.Window? owner = null)
    {
        if (Fixed is not { ActiveWindow: { } target } anchor) return;
        var desktop = anchor.Resolve(displays);
        var scene = await SnapTargets.Read(desktop,anchor.Frame,token,false);
        LivePinTarget moved;
        try { moved = scene.FollowWindow(target,anchor); }
        catch (SnapTargets.ObscuredWindow e) when (!after && layout!=null &&
            (anchor.Backend=="win" || anchor.Backend=="x11" && owner!=null))
        {
            // Only the pre-capture check may raise a covered window. Reject
            // scale changes first, then re-read the full stacking order once.
            token.ThrowIfCancellationRequested();
            if (anchor.Backend=="win")
            {
                if (!e.Client.RevealWindowsRetake()) throw;
            }
            else
            {
                target.CheckX11Scale(e.Client,desktop,layout);
                if (!await LocalWindowCast.RevealForRetake(owner!,e.Client,token)) throw;
            }
            await Task.Delay(180,token);
            scene = await SnapTargets.Read(desktop,anchor.Frame,token,false);
            moved = scene.FollowWindow(target,anchor);
        }
        if (anchor.Backend=="x11" && layout!=null)
            target.CheckX11Scale(moved,desktop,layout);
        if (after && moved.Selected != anchor.Selection)
            throw new IOException("复拍时原窗口移动了，请重新复拍。");
        var position = anchor with { ActiveWindow = moved, Selection = moved.Selected };
        position.Resolve(displays);
        Fixed = position;
    }
}
