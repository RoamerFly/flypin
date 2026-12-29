#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckRecordSnap(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        string[] all = ["move", "lost", "covered", "late", "replaced"];
        var routes = Environment.GetEnvironmentVariable("FLYPIN_RECORD_SNAP")?.Split(',') ?? all;
        if (routes.Except(all).Any() || routes.Distinct().Count() != routes.Length ||
            app.MainWindow != this || !workbench || IsVisible || closed || capturing || canReactivate ||
            tray != null || source != null || questions != null || registered.Count != 0 || testCaptureSource != null ||
            testMediaSelection != null || testCaptureOutput != null || TestRecordDialog || TestRecordSnap != null ||
            Portable.Data != Path.Combine(Path.GetFullPath(Root),"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Requires a private Windows desktop and a fresh synthetic recording profile.");
        var monitor = Screens.Primary ?? throw new IOException("Private desktop has no primary monitor");
        var display = monitor.Bounds;
        new CaptureGuideSettings(CaptureDetectElements:false, NestedCaptureCursor:false).Store(Portable.Data);
        var draft = new SKBitmap(128,80);
        draft.Erase(SKColors.Orange);
        SetSource(draft, anchor:new ReviewAnchor(display,display.Size,new(16,22,128,80),"win"));
        await pendingPreview;
        var saved = CurrentReviewAnchor();
        Folder.Text = Directory.CreateDirectory(Path.Combine(Root,"录制选区")).FullName;
        foreach (var route in routes)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var token = deadline.Token;
            Task Wait(Func<bool> ready, string stage) => InkUndoCase.Until(ready, route+" "+stage, token);
            string folder = Path.Combine(Directory.CreateDirectory(Path.Combine(Root,route)).FullName,"retake-fixture");
            using var child = StartBaselineChild(folder,"window-fixture");
            Window? cover = null;
            Task? operation = null;
            try
            {
                await Wait(() => File.Exists(Path.Combine(folder,"ready")), "own window ready");
                SnapWindow? Native()
                {
                    var windows = new Dictionary<int,SnapWindow>();
                    DesktopCapture.WindowsBoxes(windows);
                    foreach (var item in windows.Values)
                        if (item.ProcessId == child.Id && item.Bounds.Width >= 320 && item.Bounds.Height >= 192)
                            return item;
                    return null;
                }
                var initial = Native() ?? throw new IOException("Missing recording window");
                var box = initial.Bounds;
                bool snap = route is "move" or "covered";
                var original = snap ? box : new PixelRect(box.X+36,box.Y+32,256,128);
                var moved = new PixelRect(original.X+176,original.Y+120,original.Width,original.Height);
                async Task Move()
                {
                    File.WriteAllText(Path.Combine(folder,"move"),"");
                    await Wait(() => Native() is { } next && next.Handle == initial.Handle &&
                        next.Bounds.X == box.X+176 && next.Bounds.Y == box.Y+120, "window translated");
                }
                int reads = 0, visits = 0;
                var local = default(PixelRect);
                TestRecordDialog = true;
                testCaptureOutput = _ => throw new IOException("Unexpected clipboard delivery");
                testCaptureSource = (area,cancel) =>
                {
                    cancel.ThrowIfCancellationRequested();
                    if (++reads != 1 || area.Intersect(original) != original) throw new IOException("Unexpected source "+area);
                    local = new PixelRect(original.X-area.X, original.Y-area.Y, original.Width, original.Height);
                    var frame = new SKBitmap(area.Width,area.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
                    frame.Erase(SKColors.Gold);
                    using var canvas = new SKCanvas(frame);
                    using var paint = new SKPaint { Color = SKColors.Teal };
                    canvas.DrawRect(local.X, local.Y, local.Width, local.Height, paint);
                    return Task.FromResult<SKBitmap?>(frame);
                };
                TestRecordSnap = async (target,crop,frame) =>
                {
                    ++visits;
                    Check(route is not ("covered" or "replaced") && visits == 1 && target == (route == "move" ? moved : original) &&
                        crop == new PixelRect(original.X-display.X,original.Y-display.Y,original.Width,original.Height) &&
                        frame.GetPixel(crop.X,crop.Y) == SKColors.Teal && source == draft && draft.GetPixel(0,0) == SKColors.Orange,
                        $"F09-04 {route} resolved target {target}, initial ink crop {crop} from selected frame, no workbench reuse");
                    if (route == "late") await Move();
                };
                operation = Capture(cancel:token);
                Window? Selector() => app.Windows.FirstOrDefault(w => w.IsVisible && w.Title == "选择截图区域");
                RecordingOptions? Options() => app.Windows.OfType<RecordingOptions>().SingleOrDefault(w => w.IsVisible);
                await Wait(() => operation.IsCompleted || Selector()?.ClientSize.Width > 300, "picker");
                if (operation.IsCompleted) await operation;
                var picker = Selector()?.GetVisualDescendants().OfType<RegionPicker>().Single()
                    ?? throw new IOException("Missing region picker");
                await Wait(() => picker.Bounds.Width > 300, "picker layout");
                picker.ConfirmRecordingFixture(local, snap);
                await Wait(() => operation.IsCompleted || Options()?.ClientSize.Width > 300, "options");
                if (operation.IsCompleted) await operation;
                var dialog = Options() ?? throw new IOException("No recording options");
                var start = dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "start");
                if (route == "move") await Move();
                if (route is "lost" or "replaced")
                {
                    File.WriteAllText(Path.Combine(folder,"move"),"");
                    File.WriteAllText(Path.Combine(folder,"end"),"");
                    await child.WaitForExitAsync(token);
                    if (child.ExitCode != 0 || DesktopCapture.RecordingWindowExists(initial.Handle))
                        throw new IOException("Fixture window still present");
                }
                if (route is "covered" or "replaced")
                {
                    cover = new Window { WindowDecorations=WindowDecorations.None, ShowActivated=false, Topmost=true,
                        WindowStartupLocation=WindowStartupLocation.Manual, Position=new(original.X+16,original.Y+16),
                        Width=100, Height=76, Content=new TextBlock { Text="遮挡" } };
                    cover.Show();
                    await Wait(() => cover.ClientSize.Width>0, "obstructing window");
                    if (route == "replaced" && (DesktopCapture.RecordingWindowExists(initial.Handle) ||
                        !original.Contains(cover.Position) || DesktopCapture.RecordingAreaClear(original)))
                        throw new IOException("The old HWND must be gone and another window must cover the original area.");
                }
                if (!start.IsEffectivelyEnabled || visits != 0 || reads != 1 || !dialog.IsVisible)
                    throw new IOException("Expected one selection frame and explicit start");
                start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                string? rejected = null;
                try { await operation.WaitAsync(token); }
                catch (IOException error) when (route is "covered" or "late" or "replaced") { rejected=error.Message; }
                bool expected = route switch
                {
                    "covered" => visits == 0 && rejected?.Contains("遮挡") == true,
                    "replaced" => visits == 0 && rejected?.Contains("原窗口已关闭，无法确认选区未被遮挡") == true,
                    "late" => visits == 1 && rejected?.Contains("重新框选") == true,
                    _ => visits == 1 && rejected == null
                };
                Check(expected && reads == 1 && !capturing && !IsVisible && Selector() == null && Options() == null &&
                    source == draft && CurrentReviewAnchor() == saved && registered.Count == 0 && lastRecording == null &&
                    !Directory.EnumerateFileSystemEntries(CurrentFolder).Any(),
                    $"F09-04 {route} {(snap ? "snap" : "drag")} explicit start, preflight={visits}, " +
                    (rejected ?? "accepted before device access") + ", original workbench intact");
            }
            finally
            {
                cover?.Close();
                if (operation is { IsCompleted:false })
                {
                    deadline.Cancel();
                    foreach (var window in app.Windows.OfType<RecordingOptions>().Where(w => w.IsVisible).ToArray())
                        window.Close(false);
                    try { await operation.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
                }
                TestRecordSnap = null;
                TestRecordDialog = false;
                testCaptureSource = null;
                testCaptureOutput = null;
                if (!child.HasExited)
                {
                    if (Directory.Exists(folder))
                    {
                        File.WriteAllText(Path.Combine(folder,"move"),"");
                        File.WriteAllText(Path.Combine(folder,"end"),"");
                    }
                    try { await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)); }
                    catch (TimeoutException) { if (!child.HasExited) child.Kill(); await child.WaitForExitAsync(); }
                }
            }
        }
    }
}

internal sealed partial class RegionPicker
{
    internal void ConfirmRecordingFixture(PixelRect box, bool snap)
    {
        var root = this.GetPresentationSource()?.RootVisual ?? throw new IOException("Missing private selector");
        var content = ContentRect();
        Point At(int x,int y) => this.TranslatePoint(new Point(content.X+content.Width*(x+0.2)/selectionSize.Width,
            content.Y+content.Height*(y+0.2)/selectionSize.Height),root) ?? throw new IOException("No picker origin");
        using var pointer = new Pointer(956,PointerType.Mouse,true);
        var start = snap ? At(box.X+42,box.Y+39) : At(box.X,box.Y);
        var end = snap ? start : At(box.Right,box.Bottom);
        RaiseEvent(new PointerPressedEventArgs(this,pointer,root,start,1,
            new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),0,1));
        RaiseEvent(new PointerEventArgs(PointerMovedEvent,this,pointer,root,end,2,
            new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.Other),0));
        RaiseEvent(new PointerReleasedEventArgs(this,pointer,root,end,3,
            new(0,PointerUpdateKind.LeftButtonReleased),0,MouseButton.Left));
        if (recalled != box || snap != (snapHit?.Box == box) || !CanChooseAction)
            throw new IOException($"Expected recording {(snap ? "snap" : "drag")} {box}; got {recalled}, hit={snapHit?.Box}");
        RaiseEvent(new KeyEventArgs { RoutedEvent=KeyDownEvent, Key=Key.G });
    }
}
#endif
