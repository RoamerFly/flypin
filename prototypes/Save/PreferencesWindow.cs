using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace FlyPin.Desktop;

public partial class ClassicPreferences : Window
{
    public ClassicPreferences()
    {
        InitializeComponent();
        ClassicCaptureFields.Apply(this);
        FontSize = 9.5 * 96 / 72;
        ActualThemeVariantChanged += (_,_) => RefreshControlBrushes();
        RefreshControlBrushes();
    }
}

public partial class SaveWindow
{
    private void OpenPreferences(object? sender, RoutedEventArgs args) => ShowPreferences();

    private async void ShowPreferences()
    {
        if (closed || pinExport || capturing || savingImage || quickBusy || CaptureDialog != null ||
            !IsEnabled || OwnedWindows.Any(w => w.IsVisible)) return;
        try
        {
            var dialog = new ClassicPreferences
            {
                Icon = Icon,
                WindowStartupLocation = IsVisible ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen
            };
            var editor = new PreferenceEditor(this, dialog);
            editor.Open();
            await ShowSettingsDialog(dialog, this);
        }
        catch (Exception error) { if (!closed) Report(error.Message); }
    }

    private async Task<bool> ConfirmPreference(Window owner, string title, string prompt, string action)
    {
        var cancel = new Button { Content = "取消", IsCancel = true, IsDefault = true };
        var accept = new Button { Content = action, Classes = { "accent" } };
        var dialog = new Window
        {
            Title = title, Width = 440, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel { Margin = new Thickness(20), Spacing = 16, Children = {
                new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap },
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8, Children = { cancel, accept } }
            } }
        };
        cancel.Click += (_, _) => dialog.Close(false);
        accept.Click += (_, _) => dialog.Close(true);
        return await ShowSettingsDialog(dialog, owner);
    }

    private async Task<bool> ConfirmStopPinRecovery(Window owner)
    {
        var cancel = new Button { Content = "取消", IsCancel = true, IsDefault = true };
        var stop = new Button { Content = "关闭并移除自动副本" };
        var confirm = new Window
        {
            Title = "关闭贴图会话恢复", WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 460, SizeToContent = SizeToContent.Height, CanResize = false,
            Content = new StackPanel { Margin = new Thickness(22), Spacing = 14, Children = {
                new TextBlock { Text = "停止自动保存贴图会话？", FontSize = 18, FontWeight = FontWeight.SemiBold },
                new TextBlock { TextWrapping = TextWrapping.Wrap,
                    Text = "FlyPin 将移除自动建立的贴图、分组和最近关闭记录的恢复副本。下次启动时无法再从这些副本恢复。" },
                new TextBlock { TextWrapping = TextWrapping.Wrap,
                    Text = "已导出的图片、截图历史，以及逐张选择“重启后保留”的贴图会保留。" },
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 10, Children = { cancel, stop } }
            } }
        };
        cancel.Click += (_, _) => confirm.Close(false);
        stop.Click += (_, _) => confirm.Close(true);
        confirm.Opened += (_, _) => cancel.Focus();
        return await ShowSettingsDialog(confirm, owner);
    }
}
