using Avalonia;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // A Screenshot grant has no durable window identity. Compare only the
    // same crop in a new ScreenCast grant, never search the screen for a match.
    private async Task<PixelRect?> ConfirmWaylandRecording(SKBitmap frame,PixelRect display,WindowCast stream,
        SKBitmap original,ReviewAnchor? location,CancellationToken token)
    {
        bool Current() => !closed && source==original && CurrentReviewAnchor()==location;
        bool Matches(SKBitmap image) => Current() &&
            location is { Backend:"portal", Shape:null, NeedsWindow:false, ActiveWindow:null } &&
            location.Frame==new PixelSize(image.Width,image.Height) &&
            SameRecordingCrop(original,location.Selection,image);
        if (!Current()) throw new IOException("工作台截图已变化，请重新选择录屏区域。");
        PixelRect? initial = Matches(frame) ? location!.Selection : null;
        bool redraw = initial == null;
        string prompt = redraw ? "无法核对原截图的位置或内容，请重新选择录屏区域。" :
            "原范围的画面一致，请核对本次共享来源和录屏范围。按 R 重新框选。";
        var selected = await RegionPicker.Select(frame,display,revoked:token,initial:initial,
            mediaPrompt:prompt,reframeRecording:()=>redraw=true);
        if (selected == null || token.IsCancellationRequested) return null;
        if (!Current()) throw new IOException("工作台截图已变化，请重新选择录屏区域。");
        if (!redraw && selected == initial) stream.CheckRecordingCrop = Matches;
        return selected;
    }

    private static bool SameRecordingCrop(SKBitmap original,PixelRect box,SKBitmap image)
    {
        if (box.Width<2 || box.Height<2 || box.X<0 || box.Y<0 ||
            box.Width!=original.Width || box.Height!=original.Height ||
            box.X>image.Width-box.Width || box.Y>image.Height-box.Height ||
            image.ColorType!=SKColorType.Bgra8888 ||
            original.ColorType is not (SKColorType.Bgra8888 or SKColorType.Rgba8888)) return false;
        var expected = original.GetPixelSpan();
        var actual = image.GetPixelSpan();
        int bytes = checked(box.Width*4);
        for (int y=0;y<box.Height;y++)
        {
            var row = actual.Slice(checked((y+box.Y)*image.RowBytes+box.X*4),bytes);
            var saved = expected.Slice(checked(y*original.RowBytes),bytes);
            if (original.ColorType==SKColorType.Bgra8888)
            {
                if (!saved.SequenceEqual(row)) return false;
            }
            else
            {
                // PNG decoders may expose RGBA even when PipeWire delivers BGRA.
                // Compare all four channels without accepting colour tolerances.
                for (int i=0;i<bytes;i+=4)
                    if (saved[i]!=row[i+2] || saved[i+1]!=row[i+1] ||
                        saved[i+2]!=row[i] || saved[i+3]!=row[i+3]) return false;
            }
        }
        return true;
    }
}

internal sealed partial class WindowCast
{
    // Only an unchanged, explicitly confirmed workbench suggestion is bound.
    // A fresh user-drawn rectangle can record dynamic content normally.
    internal Func<SKBitmap,bool>? CheckRecordingCrop { get; set; }

    internal void VerifyRecordingCrop(SKBitmap? current)
    {
        if (CheckRecordingCrop is not { } check) return;
        if (current == null)
            throw new IOException("没有收到新画面，未开始录制。请重新进入录屏，按 R 重新框选静止画面。");
        if (Revoked.IsCancellationRequested || !check(current))
            throw new IOException("无法再次核对原画面，未开始录制。请重新进入录屏，按 R 重新框选。");
    }
}
