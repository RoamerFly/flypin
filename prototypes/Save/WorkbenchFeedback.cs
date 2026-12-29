using Avalonia;
using SkiaSharp;
using System.Xml.Linq;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private sealed record WorkbenchFeedback(string? Text, byte[]? Image);

    // Generate image and text from the same immutable snapshot. Highlight
    // changes before applying masks, as on the workbench and in history export.
    private async Task<WorkbenchFeedback> BuildFeedback(int format, bool latestOnly = false)
    {
        if (source == null) throw new IOException("请先截图。");
        var active = source;
        byte[]? after = workbenchAfter;
        string note = workbenchNote?.Text ?? "";
        var date = baselineTime ?? DateTime.Now;
        var repeat = repeatedAt;
        var size = new PixelSize(active.Width,active.Height);
        string header = $"{(after == null ? "截图反馈" : "前后对照")}  ·  {size.Width} × {size.Height} px\r\n基准 {date:g}";
        string description;
        byte[]? png = null;
        if (after == null)
        {
            description = header + "\r\n" + note;
            if (format != 2)
            {
                using var visible = CurrentPixels() ?? throw new IOException("无法读取当前图片。");
                png = EditorInkRenderer.Png(visible);
            }
        }
        else
        {
            var (seed,marks) = await BuildWorkbenchSeed(note);
            var (highlight,count) = await Task.Run(() =>
            {
                var diff = new ReviewDiff(seed.Baseline,after,marks,repeat,CancellationToken.None);
                var regions = diff.Regions([],CancellationToken.None);
                return (format == 2 ? null : diff.Highlight(regions),regions.Length);
            });
            if (source != active || closed || workbenchAfter != after)
                throw new IOException("截图已变化，请重新复制。");
            description = header + $"  /  复拍 {repeat:g}  /  " +
                (count == 0 ? "未检出显著差异" : "橙色区域发生变化") + "\r\n" + note;
            if (highlight != null)
            {
                var latest = PinWindow.Flatten(highlight,marks);
                png = latestOnly ? latest : LegacyReview.Compare(PinWindow.Flatten(seed.Baseline,marks),latest,description);
            }
        }
        return new(format == 1 ? null : description,png);
    }

    // 1.0.1 Review.Sheet() is shared by Export, Quick Save and Print.
    // Copy Image instead returns only the marked, highlighted latest frame.
    private async Task<SKBitmap> ComparisonSheet()
    {
        var png = (await BuildFeedback(1)).Image ?? throw new IOException("无法生成对照图。");
        return SKBitmap.Decode(png) ?? throw new IOException("无法读取对照图。");
    }

    // Publish the new in-memory comparison only after the saved slot has
    // committed successfully. A cancelled retake leaves both views unchanged.
    private async Task ApplyWorkbenchRetake(SKBitmap previous, ReviewSeed seed, PinMark[] marks, ReviewCapture shot)
    {
        if (source != previous || closed || shot.Png == null || shot.Anchor == null) return;
        if (shot.Resized) throw new IOException($"请重新框选 {seed.Size.Width} × {seed.Size.Height} px 的区域，复拍尺寸需与基准一致。");
        seed.Info.Elements("Anchor").Remove();
        seed.Info.AddFirst(shot.Anchor.Xml());
        seed.Info.SetElementValue("Repeated",shot.Taken);
        if (baselineStored)
        {
            pendingArchives++;
            try { await Task.Run(() => LegacyReview.SaveBaseline(seed,shot.Png,CancellationToken.None)); }
            finally { FinishArchive(); }
        }
        if (source != previous || closed) return;
        editorAnchor = shot.Anchor;
        workbenchAfter = shot.Png;
        repeatedAt = shot.Taken;
        await ShowComparison(seed.Baseline,shot.Png,marks,CancellationToken.None);
    }
}
