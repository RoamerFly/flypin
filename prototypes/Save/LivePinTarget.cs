using Avalonia;
using FlyPin.Core;

namespace FlyPin.Desktop;

// A transient reference to the exact client hit in the picker. It cannot be
// reconstructed from history, a saved rectangle, a title or a window index.
internal sealed partial class LivePinTarget
{
    internal readonly record struct Identity(nint Handle,uint Process,uint Thread,int Width,int Height)
    {
        internal string Request => FormattableString.Invariant($"snap {(long)Handle} {Process} {Thread} {Width} {Height}");
    }
    internal Identity Window { get; }
    private readonly PixelRect frame;
    private readonly PixelRect selected;

    private LivePinTarget(Identity identity,PixelRect frame,PixelRect selected)
    {
        Window = identity;
        proof = WindowProof.Read(identity);
        this.frame = frame;
        this.selected = selected;
    }

    internal static LivePinTarget? FromHit(SnapWindow hit,PixelTransform map,PixelRect selection)
    {
        if (hit.Handle == 0 || hit.ProcessId == 0 || hit.ProcessId == Environment.ProcessId || DesktopCapture.UsesPortal) return null;
        var bounds = hit.Bounds;
        uint thread = 0;
        if (OperatingSystem.IsWindows())
        {
            if (DesktopCapture.LiveClient(hit) is not { } client) return null;
            bounds = client.Rect;
            thread = client.Thread;
        }
        try
        {
            int x = map.X(bounds.X), y = map.Y(bounds.Y);
            var frame = new PixelRect(x,y,checked(map.X(bounds.Right)-x),checked(map.Y(bounds.Bottom)-y));
            if (frame.Intersect(selection) != selection || selection.Width <= 0 || selection.Height <= 0) return null;
            return new LivePinTarget(new(hit.Handle,hit.ProcessId,thread,bounds.Width,bounds.Height),frame,selection);
        }
        catch (OverflowException) { return null; }
    }

    internal PixelRect Crop(PixelSize size,PixelRect region)
    {
        if (selected.Intersect(region) != region || size.Width < 1 || size.Height < 1)
            throw new IOException("所选窗口范围已变化，请重新截图。");
        var local = new PixelRect(region.X-frame.X,region.Y-frame.Y,region.Width,region.Height);
        return CastMonitor.Map(new PixelRect(size),frame.Size,local) ??
            throw new IOException("窗口缩放或比例已变化，请重新截图。");
    }
}

internal static partial class DesktopCapture
{
    internal static (PixelRect Rect,uint Thread)? LiveClient(SnapWindow target)
    {
        if (!OperatingSystem.IsWindows() || Describe(target.Handle) is not { } current || current.Process != target.ProcessId ||
            target.ThreadId == 0 || current.Thread != target.ThreadId || !GetWindowRect(target.Handle,out var raw)) return null;
        if (FrameBounds(target.Handle,9,out var visible,16) != 0) visible = raw;
        var actual = new PixelRect(visible.Left,visible.Top,visible.Right-visible.Left,visible.Bottom-visible.Top);
        if (target.Bounds != actual || current.Width != raw.Right-raw.Left || current.Height != raw.Bottom-raw.Top) return null;
        return (new PixelRect(raw.Left,raw.Top,current.Width,current.Height),current.Thread);
    }
}
