using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private async void EditBoardStyle()
    {
        if (ActiveBoard() is not { Selected: >= 0 } model)
        {
            Report("请用选择工具单击要编辑的标注。");
            return;
        }
        if (!model.CanEditStyle)
        {
            Report("此标注没有可调整的样式。");
            return;
        }
        try
        {
            if (await EditAnnotationStyle(this,model,()=>board == model)) CommitBoard(true);
        }
        catch (Exception error) { Report(error.Message); }
    }

    private long feedbackRequest;
#if CLASSIC_NATIVE
    private Func<bool>? testFeedbackBusy;
    private Func<DataTransfer,Task>? testFeedbackWrite;
#else
    [DllImport("user32")] private static extern nint GetOpenClipboardWindow();
#endif

    // One item for both formats. OLE can ask for the image after the source
    // document has been closed, and can request it more than once.
    private static DataTransfer FeedbackTransfer(WorkbenchFeedback snapshot)
    {
        var item = new DataTransferItem();
        if (snapshot.Text is string text) item.Set(DataFormat.Text,text);
        if (snapshot.Image is byte[] png)
            item.Set(DataFormat.Bitmap, () =>
            {
                using var stream = new MemoryStream(png,writable:false);
                return new Bitmap(stream);
            });
        var feedback = new DataTransfer();
        feedback.Add(item);
        return feedback;
    }

    private async Task<bool> PublishWindowsFeedback(WorkbenchFeedback snapshot, long request, long generation)
    {
#if CLASSIC_NATIVE
        var busy = testFeedbackBusy ?? throw new IOException("Missing private feedback availability fixture.");
        var write = testFeedbackWrite ?? throw new IOException("Missing private feedback receiver.");
#else
        static bool busy() => GetOpenClipboardWindow() != 0;
        async Task write(DataTransfer data) => await (Clipboard ?? throw new IOException("无法连接剪贴板。")).SetDataAsync(data);
#endif
        // Preserve 1.0.1's five 70ms waits only while another window holds
        // the clipboard. Submit once. Avalonia owns OLE retries and flushing.
        const string occupied = "剪贴板正忙，请稍后重试。";
        for (int retry = 0; ; retry++)
        {
            if (closed || request != feedbackRequest || generation != reviewGeneration) return false;
            if (!busy()) break;
            if (retry == 5) throw new IOException(occupied);
            await Task.Delay(70);
        }
        try { await write(FeedbackTransfer(snapshot)); }
        catch (ExternalException error) when (error.HResult == unchecked((int)0x800401D0))
        {
            throw new IOException(occupied,error);
        }
        return true;
    }

    private async void CopyWorkbenchFeedback()
    {
        if (source == null || editingInk || capturing || closed) return;
        long request = ++feedbackRequest, generation = reviewGeneration;
        bool Current() => !closed && request == feedbackRequest && generation == reviewGeneration;
        try
        {
            int format = DesktopTheme.FeedbackFormat;
            var snapshot = await BuildFeedback(format);
            if (!Current()) return;
            if (OperatingSystem.IsWindows())
            {
                if (!await PublishWindowsFeedback(snapshot,request,generation)) return;
            }
            else
            {
                var clipboard = Clipboard ?? throw new IOException("无法连接剪贴板。");
                if (snapshot.Image == null) await clipboard.SetTextAsync(snapshot.Text!);
                else if (snapshot.Text == null) await PinWindow.PublishBitmap(this,snapshot.Image);
                else await clipboard.SetDataAsync(FeedbackTransfer(snapshot));
            }
            if (!Current()) return;
            Report(format switch { 1 => "反馈图已复制。", 2 => "反馈文字已复制。", _ => "已复制图片与文字，粘贴格式取决于目标应用。" });
        }
        catch (Exception error) { if (Current()) Report("无法复制反馈。" + error.Message); }
    }
}
