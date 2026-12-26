using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task VerifyWindowScroll(string folder, bool revoke)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            throw new IOException("Desktop required");
        if (!WindowSharing.IsVisible || WindowSharing.IsChecked == true) throw new IOException("Sharing must be opt-in");
        WindowSharing.IsChecked = true;
        var original = source;
        var capture = Capture(select: size => new PixelRect(0, 0, size.Width, size.Height), horizontal: false);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        foreach (int offset in new[] { 0, 48, 112, 176, 240 })
        {
            while (true)
            {
                await Task.Delay(40, limit.Token);
                if (capture.IsCompleted) { await capture; throw new IOException("Toolbar exited early"); }
                var bar = desktop.Windows.SingleOrDefault(w => w.Title == "FlyPin 滚动截图");
                if (bar == null || !bar.IsVisible) continue;
                var controls = bar.GetVisualDescendants().ToArray();
                if (offset != 0 && !controls.OfType<TextBlock>().Any(t => t.Text == $"已拼接 {200 + offset} px")) continue;
                if (revoke || offset == 240)
                {
                    if (revoke) File.WriteAllText(Path.Combine(folder, "stop"), "");
                    else controls.OfType<Button>().Single(b => b.Content is "完成")
                        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    try { await capture.WaitAsync(limit.Token); if (revoke) throw new IOException("Revocation ignored"); }
                    catch (IOException e) when (revoke && e.Message.Contains("共享已结束") && source == original) { }
                    if (!IsVisible || desktop.Windows.Contains(bar)) throw new IOException("Editor not restored");
                    Folder.Text = folder;
                    Stem.Text = "scroll";
                    Format.SelectedIndex = 0;
                    WriteImage();
                    return;
                }
                File.WriteAllText(Path.Combine(folder, $"seen-{offset}"), "");
                break;
            }
        }
    }
}
