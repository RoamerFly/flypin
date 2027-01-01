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
        if (cases.Except(all).Any() || cases.Distinct().Count() != cases.Length)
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
            bool quick = route == "quick", compact = route is "full" or "narrow";
            string prefix = "F09-09 "+route+" ";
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
                if (route=="palette")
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
                    bool At(Control? command, int x,int y,int w,int h) =>
                        command?.TranslatePoint(default,control) is { } p &&
                        command.TranslatePoint(new Point(command.Bounds.Width,command.Bounds.Height),control) is { } q &&
                        Math.Abs(p.X*control.RenderScaling-x) < 1 && Math.Abs(p.Y*control.RenderScaling-y) < 1 &&
                        Math.Abs((q.X-p.X)*control.RenderScaling-w) < 1 && Math.Abs((q.Y-p.Y)*control.RenderScaling-h) < 1;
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
