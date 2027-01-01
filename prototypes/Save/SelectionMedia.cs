using Avalonia;
using SkiaSharp;

namespace FlyPin.Desktop;

internal readonly record struct MediaRoute(bool? Horizontal, bool Record, bool Shared)
{
    internal static MediaRoute Resolve(RegionAction action, bool portal, bool shareWindow) => action switch
    {
        RegionAction.Scroll => new(false, false, portal && shareWindow),
        RegionAction.ScrollHorizontal => new(true, false, portal && shareWindow),
        RegionAction.Record => new(null, true, portal),
        _ => throw new ArgumentException("无法识别选区操作。", nameof(action))
    };
}

public partial class SaveWindow
{
#if CLASSIC_NATIVE
    internal bool TestRecordDialog { get; set; }
    private Action<SKBitmap,PixelRect,PixelRect>? testRepairSelection;
#endif
    // An old image export folder is only a suggestion. Recording options
    // must be reachable even if a previous drive has been disconnected.
    private async Task<bool> CanOpenRecording(CancellationToken cancel = default)
    {
        if (closed) return false;
        cancel.ThrowIfCancellationRequested();
        var availability = UpdateRecordingAvailability();
        if (!availability.Included)
        {
            Report("此版本未包含录屏环境，请使用完整安装包或便携包。");
            return false;
        }
        if (availability.Missing is string file)
        {
            Report(RecordingRepairHint(file));
            // Keep the caller's frame and selection alive. The only affirmative
            // route returns to the options flow, never straight to a worker.
            if (!await RepairToContinue(this, "继续设置录屏", cancel))
            {
                if (!closed) Report("已取消录屏。");
                return false;
            }
            cancel.ThrowIfCancellationRequested();
            availability = UpdateRecordingAvailability();
            if (availability.Missing is string remaining)
            {
                Report(RecordingRepairHint(remaining));
                return false;
            }
        }
        if (!availability.CanRecord)
        {
            Report(OperatingSystem.IsLinux() && availability.Included ?
                "请在本机 X11 桌面或支持屏幕共享的 Wayland 会话中录屏。已有片段仍可恢复。" :
                "当前系统无法录屏，请在设置 → 关于中检查录屏组件和桌面环境。");
            return false;
        }
        return true;
    }

    private async Task CaptureMediaSelection(RegionAction action, SKBitmap frame, PixelRect area,
        PixelRect region, PixelRect display, PixelRect[] displays, RegionSpace? space, CancellationToken cancel,
        WindowsRecordingSelection? currentRecording = null)
    {
        if (action == RegionAction.Scroll)
        {
            try
            {
                if (LongCaptureSettings.Read(Portable.Data).LongHorizontal)
                    action = RegionAction.ScrollHorizontal;
            }
            catch (Exception) { Report("长截图设置无法读取，使用默认方向。"); }
        }
        bool shade = action is RegionAction.Scroll or RegionAction.ScrollHorizontal && await UseScrollMask(cancel);
        var route = MediaRoute.Resolve(action, DesktopCapture.UsesPortal, shade || WindowSharing.IsChecked == true);
#if CLASSIC_NATIVE
        // Stop a recording route before the directory picker, portal or devices.
        if (route.Record && testMediaSelection != null) { testMediaSelection(action,region); return; }
        // A synthetic frame supplied by the isolated options test is local.
        if (route.Record && TestRecordDialog) route = route with { Shared = false };
#endif
        if (route.Record && !await CanOpenRecording(cancel)) return;
        cancel.ThrowIfCancellationRequested();
        if (closed) return;
        if (!route.Shared)
        {
            // Reuse the original first frame for stitching. RecordingToolbar
            // starts its own capture only after the user presses Start.
            if (!DesktopCapture.UsesPortal && !DesktopCapture.Displays(Screens).Areas.SequenceEqual(displays))
                throw new IOException("显示器布局已变化，请重新选择选区。");
            pendingSelection = null;
            await UseSelection(frame, area, region, route.Horizontal, route.Record, null,
                space: route.Record ? null : space, currentRecording:currentRecording);
            return;
        }

        // A screenshot portal grant is not a ScreenCast grant. The newly
        // selected source may be a window, even if the dimensions match.
        var previous = new PixelSize(frame.Width, frame.Height);
        frame.Dispose();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        request.CancelAfter(TimeSpan.FromSeconds(90));
        await using var shared = await WindowCast.Open(request.Token, allowMonitor: route.Record && canReactivate || shade,
            requestWheel: !route.Record && !shade && allowSharedWheel, scroll: !route.Record);
        if (shared == null) { Report("已取消共享。"); return; }
        using var preview = await shared.Read(true, request.Token) ?? throw new IOException("没有收到共享画面。");
        request.CancelAfter(Timeout.Infinite);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancel, shared.Revoked);
        if (shade) area = display = SharedScrollArea(shared, new PixelSize(preview.Width,preview.Height));
        var selected = await MediaRegionConfirmation.Confirm(preview, previous, region, display, lifetime.Token, shade);
        if (closed || cancel.IsCancellationRequested) return;
        if (shared.Revoked.IsCancellationRequested) throw new IOException("共享已经停止，未启动选区操作。");
        if (selected == null) { Report("已取消共享选区。"); return; }

        // Let the compositor remove our confirmation overlay. A static source
        // can return no subsequent frame, in which case keep the authorized one.
        try
        {
            await Task.Delay(450, lifetime.Token);
            using var latest = await shared.Read(false, lifetime.Token);
            if (latest != null && (latest.Width != preview.Width || latest.Height != preview.Height))
                throw new IOException("共享画面尺寸已改变，请重新核对选区。");
            lifetime.Token.ThrowIfCancellationRequested();
            if (closed) return;
            pendingSelection = null;
            await UseSelection(latest ?? preview, area, selected.Value, route.Horizontal, route.Record, shared);
        }
        catch (OperationCanceledException) when (shared.Revoked.IsCancellationRequested && !cancel.IsCancellationRequested)
        {
            throw new IOException("共享已经停止。");
        }
    }
}
