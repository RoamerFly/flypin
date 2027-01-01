using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using System.Runtime.InteropServices;
using System.Text;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task<string> CheckDelayedError(string directory, CancellationToken stop)
    {
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] static extern nint GetThreadDesktop(uint id);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern bool GetUserObjectInformation(nint handle, int index, StringBuilder name, int size, out int needed);
        var name = new StringBuilder(256);
        if (!OperatingSystem.IsWindows() || !IsVisible ||
            !GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()), 2, name, 512, out _) ||
            name.Length == 0 || name.ToString().Equals("Default", StringComparison.OrdinalIgnoreCase) ||
            Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop ||
            !Path.GetFullPath(Portable.Data).Equals(Path.GetFullPath(Path.Combine(directory, "env", "data")),
                StringComparison.OrdinalIgnoreCase))
            throw new IOException("Expected the private Windows desktop and isolated profile");

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromSeconds(4));
        var before = source;
        var operation = Capture(delayed: true, cancel: limit.Token);
        var dialog = OwnedWindows.OfType<Window>().Single(w => w.Title == "自定义截图");
        await Task.Delay(60, limit.Token);
        var controls = dialog.GetVisualDescendants().ToArray();
        var delay = controls.OfType<TextBox>().Single(t => t.PlaceholderText?.StartsWith("例如 ") == true);
        delay.Text = "61";
        controls.OfType<Button>().Single(b => b.IsDefault).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var status = controls.OfType<TextBlock>().Single(t => t.Text?.Contains("按 F1 框选") == true);
        string? problem = status.Text;
        if (CaptureDialog == null || !capturing || operation.IsCompleted)
            throw new IOException("Missing delayed capture error callback");

        // Exercise the modal key tunnel even when the invalid text field has focus.
        delay.RaiseEvent(new KeyEventArgs { Key = Key.F1, RoutedEvent = InputElement.KeyDownEvent });
        Window? Picker() => desktop.Windows.SingleOrDefault(w => w.IsVisible && w.Content is RegionPicker);
        while (Picker() == null)
        {
            if (!dialog.IsVisible || dialog.Title?.Contains("截图失败") == true)
                throw new IOException("Delayed capture error did not reach the picker");
            await Task.Delay(15, limit.Token);
        }
        Picker()!.RaiseEvent(new KeyEventArgs { Key = Key.Escape, RoutedEvent = InputElement.KeyDownEvent });
        await Task.Delay(60, limit.Token);
        if (Picker() != null || !dialog.IsVisible || !dialog.IsEnabled || delay.Text != "61" ||
            status.Text != problem || source != before || operation.IsCompleted || CaptureDialog == null)
            throw new IOException("Escape lost the error, request or editor contents");
        dialog.Close();
        await operation.WaitAsync(limit.Token);
        if (capturing || CaptureDialog != null || source != before || !IsVisible)
            throw new IOException("Delayed capture callback was not released");
        return "delayed input error, F1 picker, Esc preserves draft and status, modal cleanup";
    }
}
