using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private const string ProjectHome = "https://github.com/RoamerFly/FlyPin";
    private const string DeveloperHome = "https://github.com/RoamerFly";
    private const string ClassicHelp = ProjectHome + "#readme";

    private async void OpenClassicHelp()
    {
        try
        {
            if (!await Launcher.LaunchUriAsync(new Uri(ClassicHelp)))
                TrayMessage("无法打开使用说明。");
        }
        catch (Exception error) { ShowDesktopError(error.Message); }
    }

    private async void ClearLocalHistory()
    {
        var dialog = new Window { Title = "清除本地记录", Width = 350,
            SizeToContent = SizeToContent.Height, CanResize = false };
        var fields = new[] { "截图内容历史", "截图范围历史", "保存的复拍基准", "已关闭的贴图记录" }
            .Select(label => new CheckBox { Content = label, MinHeight = 29 }).ToArray();
        var body = new StackPanel { Spacing = 3, Margin = new Thickness(16,10) };
        body.Children.Add(ClassicText("选择要清除的记录"));
        var apply = ClassicButton("清除所选记录", () => dialog.Close(true));
        apply.HorizontalAlignment = HorizontalAlignment.Left;
        apply.Width = 147;
        apply.Height = 36;
        apply.IsEnabled = false;
        foreach (var field in fields)
        {
            field.IsCheckedChanged += (_, _) => apply.IsEnabled = fields.Any(f => f.IsChecked == true);
            body.Children.Add(field);
        }
        body.Children.Add(apply);
        dialog.Content = body;
        try
        {
            if (!await ShowCapturableDialog<bool>(dialog, this) || closed) return;
            if (fields[0].IsChecked == true)
            {
                var folder = Path.Combine(Portable.Data, "history");
                var (items, skipped) = await Task.Run(() => LegacyReview.Scan(folder, CancellationToken.None));
                if (items.Count != 0) await LegacyReview.MoveLocal(items.ToArray(), false, CancellationToken.None);
                if (skipped > 0) TrayMessage($"已保留 {skipped} 个无法读取的记录。");
            }
            if (fields[1].IsChecked == true) await RegionHistory.Remember(Portable.Data, null);
            if (fields[2].IsChecked == true)
            {
                await baselineWrites;
                if (closed || savingBaseline) return;
                var baseline = Path.Combine(Portable.Data, "baseline.flypin");
                if (File.Exists(baseline))
                {
                    var folder = Path.Combine(Portable.Data, "history-trash");
                    if (Directory.CreateDirectory(folder).Attributes.HasFlag(FileAttributes.ReparsePoint))
                        throw new IOException("无法将基准移入链接目录。");
                    File.Move(baseline, Path.Combine(folder, $"baseline-{Guid.NewGuid():N}.flypin"));
                }
                ResetWorkbenchReview();
            }
            if (fields[3].IsChecked == true) CommitClosedPins([], []);
        }
        catch (Exception error) { ShowDesktopError(error.Message); }
    }
}
