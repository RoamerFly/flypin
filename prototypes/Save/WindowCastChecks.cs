using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task VerifyWindowRecording(string folder, bool interrupt)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop ||
            !Record.IsVisible || !DesktopCapture.UsesPortal) throw new IOException("Missing portal recorder");
        Folder.Text = folder;
        var capture = Capture(select: size => size == new PixelSize(320, 200)
            ? new PixelRect(32, 20, 192, 110) : throw new IOException("Wrong stream size"), record: true);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(24));
        async Task<Button> Find(string title)
        {
            while (true)
            {
                await Task.Delay(40, limit.Token);
                if (capture.IsCompleted) { await capture; throw new IOException("Recorder closed early"); }
                var bar = desktop.Windows.SingleOrDefault(w => w.Title == "FlyPin 区域录屏");
                if (bar == null || !bar.IsVisible) continue;
                var button = bar.GetVisualDescendants().OfType<Button>()
                    .SingleOrDefault(b => b.Content as string == title && b.IsEnabled);
                if (button != null) return button;
            }
        }
        void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var start = await Find("开始录制");
        int audio = 0;
        if (Environment.GetEnvironmentVariable("FLYPIN_CAST_TONES") is string option)
        {
            var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            if (Environment.GetEnvironmentVariable("WAYLAND_DISPLAY") != "private-test" ||
                !RecordingHost.Fixture || !RecordingHost.PortalAudio ||
                Environment.GetEnvironmentVariable("PULSE_SERVER") != $"unix:{runtime}/pulse/native" ||
                !int.TryParse(option, out audio) || audio is < 1 or > 3)
                throw new IOException("Private audio fixture required");
            var bar = desktop.Windows.Single(w => w.Title == "FlyPin 区域录屏");
            var choices = bar.GetVisualDescendants().OfType<ComboBox>().Where(b => b.IsVisible).ToArray();
            if (choices.Length != 2 || choices.Any(c => c.SelectedIndex != 0))
                throw new IOException("Audio and camera must default to off");
            choices.Single(c => c.ItemCount == 4).SelectedIndex = audio;
            if (audio == 3) choices.Single(c => c.ItemCount == 5).SelectedIndex = 1;
        }
        Click(start);
        await Find("暂停");
        await Task.Delay(1350);
        if (audio >= 2)
        {
            Click(await Find("关闭麦克风"));
            await Find("开启麦克风");
            await Task.Delay(1200);
        }
        Click(await Find("暂停"));
        var resume = await Find("继续录制");
        File.WriteAllText(Path.Combine(folder, "paused"), "");
        await Task.Delay(1100);
        File.WriteAllText(Path.Combine(folder, "resume"), "");
        await Task.Delay(400);
        Click(resume);
        await Find("暂停");
        await Task.Delay(1300);
        if (audio >= 2)
        {
            Click(await Find("开启麦克风"));
            await Find("关闭麦克风");
            await Task.Delay(1600);
        }
        if (interrupt) File.WriteAllText(Path.Combine(folder, "stop"), "");
        else Click(await Find("保存"));
        try { await capture.WaitAsync(limit.Token); if (interrupt) throw new IOException("Revocation ignored"); }
        catch (IOException e) when (interrupt && e.Message.Contains("共享已结束")) { }
        if (!IsVisible || desktop.Windows.Any(w => w.Title == "FlyPin 区域录屏"))
            throw new IOException("Window recording did not release toolbar");
        if (interrupt)
        {
            var session = RecordingRecovery.Find(folder).Single();
            await RecordingRecovery.Export(session, false).WaitAsync(limit.Token);
        }
    }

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
