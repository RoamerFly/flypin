using Avalonia;
using SkiaSharp;
using System.Runtime.InteropServices;

namespace FlyPin.Desktop;

internal sealed partial class SnapTargets
{
    internal LivePinTarget? RecordingTarget(PixelRect region)
    {
        var centre = new PixelPoint(region.X + region.Width/2, region.Y + region.Height/2);
        int root = Match(centre,findClient:OperatingSystem.IsLinux() && !DesktopCapture.UsesPortal).Client;
        if (root < 0 || boxes[root].Rect.Intersect(region) != region ||
            !windows.TryGetValue(root, out var window) || window.ProcessId == Environment.ProcessId)
            return null;
        // A native window covered the whole selection when the picker opened.
        // Never turn a failed identity check into a fixed desktop crop.
        return LivePinTarget.FromHit(window, map, region) ??
            throw new IOException("原窗口已变化，请重新框选区域。");
    }
}

internal static partial class DesktopCapture
{
    [DllImport("user32", EntryPoint = "IsWindow")]
    internal static extern bool RecordingWindowExists(nint window);

    // Only a freshly confirmed selection may survive a destroyed HWND. The
    // normal snap tree can be truncated, so require a complete enumeration of
    // visible top-level windows before allowing an empty desktop rectangle.
    internal static bool RecordingAreaClear(PixelRect area) =>
        EnumWindows((window, _) =>
        {
            if (!IsWindowVisible(window) || IsIconic(window)) return true;
            if (!GetWindowRect(window, out var bounds)) return false;
            return bounds.Left >= area.Right || bounds.Right <= area.X ||
                   bounds.Top >= area.Bottom || bounds.Bottom <= area.Y;
        }, 0);
}

// Lifetime is limited to the active F1 selection, never saved to a workbench
// document. Layout and native identity must still agree after options close.
internal sealed class WindowsRecordingSelection(ReviewAnchor anchor, PixelRect[] displays)
{
    private bool? fallback;

    internal async Task<PixelRect> Resolve(SaveWindow owner, PixelRect area, PixelSize frame,
        PixelRect original, PixelRect? confirmed)
    {
        const string changed = "原窗口或选区已变化，请重新框选录屏区域。";
        if (DesktopCapture.UsesPortal || anchor.ActiveWindow is not { } target ||
            !DesktopCapture.Displays(owner.Screens,false).Areas.SequenceEqual(displays) ||
            !displays.Contains(area) || original.Width < 2 || original.Height < 2 || target.Selected != anchor.Selection)
            throw new IOException(changed);
        // X11 and macOS expose window geometry and an owner identity but cannot
        // prove that a vanished client left the approved rectangle unobscured.
        // Reproject through the captured frame (Retina pixels are not points).
        if (!OperatingSystem.IsWindows())
            return await owner.RecordingRegion(anchor,area,frame,original,confirmed);
        if (frame != area.Size || anchor.Display.Size != anchor.Frame) throw new IOException(changed);
        var absolute = new PixelRect(area.X+original.X, area.Y+original.Y, original.Width, original.Height);
        if (area.Intersect(absolute) != absolute || anchor.Selection.Size != original.Size ||
            anchor.Display.X + anchor.Selection.X != absolute.X || anchor.Display.Y + anchor.Selection.Y != absolute.Y)
            throw new IOException(changed);
        bool destroyed = !DesktopCapture.RecordingWindowExists(target.Window.Handle);
        if (confirmed.HasValue && fallback != destroyed) throw new IOException(changed);
        if (destroyed)
        {
            if (confirmed.HasValue && confirmed.Value != original ||
                !DesktopCapture.RecordingAreaClear(absolute) || DesktopCapture.RecordingWindowExists(target.Window.Handle))
                throw new IOException("原窗口已关闭，无法确认选区未被遮挡。请重新框选录屏区域。");
            fallback = true;
            return original;
        }
        var region = await owner.RecordingRegion(anchor, area, frame, original, confirmed);
        fallback = false;
        return region;
    }
}

public partial class SaveWindow
{
#if CLASSIC_NATIVE
    internal Func<PixelRect, PixelRect, SKBitmap, Task>? TestRecordSnap { get; set; }
#endif
    // The selection is local to the original frame. A multi-display screenshot
    // can have a different origin from the single display used by the recorder.
    internal async Task<PixelRect> RecordingRegion(ReviewAnchor anchor, PixelRect area,
        PixelSize frame, PixelRect original, PixelRect? confirmed)
    {
        if (closed) throw new OperationCanceledException();
        var displays = DesktopCapture.Displays(Screens,false).Areas;
        SnapTargets? scene = null;
        if (anchor.ActiveWindow != null)
        {
            // Do not enumerate windows for portal images or unbound rectangles.
            ResolveRecordingAnchor(anchor,displays);
            scene = await SnapTargets.Read(anchor.Display,anchor.Frame,default,false);
            if (closed) throw new OperationCanceledException();
            if (!DesktopCapture.Displays(Screens,false).Areas.SequenceEqual(displays))
                throw new IOException("显示器布局已变化，请重新框选录屏区域。");
        }
        return ResolveRecordingRegion(anchor,displays,area,frame,original,confirmed,scene);
    }

    private static PixelRect ResolveRecordingRegion(ReviewAnchor anchor, PixelRect[] displays,
        PixelRect area, PixelSize frame, PixelRect original, PixelRect? confirmed, SnapTargets? scene)
    {
        const string changed = "原窗口或选区已变化，请重新框选录屏区域。";
        var projected = ResolveRecordingAnchor(anchor,displays);
        if (projected.Display != area || projected.Region(frame) != original)
            throw new IOException(changed);
        if (anchor.ActiveWindow is { } target)
        {
            if (scene == null || target.Selected != anchor.Selection)
                throw new IOException(changed);
            LivePinTarget moved;
            try { moved = scene.FollowWindow(target); }
            catch (IOException error)
            {
                throw new IOException("原窗口已变化、不可见或被遮挡。请恢复原窗口或重新框选录屏区域。",error);
            }
            projected = ResolveRecordingAnchor(anchor with { ActiveWindow = moved, Selection = moved.Selected },displays);
        }
        // Only the options confirmation can accept a translation. Once the
        // preview and encoder agree, start, retry and resume are stationary.
        var region = projected.Region(frame);
        if (projected.Display != area || region.Size != original.Size ||
            (confirmed.HasValue && region != confirmed.Value))
            throw new IOException(changed);
        return region;
    }

    // The desktop preview predates the options dialog. A translated crop of
    // that preview could show an unrelated window. Borrow the bound document
    // for the initial ink reference, which the controller copies synchronously.
    internal SKBitmap RecordingReference(ReviewAnchor anchor)
    {
        if (source == null || CurrentReviewAnchor() != anchor)
            throw new IOException("原截图已变化，请重新框选录屏区域。");
        return source;
    }
}
