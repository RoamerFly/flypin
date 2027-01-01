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
        if (Environment.GetEnvironmentVariable("FLYPIN_CHECK_SHORTCUT_CUES") == "1")
        {
            CheckRecordingCommands(folder);
            return;
        }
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
        bool classic = Environment.GetEnvironmentVariable("FLYPIN_CHECK_CLASSIC_RECORD") == "1";
        bool quick = Environment.GetEnvironmentVariable("FLYPIN_CHECK_QUICK_RECORD") == "1";
        void Passed(string check)
        {
            if (classic || quick) File.AppendAllText(Path.Combine(folder,quick ? "classic-quick.txt" : "classic-record.txt"),"PASS " + check + "\n");
        }
        Window? Toolbar() => desktop.Windows.SingleOrDefault(w => w.Title is "FlyPin · 录屏" or "FlyPin · 快速 MP4");
        async Task<Button> Find(string text)
        {
            while (true)
            {
                await Task.Delay(50, limit.Token);
                if (recording.IsCompleted) { await recording; throw new IOException("Early toolbar exit"); }
                if (Toolbar() is not { IsVisible: true } bar) continue;
                var button = bar.GetVisualDescendants().OfType<Button>()
                    .SingleOrDefault(b => b.IsEffectivelyEnabled && b.Content as string == text);
                if (button != null) return button;
            }
        }
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var options = await ChooseRecordingFixture(desktop,recording,3,0,0,limit.Token);
        var start = options.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "start");
        if (quick)
        {
            options.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "quick").IsChecked = true;
            options.ChooseQuickPath = () => Task.FromResult<string?>(Path.Combine(folder,"FlyPin_quick.mp4"));
        }
        Passed("455x365 options, devices off initially, independent monitor and mic");
        bool cues = Environment.GetEnvironmentVariable("FLYPIN_TEST_CUES") == "1";
        bool strokes = Environment.GetEnvironmentVariable("FLYPIN_TEST_INK") == "1";
        if (cues) options.PreparePattern = PrepareCues;
        else if (strokes) options.PreparePattern = PrepareInk;
        Click(start);
        if (quick)
        {
            var stop = await Find("停止并保存");
            if (options.FastPath == null || Path.Exists(options.FastPath)) throw new IOException("Quick destination not chosen before recording");
            Passed("quick path selected before recording");
            await Task.Delay(1150,limit.Token);
            Click(stop);
            await recording.WaitAsync(limit.Token);
            if (!File.Exists(options.FastPath) || Directory.EnumerateDirectories(folder,".FlyPin-*").Any() ||
                desktop.Windows.OfType<VideoExportDialog>().Any() || Message.Text?.Contains(" · ") != true)
                throw new IOException("Quick output or codec report missing");
            Passed("direct MP4, no editor, cleanup. "+Message.Text);
            return;
        }
        await Find("暂停");
        if (Toolbar() is not { } bar || PixelSize.FromSize(bar.ClientSize,bar.RenderScaling) != new PixelSize(446,192)) throw new IOException("Wrong physical toolbar dimensions");
        Passed("446x192 controls");
        async Task Finish()
        {
            Click(await Find("停止并剪辑"));
            await CheckRecordingEditor(desktop,recording,folder,limit.Token,classic);
            await recording.WaitAsync(limit.Token);
        }
        async Task PrepareCues()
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
        }
        async Task PrepareInk()
        {
            // Test the toolbar and actual Skia layer. No OS pointer injection,
            // live audio routing or capture of the interactive desktop.
            Click(await Find("标注"));
            await Task.Delay(120, limit.Token);
            var board = desktop.Windows.OfType<RecordingInkBoard>().Single(w => w.IsVisible);
            void Press(string label) => Click(board.GetVisualDescendants().OfType<Button>()
                .Single(b => b.IsEffectivelyEnabled && b.Content as string == label));
            Press("矩形");
            board.AddStroke([new MarkPoint(40, 30), new MarkPoint(240, 125)]);
            Press("撤销");
            Press("重做");
            board.Close();
        }
        if (cues || strokes)
        {
            await Task.Delay(cues ? 1780 : 820, limit.Token);
            await Finish();
            if (!EditLastRecording.IsVisible || Directory.EnumerateDirectories(Portable.Workspace("temp"), ".FlyPin-*").Any())
                throw new IOException("Recording not offered to editor or unfinished overlay files");
            return;
        }
        if (classic)
        {
            await Task.Delay(820,limit.Token);
            async Task Restart(bool accept)
            {
                Click(await Find("重录"));
                Window? question;
                while ((question = desktop.Windows.SingleOrDefault(w => w.IsVisible && w.Title == "重新录制")) == null)
                    await Task.Delay(50,limit.Token);
                Click(question.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == (accept ? "是" : "否") && (accept ? b.IsDefault : b.IsCancel)));
                await Find("暂停");
            }
            var first = Directory.GetDirectories(Portable.Workspace("temp"),".FlyPin-*").Single();
            await Restart(false);
            if (!Directory.Exists(first)) throw new IOException("Cancelled restart removed the old recording");
            Passed("cancel restart returns to recording and keeps previous clips");
            await Task.Delay(770,limit.Token);
            await Restart(true);
            if (Directory.Exists(first) || Directory.GetDirectories(Portable.Workspace("temp"),".FlyPin-*").Length != 1)
                throw new IOException("Confirmed restart did not replace the previous recording");
            Passed("confirmed restart discards old fragments and resumes");
            Click(await Find("矩形"));
            var layer = desktop.Windows.OfType<RecordingInkBoard>().SingleOrDefault(w => w.IsVisible);
            if (layer == null || layer.Position != new PixelPoint(40,40)) throw new IOException("Missing in-place annotation layer");
            layer.AddStroke([new MarkPoint(40,30),new MarkPoint(240,125)]);
            Click(await Find("撤销")); Click(await Find("重做"));
            Click(await Find("操作桌面"));
            if (layer.IsHitTestVisible || !layer.HasMarks) throw new IOException("Could not return to desktop");
            Passed("in-place rectangle, undo, redo, desktop passthrough");
        }
        await Task.Delay(1600);
        Click(await Find("暂停"));
        Click(await Find("继续"));
        await Find("暂停");
        await Task.Delay(1600);
        Passed("pause/resume");
        await Finish();
        Passed("stop directly to 680x500 editor, preview, six speeds, discard cancel, PgDn/PgUp, trim/speed, time and progress export");
        Show();
        string file = Directory.GetFiles(folder, "FlyPin_*.mp4").Single();
        if (Toolbar() != null || Directory.EnumerateDirectories(Portable.Workspace("temp"), ".FlyPin-*").Any() ||
            Message.Text != "已保存   " + Path.GetFileName(file))
            throw new IOException("Recording output or toolbar cleanup failed");
        Passed("recording session cleaned, output reported");
    }
}
