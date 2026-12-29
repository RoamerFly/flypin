using Avalonia;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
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
