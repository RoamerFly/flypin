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
        int index = model.Selected;
        var mark = model.Marks[index];
        var panel = new StackPanel { Margin = new Thickness(16,12), Spacing = 10 };
        var dialog = new Window { Title = "编辑标注", Width = 402, SizeToContent = SizeToContent.Height,
            CanResize = false, Content = panel, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        void Row(string name, Control editor)
        {
            var row = new Grid { ColumnDefinitions = new("104,*"), MinHeight = 36 };
            Place(row,ClassicText(name));
            Place(row,editor,1);
            panel.Children.Add(row);
        }
        var color = new TextBox { Text = $"#{mark.Color & 0xffffff:X6}" };
        if (mark.Tool != PinTool.Mosaic) Row("颜色",color);
        var width = new NumericUpDown { Minimum = 1, Maximum = 128, Value = mark.Width, FormatString = "0" };
        Row(mark.Tool == PinTool.Mosaic ? "方块大小" : "线宽",width);
        var size = new NumericUpDown { Minimum = 8, Maximum = 96, Value = mark.Label?.Size ?? 16, FormatString = "0" };
        if (mark.Label != null) Row("字号",size);
        var status = ClassicText("");
        panel.Children.Add(status);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = ClassicButton("取消", () => dialog.Close(false));
        cancel.IsCancel = true;
        var ok = ClassicButton("确定", () =>
        {
            var hex = color.Text?.Trim().TrimStart('#');
            if (hex?.Length != 6 || !uint.TryParse(hex,NumberStyles.HexNumber,CultureInfo.InvariantCulture,out var rgb)
                || width.Value == null || size.Value == null)
            {
                status.Text = "请输入六位十六进制颜色和有效尺寸。";
                return;
            }
            if (board != model || model.Selected != index || model.Marks[index] != mark)
            {
                dialog.Close(false);
                return;
            }
            var next = mark with { Color = 0xff000000u | rgb, Width = (int)width.Value };
            if (mark.Label != null) next = next with { Label = mark.Label with { Size = (int)size.Value } };
            if (mark == next) { dialog.Close(false); return; }
            if (!model.Replace(next)) { status.Text = "当前标注不支持此尺寸。"; return; }
            dialog.Close(true);
        },true);
        ok.IsDefault = true;
        buttons.Children.Add(cancel); buttons.Children.Add(ok); panel.Children.Add(buttons);
        try { if (await ShowCapturableDialog<bool>(dialog,this)) CommitBoard(true); }
        catch (Exception error) { Report(error.Message); }
    }

    private async void CopyWorkbenchFeedback()
    {
        if (source == null || editingInk || capturing || closed) return;
        try
        {
            var clipboard = Clipboard ?? throw new IOException("无法连接剪贴板。");
            int format = DesktopTheme.FeedbackFormat;
            string caption = workbenchAfter == null ? "截图反馈" : "前后对照";
            string details = $"{caption}  ·  {source.Width} × {source.Height} px\n基准 {baselineTime ?? DateTime.Now:g}" +
                (repeatedAt == null ? "" : $"  /  复拍 {repeatedAt:g}") + "\n" + workbenchNote?.Text;
            if (format == 2) await clipboard.SetTextAsync(details);
            else
            {
                using var visible = CurrentPixels() ?? throw new IOException("无法读取当前图片。");
                byte[] pixels = EditorInkRenderer.Png(visible);
                if (workbenchAfter is { } after)
                    pixels = LegacyReview.Compare(pixels,PinWindow.Flatten(after, editorMarks),details);
                if (format == 1) await PinWindow.PublishBitmap(this,pixels);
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
