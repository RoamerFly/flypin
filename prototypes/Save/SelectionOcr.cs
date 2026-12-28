using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private CancellationTokenSource? selectionOcr;

    // Only the explicit OCR action on a new selection can skip the editor.
    // Images opened from a file or a pin always allow review first.
    private Task ReadSelectionText(SKBitmap selected, ArchiveTicket? ticket) =>
        DeliverSelectionText(selected, ticket, null, null);

    private async Task DeliverSelectionText(SKBitmap selected, ArchiveTicket? ticket, OcrTextTransfer? transfer,
        Func<SKImage, CancellationToken, Task<string>>? reader)
    {
        if (closed) return;
        selectionOcr?.Cancel();
        using var run = selectionOcr = new CancellationTokenSource();
        var cancel = run.Token;
        SKImage? snapshot = null;
        try
        {
            var original = selected;
            snapshot = SKImage.FromBitmap(original) ?? throw new IOException("无法读取截图。");
            bool direct;
            try { direct = OcrCopyPreference.Read(Portable.Data); }
            catch (Exception error)
            {
                direct = false;
                Report("已打开校对窗口，无法读取识字复制设置。" + error.Message);
            }
            string? recovered = null;
            string? reason = null;
            bool readFailed = false;
            if (direct)
            {
                ticket?.Save(ArchiveTrigger.Ocr, original);
                Report("正在本机识字，Esc 取消…");
                recovered = "";
                try
                {
                    recovered = reader != null ? await reader(snapshot, cancel) : await OfflineOcr.Read(snapshot, 0, cancel, (part, count) =>
                    {
                        if (!closed && !cancel.IsCancellationRequested)
                            Report($"正在本机识字 {part} / {count}，Esc 取消…");
                    });
                    if (closed || cancel.IsCancellationRequested) return;
                    if (string.IsNullOrWhiteSpace(recovered)) reason = "没有识别到文字，剪贴板未改变。可旋转图片后重试。";
                    else
                    {
                        // A setting may have been turned off while a long image
                        // was processing. Keep the recognized text in that case.
                        direct = OcrCopyPreference.Read(Portable.Data);
                        if (!direct)
                            reason = "直接复制已关闭，可在此校对文字。";
                        else
                        {
                            await (transfer ?? OcrTextTransfer.For(this)).Copy(recovered, cancel);
                            if (!closed && !cancel.IsCancellationRequested)
                                Report($"已复制 {recovered.Length} 个字符。可在设置 → 截图中关闭直接复制。");
                            return;
                        }
                    }
                }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return; }
                catch (Exception error)
                {
                    readFailed = string.IsNullOrEmpty(recovered);
                    reason = (readFailed ? "识别未完成。" : "自动复制未完成，已保留文字。") + error.Message;
                }
                if (closed || cancel.IsCancellationRequested) return;
                Report("已打开文字校对窗口。");
            }
            var review = new OcrWindow(snapshot, 0, fromSelection: true, recovered: recovered, problem: reason, direct: direct, readFailed: readFailed)
                { Archive = ticket, TextTransfer = transfer };
            if (IsVisible) review.Show(this); else review.Show();
            snapshot = null; // OcrWindow owns the immutable image until it closes.
        }
        catch (Exception error) { if (!closed && !cancel.IsCancellationRequested) Report(error.Message); }
        finally
        {
            snapshot?.Dispose();
            if (selectionOcr == run) selectionOcr = null;
        }
    }
}
