using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private async Task ShowShortcutCommands(Window owner)
    {
        var dialog = new Window
        {
            Title = "系统快捷键命令", Width = 660, Height = 610, MinWidth = 420, MinHeight = 335,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var intro = new TextBlock
        {
            Text = "在系统的键盘设置中新建自定义快捷键，粘贴对应命令并分配按键。关闭 FlyPin 设置后再试用。",
            TextWrapping = TextWrapping.Wrap
        };
        var list = new StackPanel { Spacing = 14, Margin = new(1, 1, 12, 1) };
        var feedback = new TextBlock
        {
            Text = "移动程序后，请重新复制命令。", TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        var close = new Button { Content = "完成", IsCancel = true, MinWidth = 72,
            HorizontalContentAlignment = HorizontalAlignment.Center };
        close.Classes.Add("accent");
        close.Click += (_, _) => dialog.Close(true);

        // Keep the same labels and command builder as the global shortcut
        // editor and the quick-copy menu, including AppImage and dotnet paths.
        void Add(DesktopAction action, int labelIndex)
        {
            string name = ShortcutProfile.Labels[labelIndex];
            var label = new TextBlock { Text = name, FontWeight = FontWeight.SemiBold };
            var command = new TextBox
            {
                Text = CaptureCommand(action), IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
                AcceptsReturn = true, MaxHeight = 94, FontSize = 13
            };
            var copy = new Button { Content = "复制", MinWidth = 72, VerticalAlignment = VerticalAlignment.Center,
                HorizontalContentAlignment = HorizontalAlignment.Center };
            AutomationProperties.SetName(command, name + "命令");
            AutomationProperties.SetName(copy, "复制“" + name + "”命令");
            copy.Click += async (_, _) =>
            {
                copy.IsEnabled = false;
                try
                {
                    await CopyCommandAsync(action);
                    feedback.Text = $"已复制“{name}”命令。";
                }
                catch (Exception error) { feedback.Text = error.Message; }
                finally { copy.IsEnabled = true; }
            };
            var row = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 12,
                Children = { command, copy } };
            Grid.SetColumn(copy, 1);
            list.Children.Add(new StackPanel { Spacing = 4, Children = { label, row } });
        }

        if (DesktopCapture.UsesPortal && canReactivate)
        {
            dialog.Title = "系统快捷键";
            intro.Text = "可向系统申请按键，或将下方命令粘贴到系统键盘设置。请勿为同一操作重复绑定。";
            list.Children.Add(PortalKeysPanel(dialog));
        }
        Add(DesktopAction.Capture, 0);
        Add(DesktopAction.Copy, 5);
        Add(DesktopAction.Custom, 2);
        Add(DesktopAction.Pin, 1);
        Add(DesktopAction.Restore, 3);
        Add(DesktopAction.ClosePins, 4);
        list.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13,
            Text = "开启贴图会话恢复后，可直接用命令启动 FlyPin 并恢复最近关闭的贴图。关闭全部贴图只对运行中的 FlyPin 生效。" });
        var scroll = new ScrollViewer { Content = list };
        var footer = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 12,
            Children = { feedback, close } };
        Grid.SetColumn(close, 1);
        dialog.Content = new Grid { Margin = new(22), RowDefinitions = new("Auto,*,Auto"), RowSpacing = 16,
            Children = { intro, scroll, footer } };
        Grid.SetRow(scroll, 1);
        Grid.SetRow(footer, 2);
        await ShowSettingsDialog(dialog, owner);
    }
}
