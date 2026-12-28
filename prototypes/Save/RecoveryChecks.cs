using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task VerifyRecoveryWindow(string output)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop ||
            Environment.GetEnvironmentVariable("FLYPIN_RESTORE_TEST") != "1" ||
            Environment.GetEnvironmentVariable("FLYPIN_DAMAGED_FOLDER") is not string folder)
            throw new IOException("Expected isolated recovery fixture");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(55));
        async Task Wait(Func<bool> ready, string stage)
        {
            while (!ready())
            {
                if (limit.IsCancellationRequested) throw new TimeoutException(stage + " " + Message.Text);
                await Task.Delay(40);
            }
        }
        var before = source ?? throw new IOException("Missing source image");
        if (!Recover.IsEffectivelyVisible || !Recover.IsEnabled) throw new IOException("Missing recovery action");
        Folder.Text = folder;
        Recover.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Window? ActiveDialog() => desktop.Windows.SingleOrDefault(w => w.Title?.StartsWith("恢复录屏") == true);
        await Wait(() => ActiveDialog()?.IsVisible == true, "open");
        var dialog = ActiveDialog()!;
        var controls = dialog.GetVisualDescendants().ToArray();
        var save = controls.OfType<Button>().Single(b => b.IsDefault);
        bool full = Environment.GetEnvironmentVariable("FLYPIN_FULL_VOLUME_TEST") == "1";
        var partial = controls.OfType<CheckBox>().Single();
        if (partial.IsEffectivelyVisible != full || partial.IsChecked == true)
            throw new IOException("Unexpected partial export option");
        var expected = full ? RecordingRecovery.VolumeFull : RecordingRecovery.InvalidClip;
        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Wait(() => !dialog.IsVisible || dialog.Title!.Contains("未完成"), "validation");
        if (!dialog.IsVisible || !save.IsEnabled || source != before || CaptureDialog == null ||
            !controls.OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Text == expected))
            throw new IOException("Missing validation message or retry action");
        File.WriteAllText(Path.Combine(output, "failed-as-expected"), "");
        await Wait(() => File.Exists(Path.Combine(output, "retry")), "fixture replacement");
        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Wait(() => !capturing || dialog.Title!.Contains("未完成"), "retry");
        if (capturing || ActiveDialog() != null || CaptureDialog != null || source != before ||
            Message.Text?.StartsWith("已保存") != true) throw new IOException("Retry failed");
        Folder.Text = output;
        Stem.Text = "unchanged";
        Format.SelectedIndex = 0;
        WriteImage();
    }
}
