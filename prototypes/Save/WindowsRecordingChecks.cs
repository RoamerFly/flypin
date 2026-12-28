using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task VerifyWindowsRecording(string folder)
    {
        if (!OperatingSystem.IsWindows() || !Record.IsVisible || source == null ||
            Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            throw new IOException("Expected Windows editor with recording support");
        Folder.Text = folder;
        if (RecordingToolbar.MissingWindowsComponent() is string missing)
        {
            Record.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (capturing || Message.Text == null || !Message.Text.Contains(missing) ||
                !Message.Text.Contains("完整解压") || !Message.Text.Contains("修复安装"))
                throw new IOException("Missing repair guidance");
            File.WriteAllText(Path.Combine(folder, "repair.txt"), Message.Text);
            return;
        }
        using var frame = new SkiaSharp.SKBitmap(1280, 720);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(55));
        // Enter at the selection callback. No desktop pixels or audio devices are used.
        Hide();
        var recording = UseSelection(frame, new PixelRect(0, 0, 1280, 720),
            new PixelRect(40, 40, 320, 160), null, true, null, windowsPattern: true);
        Window? Toolbar() => desktop.Windows.SingleOrDefault(w => w.Title == "FlyPin 区域录屏");
        async Task<Button> Find(string text)
        {
            while (true)
            {
                await Task.Delay(50, limit.Token);
                if (recording.IsCompleted) { await recording; throw new IOException("Early toolbar exit"); }
                if (Toolbar() is not { IsVisible: true } bar) continue;
                var button = bar.GetVisualDescendants().OfType<Button>()
                    .SingleOrDefault(b => b.IsEnabled && b.Content as string == text);
                if (button != null) return button;
            }
        }
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var start = await Find("开始录制");
        if (Environment.GetEnvironmentVariable("FLYPIN_TEST_CUES") == "1")
        {
            // Desktop coordinates on a second, 2x monitor. No real input is sampled.
            PixelPoint? Relative(int x) => DesktopCapture.RecordingClicks.Map(new(-800, 0, 800, 500),
                new(40, 40, 320, 160), new(1600, 1000), new(x, 55));
            if (Relative(-730) != new PixelPoint(100, 70) || Relative(-620) != null)
                throw new IOException("Click mapped outside the recording selection");
            Click(await Find("标注"));
            await Task.Delay(150, limit.Token);
            var board = desktop.Windows.OfType<RecordingInkBoard>().Single(w => w.IsVisible);
            board.AddStroke([new MarkPoint(30, 25), new MarkPoint(220, 25)]);
            board.InsertCue!(Relative(-730), true, null);
            Click(board.GetVisualDescendants().OfType<Button>()
                .Single(b => b.Content as string == "插入按键提示"));
            board.Close();
            Click(start);
            await Find("暂停");
            await Task.Delay(1780, limit.Token);
            Click(await Find("保存"));
            await recording.WaitAsync(limit.Token);
            return;
        }
        if (Environment.GetEnvironmentVariable("FLYPIN_TEST_INK") == "1")
        {
            // Test the toolbar and actual Skia layer. No OS pointer injection,
            // live audio routing or capture of the interactive desktop.
            Click(await Find("标注"));
            await Task.Delay(120, limit.Token);
            var board = desktop.Windows.OfType<RecordingInkBoard>().Single(w => w.IsVisible);
            void Press(string label) => Click(board.GetVisualDescendants().OfType<Button>()
                .Single(b => b.IsEnabled && b.Content as string == label));
            Press("矩形");
            board.AddStroke([new MarkPoint(40, 30), new MarkPoint(240, 125)]);
            Press("撤销");
            Press("重做");
            board.Close();
            Toolbar()!.GetVisualDescendants().OfType<ComboBox>().Single(c => c.IsVisible).SelectedIndex = 3;
            Click(start);
            await Find("暂停");
            await Task.Delay(820, limit.Token);
            Click(await Find("保存"));
            await recording.WaitAsync(limit.Token);
            if (!EditLastRecording.IsVisible || Directory.EnumerateDirectories(folder, ".FlyPin-*").Any())
                throw new IOException("Recording not offered to editor or unfinished overlay files");
            return;
        }
        var audio = Toolbar()!.GetVisualDescendants().OfType<ComboBox>().Single(c => c.IsVisible);
        if (audio.SelectedIndex != 0 || audio.Items[3]?.ToString() != "系统和麦克风")
            throw new IOException("Unexpected default audio mode");
        audio.SelectedIndex = 3;
        Click(start);
        await Find("暂停");
        await Task.Delay(1600);
        Click(await Find("暂停"));
        Click(await Find("继续录制"));
        await Find("暂停");
        await Task.Delay(1600);
        Click(await Find("保存"));
        await recording.WaitAsync(limit.Token);
        Show();
        string file = Directory.GetFiles(folder, "FlyPin_*.mp4").Single();
        if (Toolbar() != null || Directory.EnumerateDirectories(folder, ".FlyPin-*").Any() ||
            Message.Text != "已保存   " + Path.GetFileName(file))
            throw new IOException("Recording output or toolbar cleanup failed");
    }
}
