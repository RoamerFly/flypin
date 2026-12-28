using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Layout;
using Avalonia.VisualTree;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task VerifyMacRecording(string folder, bool x11 = false)
    {
        var allowed = x11 ? RecordingHost.LocalX11 && RecordingHost.Fixture :
            OperatingSystem.IsMacOS() && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true";
        if (!allowed ||
            Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop ||
            !Record.IsVisible) throw new IOException("Expected disposable macOS or Xvfb desktop with complete recorder");
        Folder.Text = folder;
        var (areas, index) = DesktopCapture.Displays(Screens);
        var area = areas[index];
        // An off-centre marker with black margins exposes incorrect display
        // origins, axis inversions and point-to-pixel scaling.
        var marker = new Border {
            Width = 256, Height = 112, Margin = new Thickness(56, 160, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Background = Brushes.Lime
        };
        var target = new Window {
            Title = "FlyPin recording test", Topmost = true, WindowDecorations = WindowDecorations.None,
            Background = Brushes.Black, Content = marker, Position = area.Position, Width = area.Width, Height = area.Height,
            WindowStartupLocation = WindowStartupLocation.Manual
        };
        target.Show();
        if (!x11) MacPointer.CoverDisplay(target, area);
        try
        {
            Hide();
            await Task.Delay(850);
            // Compare with an independent screenshot, away from the centre
            // where system dialogs may obscure the fixture on small runners.
            using (var check = await DesktopCapture.Grab(area, false, CancellationToken.None))
            {
                if (check == null) throw new IOException("Missing screenshot");
                for (int y = 4; y < 160; y += 8)
                for (int x = 4; x < 320; x += 8)
                {
                    var pixel = check.GetPixel((24 + x) * check.Width / area.Width,
                        (136 + y) * check.Height / area.Height);
                    bool inside = x >= 32 && x < 288 && y >= 24 && y < 136;
                    if (pixel.Red > 20 || pixel.Blue > 20 || (inside ? pixel.Green < 220 : pixel.Green > 20))
                        throw new IOException($"Reference scene obscured at {x},{y}: {pixel}");
                }
                Console.WriteLine("PASS independent screenshot of recording scene");
            }
            var recording = Capture(record: true, select: size => {
                Console.WriteLine($"Display {area} screenshot {size}");
                int X(int n) => (int)Math.Round((double)n * size.Width / area.Width);
                int Y(int n) => (int)Math.Round((double)n * size.Height / area.Height);
                File.WriteAllText(Path.Combine(folder, "crop.txt"), $"{X(320)} {Y(160)}");
                return new PixelRect(X(24), Y(136), X(320), Y(160));
            });
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(65));
            async Task<Button> Find(string title)
            {
                while (true)
                {
                    await Task.Delay(50, limit.Token);
                    if (recording.IsCompleted) { await recording; throw new IOException("Early exit"); }
                    var bar = desktop.Windows.SingleOrDefault(w => w.Title == "FlyPin · 录屏");
                    if (bar == null || !bar.IsVisible) continue;
                    var button = bar.GetVisualDescendants().OfType<Button>()
                        .SingleOrDefault(b => b.Content as string == title && b.IsEffectivelyEnabled);
                    if (button != null) return button;
                }
            }
            void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            string? mode = x11 ? null : Environment.GetEnvironmentVariable("FLYPIN_TEST_MODE");
            bool useCamera = int.TryParse(x11 ? null : Environment.GetEnvironmentVariable("FLYPIN_TEST_CORNER"), out int corner);
            int sourceMode = mode switch { "--monitor" => 1, "--mic" => 2, "--mix" => 3, _ => 0 };
            var options = await ChooseRecordingFixture(desktop,recording,sourceMode,useCamera ? 2 : 0,corner,limit.Token);
            foreach (var title in new[] { "开始录制", "继续录制" })
            {
                var start = title == "开始录制" ? options.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "start")
                    : await Find("继续");
                Click(start);
                Window? bar;
                Button? pause;
                do
                {
                    await Task.Delay(50, limit.Token);
                    if (recording.IsCompleted) { await recording; throw new IOException("Early exit"); }
                    bar = desktop.Windows.SingleOrDefault(w => w.Title == "FlyPin · 录屏");
                    pause = bar?.GetVisualDescendants().OfType<Button>().SingleOrDefault(b => b.Content as string == "暂停" && b.IsEffectivelyEnabled);
                } while (bar == null || pause == null);
                if (!x11 && Environment.GetEnvironmentVariable("FLYPIN_TEST_EXCHANGE") == "1")
                {
                    await Task.Delay(2800);
                    // Simulate loss of the desktop while the second segment is open.
                    // The worker sees EOF on its control pipe and keeps the pending clip.
                    if (title == "继续录制") Environment.Exit(0);
                }
                string? drop = x11 ? null : Environment.GetEnvironmentVariable("FLYPIN_TEST_DROP");
                bool interruptCamera = drop != null && title == "开始录制";
                if (interruptCamera)
                {
                    await Task.Delay(1100);
                    File.WriteAllText(drop!, "drop");
                    await Task.Delay(1350);
                }
                else await Task.Delay(1750);
                if (bar.IsVisible) Click(pause);
                else ShortcutChecks.TestKey(0x77, 0x42, 0x64);
                await Find("继续");
                if (drop != null)
                {
                    File.Delete(drop);
                    bool lost = bar.GetVisualDescendants().OfType<TextBlock>()
                        .Any(t => t.Text == "摄像头不可用" && t.IsVisible);
                    if (lost != interruptCamera) throw new IOException("Camera state mismatch");
                }
                if (title == "开始录制")
                {
                    if (mode is "--mix" or "--mic")
                    {
                        Click(await Find("关闭麦克风"));
                        await Find("开启麦克风");
                    }
                    marker.Background = Brushes.Red;
                    await Task.Delay(900);
                    marker.Background = Brushes.Blue;
                    await Task.Delay(550);
                }
            }
            Click(await Find("停止并剪辑"));
            await CheckRecordingEditor(desktop,recording,folder,limit.Token);
            await recording.WaitAsync(limit.Token);
            using var claim = GlobalShortcut.RegisterRecordingPause(target, () => { });
            Console.WriteLine($"PASS {(x11 ? "X11" : "Mac")} recording controls, editor and shortcut availability");
        }
        finally { target.Close(); }
    }
}
