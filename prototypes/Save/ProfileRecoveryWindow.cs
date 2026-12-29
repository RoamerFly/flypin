using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace FlyPin.Desktop;

// This is the only app window when an interrupted profile migration cannot
// recover. Do not construct the editor, load pins or write profile preferences.
internal sealed class ProfileRecoveryWindow : Window
{
    private const string Caption = "FlyPin · 资料恢复";
    private readonly string details;
    private readonly Button capture = new() { Content = "截图并复制  F1" };
    private readonly Button copy = new() { Content = "复制详情" };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private CancellationTokenSource? operation;
    internal Func<Window, CancellationToken, Task<bool>> CaptureRegion { get; init; } = SaveWindow.CopyDialogRegion;

    internal ProfileRecoveryWindow(string message, string backup)
    {
        Title = Caption;
        ClassicCaptureFields.Apply(this);
        Width = 548;
        Height = 326;
        MinWidth = 430;
        MinHeight = 260;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        details = message + "\n\n资料备份目录\n" + backup;
        var close = new Button { Content = "关闭" };
        capture.Classes.Add("accent");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Right, Children = { copy, capture, close } };
        var header = new TextBlock { Text = "请保留资料备份，排除下方问题后重启 FlyPin。",
            FontWeight = FontWeight.SemiBold, FontSize = 17, TextWrapping = TextWrapping.Wrap };
        var error = new TextBox { IsReadOnly = true, AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap, Text = details };
        SaveWindow.ConfigureEditor(error);
        ScrollViewer.SetVerticalScrollBarVisibility(error, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        Grid.SetRow(error, 1);
        Grid.SetRow(status, 2);
        Grid.SetRow(buttons, 3);
        Content = new Grid { Margin = new(22), RowDefinitions = new("Auto,*,Auto,Auto"),
            RowSpacing = 12, Children = { header, error, status, buttons } };
        status.Text = "可框选报错区域，或复制含备份路径的文字。";
        capture.Click += (_, _) => Copy(true);
        copy.Click += (_, _) => Copy(false);
        close.Click += (_, _) => Close();
        AddHandler(InputElement.KeyDownEvent, (_, e) => {
            if (e.Key == Key.F1) { e.Handled = true; Copy(true); }
            else if (e.Key == Key.Escape) { e.Handled = true; Close(); }
        }, RoutingStrategies.Tunnel);
        Closed += (_, _) => operation?.Cancel();
    }

    // The usual single-instance listener belongs to SaveWindow, which is
    // intentionally absent here. Route a second launch to the recovery UI.
    internal void Receive(DesktopAction action) => Dispatcher.UIThread.Post(() => {
        if (!IsVisible || operation != null) return;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        if (action is DesktopAction.Capture or DesktopAction.Copy) Copy(true);
    });

    private async void Copy(bool image)
    {
        if (!IsVisible || operation != null) return;
        using var cancel = operation = new CancellationTokenSource();
        copy.IsEnabled = capture.IsEnabled = false;
        try
        {
            if (image)
            {
                if (!await CaptureRegion(this, cancel.Token)) return;
            }
            else
            {
                var clipboard = Clipboard ?? throw new IOException("无法连接剪贴板。");
                await clipboard.SetTextAsync(details);
            }
            if (IsVisible)
            {
                status.Text = image ? "已复制截图" : "已复制错误详情和备份路径";
                Title = Caption + " · " + status.Text;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            Title = Caption;
            status.Text = image ? "截图失败，可按 F1 重试或复制详情。" : "复制失败，请选中文字后手动复制。";
        }
        finally
        {
            operation = null;
            if (IsVisible) { copy.IsEnabled = capture.IsEnabled = true; Activate(); }
        }
    }
}
