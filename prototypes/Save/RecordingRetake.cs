using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;

namespace FlyPin.Desktop;

internal static class RecordingRetake
{
    internal static Task<bool> Confirm(Window owner, string title, string prompt, string action)
    {
        var cancel = new Button { Content = "取消", IsDefault = true, IsCancel = true };
        var retake = new Button { Content = action };
        var dialog = new Window
        {
            Title = title, Topmost = owner.Topmost,
            Width = 390, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel { Margin = new(22), Spacing = 18, Children = {
                new TextBlock { Text = prompt, FontSize = 16, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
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
