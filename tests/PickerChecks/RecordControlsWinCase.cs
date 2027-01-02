#if CLASSIC_NATIVE && FLYPIN_DIAGNOSTICS
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private static class RecordingFixtureWindow
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Bounds { internal int Left, Top, Right, Bottom; }
        [DllImport("user32")] private static extern bool GetWindowRect(nint hwnd,out Bounds bounds);
        [DllImport("user32")] internal static extern bool IsWindowVisible(nint hwnd);
        [DllImport("user32")] internal static extern int GetWindowLongW(nint hwnd, int field);
        internal static PixelRect Box(nint hwnd)
        {
            if (!GetWindowRect(hwnd,out var b)) throw new IOException("Missing private controller bounds");
            return new(b.Left,b.Top,b.Right-b.Left,b.Bottom-b.Top);
        }
    }

    // Use only W23's lavfi-only diagnostic process. Window checks are local to
    // this private desktop. The generated video never reads the desktop.
    internal async Task CheckRecordControlsWin(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        string[] all = ["standard","quick","full","narrow","palette"];
        var cases = Environment.GetEnvironmentVariable("FLYPIN_RECORD_CONTROLS_WIN")?.Split(',') ?? all;
        if (cases.Except(all).Any(c=>c is not ("quick-board" or "audio-denied" or "audio-failure" or "retake-denied")) || cases.Distinct().Count() != cases.Length)
            throw new IOException("Unknown or repeated recording controls case");
        if (!OperatingSystem.IsWindows() || app.MainWindow != this || !workbench || IsVisible || registered.Count != 0 ||
            canReactivate || tray != null || source != null || TestRecordDialog || capturing || editingVideo ||
            testRecordingPause != null || recordingPause != null || RecordingControlsWin.PatternWork != null ||
            Environment.GetEnvironmentVariable("FLYPIN_TEST_SYNC_WINDOW") != null || RecordingToolbar.DropPatternInput != null)
            throw new IOException("A detached private Windows diagnostics desktop is required");
        if (Portable.Data != Path.Combine(Path.GetFullPath(Root),"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any()) throw new IOException("A fresh control profile is required");
        if (!File.Exists(Path.Combine(AppContext.BaseDirectory,"pattern-test-only")))
            throw new IOException("Missing pattern-test-only marker for synthetic recording worker");
        if (!RecordingToolbar.Available)
            throw new IOException("Synthetic recording worker unavailable: "+RecordingToolbar.MissingWindowsComponent());
        var screen = Screens.Primary ?? throw new IOException("Missing private desktop");
        var work = screen.WorkingArea;
        const int width = 446, height = 192;
        foreach (string route in cases)
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var token = limit.Token;
            bool quick = route is "quick" or "quick-board", compact = route is "full" or "narrow";
            string prefix = "F09-09 "+route+" ";
            if (route=="quick-board" && (Screens.All.Count!=1 || work.Width<1000 || work.Height<680 ||
                screen.Scaling*height+16>260))
                throw new IOException("Quick board requires one private output with space for the controller only");
            var area = route switch
            {
                "full" => new PixelRect(work.Position,new PixelSize(640,360)),
                "narrow" => new PixelRect(work.Position,new PixelSize(330,416)),
                _ => work
            };
            if (area.Intersect(work) != area) throw new IOException("Insufficient private working area");
            var region = route switch
            {
                "full" => new PixelRect(area.Size),
                "narrow" => new PixelRect(12,8,240,140),
                "quick-board" => new PixelRect(340,260,(area.Width-680)&~1,(area.Height-520)&~1),
                "quick" => new PixelRect(area.Width-336,area.Height-176,320,160),
                _ => new PixelRect(20,24,320,160)
            };
            var selected = new PixelRect(area.X+region.X,area.Y+region.Y,region.Width,region.Height);
            string folder = Directory.CreateDirectory(Path.Combine(Root,"控制条-"+route)).FullName;
            Folder.Text = folder;
            using var frame = new SKBitmap(area.Width,area.Height);
            frame.Erase(SKColors.Teal);
            Window? bar = null;
            LifecycleKey? key = null;
            RecordingControlsWin.PatternWork = area;
            testRecordingPause = (owner, callback) =>
            {
                if (!compact || key != null || owner != bar) throw new IOException("Unexpected compact control registration");
                return key = new LifecycleKey(RecordingF8,callback);
            };
            var running = UseSelection(frame,area,region,null,true,null,windowsPattern:true);
            try
            {
                var options = await ChooseRecordingFixture(app,running,0,0,0,token);
                if (options.Source != 0 || options.Camera != null || options.Clicks || options.SupportsCommands)
                    throw new IOException("Unexpected input in synthetic controls fixture");
                options.PreparePattern = () =>
                {
                    bar = app.Windows.Single(w => w.IsVisible && w.Title == (quick ? "FlyPin · 快速 MP4" : "FlyPin · 录屏"));
                    bar.UpdateLayout();
                    return Task.CompletedTask;
                };
                options.ChooseQuickPath = () => Task.FromResult<string?>(Path.Combine(folder,"控件.mp4"));
                options.GetVisualDescendants().OfType<CheckBox>().Single(b => b.Name == "quick").IsChecked = quick;
                static void Press(Button b)
                {
                    if (!b.IsEffectivelyVisible || !b.IsEffectivelyEnabled) throw new IOException("Disabled "+b.Content);
                    b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                async Task Wait(Func<bool> ready, string state)
                {
                    for (int i=0; i<260 && !ready() && !running.IsCompleted; i++) await Task.Delay(35,token);
                    if (running.IsCompleted) await running;
                    if (!ready()) throw new IOException(prefix+state+" "+Message.Text);
                }
                if (route=="retake-denied")
                    options.GetVisualDescendants().OfType<CheckBox>().Single(b=>b.Name=="microphone").IsChecked=true;
                if (route is "audio-denied" or "audio-failure")
                {
                    bool ordinary=route=="audio-failure";
                    T Field<T>(string name) where T:Control =>
                        options.GetVisualDescendants().OfType<T>().Single(c=>c.Name==name);
                    RecordingOptions? Settings()=>app.Windows.OfType<RecordingOptions>().SingleOrDefault(w=>w.IsVisible);
                    const string variable="FLYPIN_TEST_AUDIO_DENIED";
                    try
                    {
                        Field<CheckBox>("microphone").IsChecked=true;
                        Field<CheckBox>("systemAudio").IsChecked=true;
                        foreach (string channel in ordinary ? new[]{"failure"} : new[]{"mic","output"})
                        {
                            Environment.SetEnvironmentVariable(variable,channel);
                            Check(options.Source==3,"F09-07 mixed pattern before "+channel);
                            if (ordinary)
                                Check(Field<ComboBox>("systemAudioDevice").SelectedIndex==0 &&
                                    Field<ComboBox>("microphoneDevice").SelectedIndex==0,"F09-07 both default endpoints");
                            Press(Field<Button>("start"));
                            await Wait(()=>Settings() is { } next && next!=options && next.ClientSize.Width>0,"audio open "+channel);
                            options=Settings()!;
                            options.UpdateLayout();
                            var notice=Field<TextBlock>("deviceNotice");
                            string expected=ordinary?"音源打开失败":channel=="mic"?"麦克风未授权":"系统声音访问被拒绝";
                            string help=ToolTip.GetTip(notice) as string ?? "";
                            Check(options.Source==3 && notice.Text==expected && notice.IsEffectivelyVisible &&
                                (ordinary ? !help.Contains("未授权") && !help.Contains("拒绝") : help.Contains(channel=="mic"?"Windows":"播放设备")) &&
                                !Directory.EnumerateDirectories(Root,".FlyPin-*",SearchOption.AllDirectories).Any(),
                                "F09-07 "+channel+" notice="+notice.Text+" help="+ToolTip.GetTip(notice));
                        }
                        Field<CheckBox>("systemAudio").IsChecked=false;
                        Check(options.Source==2 && Field<TextBlock>("deviceNotice").Text?.Contains("被拒绝")==false,
                            "F09-07 disabling output clears the error and keeps the microphone");
                        options.ChooseQuickPath=()=>Task.FromResult<string?>(Path.Combine(folder,"mic.mp4"));
                        Field<CheckBox>("quick").IsChecked=true;
                        Press(Field<Button>("start"));
                        await Wait(()=>bar?.IsVisible==true && bar.GetVisualDescendants().OfType<TextBlock>().Any(
                            t=>t.Name=="recordingStatus" && t.Text?.StartsWith("录制中")==true),"mic-only restart");
                        await Task.Delay(1450,token);
                        Press(bar!.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string=="停止并保存"));
                        await running.WaitAsync(token);
                        Check(lastRecording==Path.Combine(folder,"mic.mp4") && File.Exists(lastRecording) &&
                            !Directory.EnumerateDirectories(Root,".FlyPin-*",SearchOption.AllDirectories).Any(),
                            "F09-07 mic-only export after "+(ordinary?"default playback failure":"two denials")+", no orphan session");
                        continue;
                    }
                    finally { Environment.SetEnvironmentVariable(variable,null); }
                }
                Press(options.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "start"));
                await Wait(() => bar != null, "controller window");
                var control = bar!;
                nint hwnd = control.TryGetPlatformHandle()?.Handle ?? 0;
                if (hwnd == 0) throw new IOException("Missing controller HWND");
                var status = control.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "recordingStatus");
                Button? Find(string text) => control.GetVisualDescendants().OfType<Button>().SingleOrDefault(b =>
                    b.IsEffectivelyVisible && b.IsEffectivelyEnabled && b.Content as string == text);
                bool Caption(string state) => status.Text is { } label && label.StartsWith(state+"   ",StringComparison.Ordinal) &&
                    label.EndsWith($"     {region.Width} × {region.Height}",StringComparison.Ordinal) &&
                    TimeSpan.TryParse(label.Split(' ',StringSplitOptions.RemoveEmptyEntries)[1],out var elapsed) &&
                    elapsed >= TimeSpan.FromSeconds(1);
                await Wait(() => Caption("录制中") && RecordingToolbar.DropPatternInput != null, "live controls "+status.Text);
                bool At(Control? command, int x,int y,int w,int h) =>
                    command?.TranslatePoint(default,control) is { } p &&
                    command.TranslatePoint(new Point(command.Bounds.Width,command.Bounds.Height),control) is { } q &&
                    Math.Abs(p.X*control.RenderScaling-x) < 1 && Math.Abs(p.Y*control.RenderScaling-y) < 1 &&
                    Math.Abs((q.X-p.X)*control.RenderScaling-w) < 1 && Math.Abs((q.Y-p.Y)*control.RenderScaling-h) < 1;
                if (route=="quick-board")
                {
                    void LayoutCheck(bool paused)
                    {
                        control.UpdateLayout();
                        var stop=Find("停止并保存") ?? throw new IOException("Missing Stop");
                        var at=stop.PointToScreen(default)-control.PointToScreen(default);
                        Check(At(stop,155,28,150,34) &&
                            (Find("继续")!=null)==paused && Find("暂停")==null && Find("重录")==null,
                            prefix+$"paused={paused}, stop at {at}, continue visible={Find("继续")!=null}");
                    }
                    LayoutCheck(false);
                    Press(Find("标注")!);
                    RecordingInkBoard? Board()=>app.Windows.OfType<RecordingInkBoard>().SingleOrDefault(w=>w.IsVisible);
                    await Wait(()=>Board()!=null && Caption("已暂停"),"board paused");
                    Board()!.Close();
                    await Wait(()=>Board()==null && Find("继续")!=null,"return to controls");
                    LayoutCheck(true);
                    Press(Find("继续")!);
                    await Wait(()=>Caption("录制中") && Find("停止并保存")!=null,"resume");
                    await Task.Delay(1100,token);
                    LayoutCheck(false);
                    Press(Find("停止并保存")!);
                    await running.WaitAsync(token);
                    Check(lastRecording==Path.Combine(folder,"控件.mp4") && File.Exists(lastRecording) &&
                        !control.IsVisible && !Directory.EnumerateDirectories(folder).Any(),prefix+"saved and released");
                    continue;
                }
                if (route=="retake-denied")
                {
                    Press(Find("暂停")!);
                    await Wait(()=>Caption("已暂停") && Find("继续")!=null,"sealed");
                    var clip=Directory.EnumerateFiles(Root,"clip-*.mkv",SearchOption.AllDirectories).Single();
                    var bytes=await File.ReadAllBytesAsync(clip,token);
                    Press(Find("重录")!);
                    Window? Confirm()=>app.Windows.SingleOrDefault(w=>w.Title=="重新录制" && w.IsVisible);
                    await Wait(()=>Confirm()!=null,"confirm replacement");
                    Environment.SetEnvironmentVariable("FLYPIN_TEST_AUDIO_DENIED","mic");
                    try
                    {
                        Press(Confirm()!.GetVisualDescendants().OfType<Button>().Single(b=>b.IsDefault && Equals(b.Content,"是")));
                        await Wait(()=>status.Text?.StartsWith("麦克风未授权")==true && Find("继续")!=null,"denied replacement");
                        Check(Find("停止并剪辑")!=null && File.ReadAllBytes(clip).SequenceEqual(bytes) &&
                            Directory.EnumerateDirectories(Root,".FlyPin-*",SearchOption.AllDirectories).Count()==1,
                            "F09-15 denied retake retained exactly one session, original bytes, Continue and Stop: "+status.Text);
                    }
                    finally { Environment.SetEnvironmentVariable("FLYPIN_TEST_AUDIO_DENIED",null); }
                    Press(Find("继续")!);
                    await Wait(()=>Caption("录制中") && Find("暂停")!=null,"resume after access restored");
                    await Task.Delay(1150,token);
                    Press(Find("暂停")!);
                    await Wait(()=>Caption("已暂停") && Find("继续")!=null,"seal after restore");
                    Check(File.ReadAllBytes(clip).SequenceEqual(bytes) &&
                        Directory.EnumerateFiles(Root,"clip-*.mkv",SearchOption.AllDirectories).Count()==2 &&
                        !control.GetVisualDescendants().OfType<Button>().Any(b=>b.IsEffectivelyVisible && b.Classes.Contains("audioWarning")),
                        "F09-15 resumed original after access restored, two clips and no stale access warning");
                }
                else if (route=="palette")
                {
                    bool ColorOf(Button? button,string key) =>
                        button?.Background is Avalonia.Media.ISolidColorBrush actual &&
                        Application.Current!.TryGetResource(key,control.ActualThemeVariant,out var value) &&
                        value is Avalonia.Media.ISolidColorBrush expected && actual.Color==expected.Color;
                    var sky=control.GetVisualDescendants().OfType<AuroraSky>().Single();
                    Check(sky.IsEffectivelyVisible && !sky.IsHitTestVisible &&
                        Math.Abs(sky.Bounds.Width-control.ClientSize.Width)<1.6 &&
                        Math.Abs(sky.Bounds.Height-control.ClientSize.Height)<1.6 &&
                        ColorOf(Find("停止并剪辑"),"FlyPinMint") && ColorOf(Find("操作桌面"),"FlyPinMint") &&
                        ColorOf(Find("画笔"),"FlyPinPanel") && ColorOf(Find("暂停"),"FlyPinPanel"),
                        prefix+"compact sky and classic colors on the active and inactive commands");
                }
                else if (compact)
                {
                    Check(key?.Released == 0 && !control.IsVisible && !RecordingFixtureWindow.IsWindowVisible(hwnd) &&
                        registered.Count == 0, prefix+"recording with native controller hidden; only in-memory pause route");
                    key!.Fire();
                    await Wait(() => control.IsVisible && Find("继续") != null && Caption("已暂停"), "pause and recall");
                    var recalled = RecordingFixtureWindow.Box(hwnd);
                    Check(key.Released == 1 && recordingPause == null && RecordingFixtureWindow.IsWindowVisible(hwnd) &&
                        area.Intersect(recalled) == recalled && Find("重录") != null && Find("停止并剪辑") != null &&
                        Find("×") != null, prefix+"same HWND recalled inside "+area+" at "+recalled+" "+status.Text);
                }
                else
                {
                    var actual = RecordingFixtureWindow.Box(hwnd);
                    var expected = quick ? area.Position : width+region.Right <= area.Width
                        ? new PixelPoint(area.Right-width,area.Y) : new PixelPoint(area.X,area.Bottom-height);
                    Check(key == null && RecordingFixtureWindow.IsWindowVisible(hwnd) &&
                        (RecordingFixtureWindow.GetWindowLongW(hwnd,-20) & 8) != 0 && !actual.Intersects(selected) &&
                        actual.Position == expected && actual.Width == width && actual.Height == height &&
                        Math.Abs(control.ClientSize.Width*control.RenderScaling-width) < 0.01 &&
                        Math.Abs(control.ClientSize.Height*control.RenderScaling-height) < 0.01,
                        prefix+"topmost HWND "+actual+" work="+area+" target="+selected+" scale="+control.RenderScaling+
                        " client="+control.ClientSize+" "+status.Text);
                    var ink = control.GetVisualDescendants().OfType<Canvas>().Single(c => c.Name == "recordingInkTools");
                    string geometry = string.Join(" ", new[] { "暂停", "重录", "停止并保存", "停止并剪辑", "操作桌面" }
                        .Select(Find).OfType<Button>().Select(b => $"{b.Content}={b.TranslatePoint(default,control)}/{b.Bounds.Size}"));
                    Check((quick ? Find("暂停") == null && Find("重录") == null && At(Find("停止并保存"),155,28,150,34)
                        : At(Find("暂停"),3,28,80,34) && At(Find("重录"),85,28,76,34) &&
                          At(Find("停止并剪辑"),165,28,138,34)) &&
                        ink.IsEffectivelyVisible && At(Find("操作桌面"),3,66,94,33) && Find("画笔") != null,
                        prefix+"legacy action row and inline ink positions, controls enabled "+geometry);
                    control.Position = selected.Position;
                    await Task.Delay(95,token);
                    var after = RecordingFixtureWindow.Box(hwnd);
                    Check(!after.Intersects(selected) && area.Intersect(after) == after,
                        prefix+"controller-only move into recording rejected, final native bounds "+after);
                }
                await Snap(control,"record-controls-"+route);
                Press(Find("×") ?? throw new IOException("No controller close action"));
                Window? Dialog() => app.Windows.SingleOrDefault(w => w.IsVisible && w.Title == "退出录屏");
                await Wait(() => Dialog() != null,"discard question");
                Press(Dialog()!.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "是" && b.IsDefault));
                await running.WaitAsync(token);
                Check(!control.IsVisible && !RecordingFixtureWindow.IsWindowVisible(hwnd) && registered.Count == 0 &&
                    recordingPause == null && RecordingToolbar.DropPatternInput == null && lastRecording == null &&
                    !Directory.EnumerateFileSystemEntries(folder).Any(),prefix+"discard released native controls and temporary session");
            }
            finally
            {
                // If the operation failed while its UI was still active, keep
                // the test route in place until the private process exits.
                if (running.IsCompleted)
                {
                    testRecordingPause = null;
                    RecordingControlsWin.PatternWork = null;
                }
            }
        }
    }
}
#endif
