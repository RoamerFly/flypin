using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // 1.0.1 JadeDialog.YesNo, one line of text plus the Aurora banner.
    internal static Window RecordingQuestion(Window owner, string title, string prompt)
    {
        var work = owner.Screens.ScreenFromWindow(owner)?.WorkingArea;
        double width = work is { Width: > 0 } area
            ? Math.Min(410, Math.Floor(area.Width / MacPointer.DesktopScale(owner.RenderScaling))) : 410;
        var dialog = new Window
        {
            Title = title, Topmost = owner.Topmost, ShowInTaskbar = false,
            Width = width, Height = 32 + 76 + 41, CanResize = false,
            CanMinimize = false, CanMaximize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        ClassicCaptureFields.Apply(dialog);
        var no = ClassicButton("否", () => dialog.Close(false));
        var yes = ClassicButton("是", () => dialog.Close(true), true);
        no.Width = 76;
        yes.Width = 85;
        no.Height = yes.Height = 33;
        no.VerticalContentAlignment = yes.VerticalContentAlignment = VerticalAlignment.Center;
        no.IsCancel = yes.IsDefault = true;
        var body = new Grid { Margin = new Thickness(14,8), RowDefinitions = new("*,42") };
        var message = Place(body,ClassicText(prompt));
        message.FontSize = 12;
        message.Margin = new Thickness(3);
        message.VerticalAlignment = VerticalAlignment.Top;
        Place(body,new StackPanel { Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(6,0),
            Spacing = 6, Children = { no,yes } },row:1);
        dialog.Content = new Grid { RowDefinitions = new("41,*"), Children = { ClassicTitleStrip(title),body } };
        Grid.SetRow(body,1);
        dialog.Opened += (_,_) => yes.Focus();
        return dialog;
    }
}

internal static class RecordingRetake
{
    internal static Task<bool> Confirm(Window owner, string title, string prompt)
        => Confirm(owner,SaveWindow.RecordingQuestion(owner,title,prompt));

    internal static async Task<bool> Confirm(Window owner, Window dialog, CancellationToken cancel = default)
    {
        // Post the close to avoid re-entering the toolbar's change handler.
        // If an F1 snapshot is in progress, its finally closes the dialog.
        using var registration = cancel.Register(() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (dialog.IsVisible) dialog.Close(false);
        }));
        // The floating recorder has no owner chain back to the hidden editor.
        // Register F1 with the editor while keeping the toolbar as modal owner.
        var editor = owner as SaveWindow ??
            (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow as SaveWindow;
        return editor != null ? await editor.ShowCapturableDialog<bool>(dialog,owner,cancel:cancel)
            : await dialog.ShowDialog<bool>(owner);
    }
}
