using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;

namespace FlyPin.Desktop;

internal static class RecordingRetake
{
    internal static Task<bool> Confirm(Window owner, string session)
    {
        var cancel = new Button { Content = "取消", IsDefault = true, IsCancel = true };
        var retake = new Button { Content = "保留片段并重录" };
        var folder = new DirectoryInfo(session);
        string id = folder.Name.Length > 6 ? folder.Name[^6..] : folder.Name;
        var location = new TextBlock { Text = folder.Parent?.FullName ?? folder.FullName,
            TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis };
        ToolTip.SetTip(location, location.Text);
        var dialog = new Window
        {
            Title = "重录 · F1 截图并复制", Topmost = owner.Topmost,
            Width = 450, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = new StackPanel { Margin = new(22), Spacing = 12, Children = {
                new TextBlock { Text = "保留当前片段并重新录制？", FontSize = 18, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = "确认后可重新选择音频和摄像头。点击“开始录制”才会重新开始。",
                    TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = $"当前片段会留在下方保存目录。打开“恢复录屏”，选择编号以 {id} 结尾的项目即可找回。",
                    TextWrapping = TextWrapping.Wrap },
                location,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 10, Children = { cancel, retake } }
            } }
        };
        dialog.Opened += (_, _) => cancel.Focus();
        cancel.Click += (_, _) => dialog.Close(false);
        retake.Click += (_, _) => dialog.Close(true);
        // The floating recorder has no owner chain back to the hidden editor.
        // Register F1 with the editor while keeping the toolbar as modal owner.
        var editor = owner as SaveWindow ??
            (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow as SaveWindow;
        return editor != null ? editor.ShowSettingsDialog(dialog, owner) : dialog.ShowDialog<bool>(owner);
    }
}
