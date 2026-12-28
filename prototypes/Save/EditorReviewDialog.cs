using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private async Task<string?> AskBaselineNote(bool canRepeat, bool containsMarks)
    {
        var note = new TextBox { MaxLength = 120, AcceptsReturn = false,
            PlaceholderText = "例如，调整前的首页布局" };
        AutomationProperties.SetName(note, "基准备注（可选）");
        ConfigureEditor(note);
        var count = new TextBlock { Text = "0 / 120", VerticalAlignment = VerticalAlignment.Center };
        note.TextChanged += (_, _) => count.Text = $"{note.Text?.Length ?? 0} / 120";
        var caption = new Grid { ColumnDefinitions = new("*,Auto"), Children = {
            new TextBlock { Text = "备注（可选）", FontWeight = FontWeight.SemiBold }, count
        } };
        Grid.SetColumn(count, 1);
        var save = new Button { Content = "保存基准", IsDefault = true, Classes = { "accent" } };
        var cancel = new Button { Content = "取消", IsCancel = true };
        var dialog = new Window
        {
            Title = "将当前图片保存为基准", Width = 460, SizeToContent = SizeToContent.Height,
            Topmost = Topmost, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel { Margin = new Thickness(22), Spacing = 14, Children = {
                new TextBlock { TextWrapping = TextWrapping.Wrap,
                    Text = "基准保存在本机，保存时会替换上次的基准。可通过“打开上次基准”继续复拍。" },
                new TextBlock { TextWrapping = TextWrapping.Wrap, Text = canRepeat
                    ? "复拍时可以沿用这次的选区。"
                    : "这张图片没有可用的选区坐标，复拍时需要重新框选。" },
                new TextBlock { IsVisible = containsMarks, TextWrapping = TextWrapping.Wrap,
                    Text = "未裁剪、未旋转翻转的图片会保留可编辑标注及其下方的原图。分享前请另行导出图片。" },
                new StackPanel { Spacing = 6, Children = { caption, note } },
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 10, Children = { cancel, save } }
            } }
        };
        save.Click += (_, _) => dialog.Close((note.Text ?? "").ReplaceLineEndings(" ").Trim());
        cancel.Click += (_, _) => dialog.Close();
        dialog.Opened += (_, _) => note.Focus();
        return await ShowCapturableDialog<string?>(dialog, this);
    }
}
