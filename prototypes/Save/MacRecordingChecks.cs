using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task VerifyMacRecording(string folder)
    {
        if (!OperatingSystem.IsMacOS() || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop ||
            !Record.IsVisible) throw new IOException("Expected disposable Mac desktop with complete recorder");
        Folder.Text = folder;
        var (areas, index) = DesktopCapture.Displays(Screens);
        var area = areas[index];
        var target = new Window {
            Title = "FlyPin recording test", WindowDecorations = WindowDecorations.None,
            Background = Brushes.Lime, Position = area.Position, Width = area.Width, Height = area.Height
        };
        target.Show();
        MacPointer.CoverDisplay(target, area);
        try
        {
            await Task.Delay(850);
            var recording = Capture(record: true, select: size => {
                Console.WriteLine($"Display {area} screenshot {size}");
                return new PixelRect(size.Width / 2 - 160, size.Height / 2 - 80, 320, 160);
            });
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(65));
            async Task<Button> Find(string title)
            {
                while (true)
                {
                    await Task.Delay(50, limit.Token);
                    if (recording.IsCompleted) { await recording; throw new IOException("Early exit"); }
                    var bar = desktop.Windows.SingleOrDefault(w => w.Title == "FlyPin 区域录屏");
                    if (bar == null || !bar.IsVisible) continue;
                    var button = bar.GetVisualDescendants().OfType<Button>()
                        .SingleOrDefault(b => b.Content as string == title && b.IsEnabled);
                    if (button != null) return button;
                }
            }
            void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            foreach (var title in new[] { "开始录制", "继续录制" })
            {
                var start = await Find(title);
                var bar = desktop.Windows.Single(w => w.Title == "FlyPin 区域录屏");
                Click(start);
                while (!start.IsEnabled)
                {
                    if (recording.IsCompleted) await recording;
                    await Task.Delay(50, limit.Token);
                }
                if (bar.IsVisible || start.Content as string != "暂停") throw new IOException("Not recording");
                await Task.Delay(1750);
                Console.WriteLine("Sending F8");
                ShortcutChecks.TestKey(0x77, 0x42, 0x64);
                await Find("继续录制");
                if (title == "开始录制")
                {
                    target.Background = Brushes.Red;
                    await Task.Delay(900);
                    target.Background = Brushes.Blue;
                    await Task.Delay(550);
                }
            }
            Click(await Find("保存"));
            await recording.WaitAsync(limit.Token);
            using var claim = GlobalShortcut.RegisterRecordingPause(target, () => { });
            Console.WriteLine("PASS Mac recording controls and F8 release");
        }
        finally { target.Close(); }
    }
}
