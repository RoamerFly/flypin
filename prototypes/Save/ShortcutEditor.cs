using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private async void EditBindings(object? sender,RoutedEventArgs e)
    {
        if (closed || capturing || !GlobalF1.IsVisible || !IsEnabled) return;
        try { await ConfigureBindings(this); }
        catch (Exception error) { if (!closed) Report(error.Message); }
    }

    private async Task ConfigureBindings(Window owner)
    {
        var dialog = new Window { Title = "全局快捷键", Width = 492, SizeToContent = SizeToContent.Height,
            CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var panel = new StackPanel { Margin = new(24), Spacing = 12 };
        var fields = new List<TextBox>();
        panel.Children.Add(new TextBlock { Text = "留空取消绑定。示例  Ctrl+Shift+A、Alt+1、F6。录屏控制条隐藏时，F8 临时用于暂停录制。", TextWrapping = TextWrapping.Wrap });
        for (int i = 0; i < ShortcutProfile.Labels.Length; i++)
        {
            var label = ShortcutProfile.Labels[i];
            var field = new TextBox { MaxLength = 48, Width = 248,
                Text = bindings.Where(pair => pair.Value == i).Select(pair => pair.Key.ToString()).FirstOrDefault() ?? "" };
            Avalonia.Automation.AutomationProperties.SetName(field,label);
            fields.Add(field);
            panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12,
                Children = { new TextBlock { Text = label, Width = 180, VerticalAlignment = VerticalAlignment.Center }, field } });
        }
        var message = new TextBlock { TextWrapping = TextWrapping.Wrap, MinHeight = 40,
            Text = GlobalF1.IsChecked == true ? "保存后立即生效。全屏暂停时会释放全部全局快捷键。" :
                "全局快捷键已关闭。保存后请在主窗口勾选启用。" };
        var defaults = new Button { Content = "恢复默认" };
        var retry = new Button { Content = RetryShortcutLabel };
        ToolTip.SetTip(retry, "只重试已保存但未注册的快捷键，不会应用本窗口中尚未保存的修改。");
        retry.Click += (_, _) => message.Text = RetryShortcuts();
        var cancel = new Button { Content = "取消", IsCancel = true };
        var save = new Button { Content = "保存", IsDefault = true };
        save.Classes.Add("accent");
        defaults.Click += (_,_) => {
            for (int i = 0; i < fields.Count; i++) fields[i].Text = ShortcutProfile.Defaults[i];
        };
        cancel.Click += (_,_) => dialog.Close();
        save.Click += (_,_) => {
            try
            {
                ApplyBindings(fields.Select(field => field.Text?.Trim() ?? "").ToArray());
                dialog.Close();
            }
            catch (Exception error) { message.Text = error.Message; }
        };
        panel.Children.Add(message);
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12,
            HorizontalAlignment = HorizontalAlignment.Right, Children = { defaults,retry,cancel,save } });
        dialog.Content = panel;
        dialog.Opened += (_,_) => { fields[0].Focus(); fields[0].SelectAll(); };
        await ShowSettingsDialog(dialog, owner);
    }
}
