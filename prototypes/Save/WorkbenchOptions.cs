using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using System.Globalization;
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

    private async void CopyWorkbenchFeedback()
    {
        if (source == null || editingInk || capturing || closed) return;
        try
        {
            var clipboard = Clipboard ?? throw new IOException("无法连接剪贴板。");
            int format = DesktopTheme.FeedbackFormat;
            var (details,pixels) = await BuildFeedback(format);
            if (pixels == null) await clipboard.SetTextAsync(details!);
            else
            {
                if (details == null) await PinWindow.PublishBitmap(this,pixels);
                else
                {
                    var item = new DataTransferItem();
                    item.Set(DataFormat.Text,details);
                    item.Set(DataFormat.Bitmap, () =>
                    {
                        using var stream = new MemoryStream(pixels, writable:false);
                        return new Bitmap(stream);
                    });
                    var feedback = new DataTransfer();
                    feedback.Add(item);
                    await clipboard.SetDataAsync(feedback);
                }
            }
            Report(format switch { 1 => "反馈图已复制。", 2 => "反馈文字已复制。", _ => "已复制图片与文字，粘贴格式取决于目标应用。" });
        }
        catch (Exception error) { Report("无法复制反馈。" + error.Message); }
    }
}
