using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using SkiaSharp;

namespace FlyPin.Desktop;

internal static class ScrollToolbar
{
    internal static PixelPoint? Placement(PixelRect area, PixelRect target, double scale, int toolbarWidth = 514, int toolbarHeight = 60)
    {
        int width = (int)Math.Ceiling(toolbarWidth * scale), height = (int)Math.Ceiling(toolbarHeight * scale);
        if (width>area.Width || height>area.Height) return null;
        int gap = (int)Math.Ceiling(12 * scale);
        int x = Math.Clamp(target.X, area.X, Math.Max(area.X, area.Right - width));
        int y = Math.Clamp(target.Y, area.Y, Math.Max(area.Y, area.Bottom - height));
        if (area.Bottom - target.Bottom >= height + gap) return new(x, target.Bottom + gap);
        if (target.Y - area.Y >= height + gap) return new(x, target.Y - height - gap);
        if (area.Right - target.Right >= width + gap) return new(target.Right + gap, y);
        if (target.X - area.X >= width + gap) return new(target.X - width - gap, y);
        return null;
    }

    internal static void EnableMove(Window bar,Control handle)
    {
        handle.Cursor = new Cursor(StandardCursorType.SizeAll);
        handle.PointerPressed += (_,e) => {
            if (e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed) bar.BeginMoveDrag(e);
        };
    }

    internal static Task<SKBitmap?> Run(ScrollSession session, PixelRect area, PixelRect region,
        PixelSize desktop, double scale, bool horizontal, WindowCast? cast = null,
        SaveWindow.ArchiveTicket? archive = null)
    {
        var target = new PixelRect(area.X + region.X, area.Y + region.Y, region.Width, region.Height);
        return RunSession(session, area, region, desktop, scale, horizontal, cast, archive, cast?.Revoked ?? default,
            token => GrabNext(area, target, desktop, region, cast, token));
    }

    internal static async Task<SKBitmap?> RunSession(ScrollSession session, PixelRect area, PixelRect region,
        PixelSize desktop, double scale, bool horizontal, WindowCast? cast, SaveWindow.ArchiveTicket? archive,
        CancellationToken revoked, Func<CancellationToken, Task<SKBitmap?>> read)
    {
        LongCaptureSettings settings;
        try { settings = LongCaptureSettings.Read(Portable.Data); }
        catch (Exception) { settings = LongCaptureSettings.Defaults; }
        var target = new PixelRect(area.X + region.X, area.Y + region.Y, region.Width, region.Height);
        var placementTarget = desktop == area.Size ? target : CastMonitor.Map(area, desktop, region);
        var position = !DesktopCapture.UsesPortal && placementTarget is PixelRect mapped
            ? Placement(area, mapped, scale) : null;
        bool manual = cast == null && (DesktopCapture.UsesPortal || !position.HasValue || desktop != area.Size);
        var status = new TextBlock {
            Text = cast != null ? "正在共享窗口 · 请慢滚" : horizontal ? "向左或向右缓慢滚动" : "向上或向下缓慢滚动",
            Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        var trim = new CheckBox { Width = 96, Height = 28, MinHeight = 24, Content = "回滚裁切",
            IsChecked = settings.LongTrimReverse, Foreground = Brushes.White };
        using var pointer = new ScrollPointer(horizontal);
        var include = new CheckBox { Width = 88, Content = "保留指针", IsVisible = !DesktopCapture.UsesPortal,
            Height = 28, MinHeight = 24, IsChecked = !DesktopCapture.UsesPortal && settings.LongIncludeCursor,
            Foreground = Brushes.White };
        var auto = new CheckBox { Content = "自动", Width = 62, Height = 28, MinHeight = 24, Foreground = Brushes.White,
            IsEnabled = !DesktopCapture.UsesPortal || cast?.CanScroll == true };
        Avalonia.Automation.AutomationProperties.SetName(auto, "自动滚动");
        ToolTip.SetTip(auto, !auto.IsEnabled ? "在设置 → 截图 → 长截图允许共享窗口滚动，需桌面授权。"
            : cast != null ? "把指针移到共享选区中心并滚动。移回控制栏可停止。"
            : "滚动选区中心的窗口，沿用上一次手动滚动方向。");
        include.IsCheckedChanged += (_, _) => pointer.Clear();
        var done = new Button { Width = 66, Content = "完成", Classes = { "accent" } };
        var cancel = new Button { Width = 66, Content = "取消" };
        var next = new Button { Width = 76, Content = "下一帧", IsVisible = manual };
        var editor = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow as SaveWindow;
        var more = new Button { Content = "…", Width = 28, Padding = new Thickness(1),
            HorizontalContentAlignment = HorizontalAlignment.Center, IsVisible = editor != null };
        Avalonia.Automation.AutomationProperties.SetName(more, "长截图更多操作");
        ToolTip.SetTip(more, "复制、贴图、识字、编辑保存或从当前画面重新开始");
        var preview = new Button { Content = "预览", FontSize = 12, Width = 62, Padding = new Thickness(4, 2),
            HorizontalContentAlignment = HorizontalAlignment.Center };
        ToolTip.SetTip(preview, "查看、复制或保存当前长图，关闭预览后继续拼接");
        var controls = new StackPanel {
            Orientation = Orientation.Horizontal, Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { new StackPanel { Children = { include, trim } }, next, cancel, done }
        };
        var grid = new Grid { ColumnDefinitions = new("*,Auto"), Margin = new Thickness(12, 0) };
        Grid.SetColumn(controls, 1);
        var grip = new Border { Background = Brushes.Transparent, Child = status };
        status.FontSize = 12;
        grip.Padding = new Thickness(0, 0, 4, 32);
        var tools = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom,
            Spacing = 4, Margin = new Thickness(0,0,0,3), Children = { auto, preview, more } };
        grid.Children.Add(grip);
        grid.Children.Add(tools);
        grid.Children.Add(controls);
        var bar = new Window {
            Title = "FlyPin 滚动截图", Width = 514, Height = 60, CanResize = false,
            WindowDecorations = WindowDecorations.None, Topmost = true, ShowActivated = false,
            Background = Brush.Parse("#173E3B"), Content = grid
        };
        if (!DesktopCapture.UsesPortal) bar.Position = position ?? area.Position;
        else EnableMove(bar,grip);
        // Sharing ends independently of the document. It must cancel the wheel
        // and any pending read, but never an active save or the user's decision.
        using var stop = new CancellationTokenSource();
        using var capture = CancellationTokenSource.CreateLinkedTokenSource(stop.Token, revoked);
        bool accepted = false, take = false, closed = false, previewRequested = false;
        bool reviewing = false;
        TaskCompletionSource? resumeAction = null;
        ScrollDriver? driver = null;
        int direction = 1;
        void Message(string text)
        {
            status.Text = text;
            ToolTip.SetTip(status, text);
        }
        void StopAuto(string? message = null)
        {
            var previous = driver;
            driver = null;
            previous?.Dispose();
            auto.IsChecked = false;
            next.IsEnabled = !previewRequested;
            if (message != null) Message(message);
        }
        auto.IsCheckedChanged += (_, _) =>
        {
            if (auto.IsChecked == true && auto.IsEnabled && !capture.IsCancellationRequested && !previewRequested)
            {
                driver = new ScrollDriver(area, desktop, region, cast, horizontal, direction, capture.Token);
                take = false;
                next.IsEnabled = false;
                Message(horizontal ? direction > 0 ? "正在向右滚动" : "正在向左滚动" :
                    direction > 0 ? "正在向下滚动" : "正在向上滚动");
            }
            else if (driver != null) StopAuto("已停止自动滚动");
        };
        if (cast?.CanScroll == true)
            bar.PointerEntered += (_, _) => { if (driver != null) StopAuto("指针已返回，自动滚动停止。"); };
        void Complete() { accepted = true; stop.Cancel(); }
        using var controller = editor?.AttachScrollController(bar, Complete);
        done.Click += (_, _) => Complete();
        cancel.Click += (_, _) => stop.Cancel();
        next.Click += (_, _) => take = true;
        ScrollAction requested = ScrollAction.Preview;
        void RequestAction(ScrollAction action)
        {
            if (!preview.IsEnabled || stop.IsCancellationRequested) return;
            if (action == ScrollAction.Restart && capture.IsCancellationRequested) return;
            requested = action;
            previewRequested = true;
            if (driver != null) StopAuto("操作结束后可重新开启自动滚动。");
            take = false;
            auto.IsEnabled = preview.IsEnabled = next.IsEnabled = more.IsEnabled = false;
            resumeAction?.TrySetResult();
        }
        void KeepResult(string? detail = null)
        {
            if (reviewing || stop.IsCancellationRequested) return;
            reviewing = true;
            capture.Cancel();
            StopAuto();
            take = false;
            if (requested == ScrollAction.Restart) previewRequested = false;
            auto.IsEnabled = next.IsEnabled = false;
            auto.IsVisible = next.IsVisible = trim.IsVisible = include.IsVisible = false;
            preview.IsEnabled = more.IsEnabled = !previewRequested;
            more.Flyout?.Hide();
            more.Flyout = ScrollActions.Menu(RequestAction, settings.LongShortcuts, restart: false);
            ToolTip.SetTip(more, "复制、贴图、识字或保存已拼接的长图");
            ToolTip.SetTip(preview, "预览或保存当前长图，不再读取屏幕");
            bar.Title = "FlyPin · 长截图已停止";
            Message((revoked.IsCancellationRequested ? "共享已结束" : "取帧已停止") +
                $" · 已保留 {session.Length} px，可保存或完成");
            if (!string.IsNullOrWhiteSpace(detail)) ToolTip.SetTip(status, status.Text + "\n" + detail);
        }
        more.Flyout = ScrollActions.Menu(RequestAction, settings.LongShortcuts);
        preview.Click += (_, _) => RequestAction(ScrollAction.Preview);
        bar.Closed += (_, _) => { closed = true; stop.Cancel(); };
        bar.KeyDown += (_, e) => {
            if (e.Key == Key.Escape) { e.Handled = true; stop.Cancel(); return; }
            if (!settings.LongShortcuts || !preview.IsEnabled) return;
            if (editor != null && ScrollActions.Command(e.Key, e.KeyModifiers) is ScrollAction choice)
            {
                e.Handled = true;
                RequestAction(choice);
                return;
            }
            if (e.KeyModifiers != KeyModifiers.None) return;
            if (e.Key == Key.A && auto.IsEnabled)
            {
                e.Handled = true;
                auto.IsChecked = auto.IsChecked != true;
            }
            if (e.Key == Key.E || e.Key == Key.Enter && !manual && !preview.IsFocused && !auto.IsFocused && !cancel.IsFocused && !more.IsFocused)
            {
                e.Handled = true;
                Complete();
            }
        };
        var token = stop.Token;
        try
        {
            bar.Show();
            if (manual) status.Text = "滚动后点下一帧";
            if (!revoked.IsCancellationRequested) await Task.Delay(450, token);
            while (!token.IsCancellationRequested)
            {
                if (revoked.IsCancellationRequested) KeepResult();
                if (reviewing && !previewRequested)
                {
                    // No polling or acquisition while reviewing the last good frame.
                    resumeAction = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    await resumeAction.Task.WaitAsync(token);
                    resumeAction = null;
                    continue;
                }
                if (previewRequested)
                {
                    // Serialize every output with frame acquisition. No pending
                    // Append can mutate the document while its snapshot is used.
                    previewRequested = false;
                    var action = requested;
                    if (!reviewing) Message("已暂停拼接");
                    try
                    {
                        if (action == ScrollAction.Restart)
                        {
                            if (manual) bar.Hide();
                            await Task.Delay(350, capture.Token);
                            using var request = CancellationTokenSource.CreateLinkedTokenSource(capture.Token);
                            request.CancelAfter(TimeSpan.FromSeconds(90));
                            using var fresh = await read(request.Token);
                            if (fresh == null) Message("未获得新画面，已保留原拼接");
                            else
                            {
                                // Replace only after the new first frame has loaded.
                                var replacement = await Task.Run(() => new ScrollSession(fresh, horizontal), capture.Token);
                                capture.Token.ThrowIfCancellationRequested();
                                session = replacement;
                                pointer.Clear();
                                direction = 1;
                                Message("已从当前画面重新开始");
                            }
                        }
                        else
                        {
                            using var snapshot = await Task.Run(session.Finish, token);
                            token.ThrowIfCancellationRequested();
                            if (include.IsChecked == true) pointer.Draw(snapshot);
                            snapshot.SetImmutable();
                            if (action == ScrollAction.Preview)
                            {
                                await SaveWindow.ShowScrollPreview(bar, snapshot, horizontal, token, archive,
                                    session.Position, horizontal ? region.Width : region.Height, capture.Token);
                                if (!capture.IsCancellationRequested) Message("已继续拼接");
                            }
                            else if (editor != null)
                            {
                                bool ok = await editor.RunScrollAction(action, bar, snapshot, horizontal, token, archive);
                                Message(reviewing
                                    ? !ok ? "已取消，仍可保存或完成" : action == ScrollAction.Ocr
                                        ? "识字已结束，可保存或完成" : ScrollActions.Message(action)
                                    : ok ? ScrollActions.Message(action) : "已取消，继续拼接");
                            }
                        }
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested)
                    {
                        Message("本次操作已取消，拼接结果已保留");
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException) { Message(ex.Message); }
                    finally
                    {
                        if (!closed && !bar.IsVisible && !token.IsCancellationRequested) bar.Show();
                        preview.IsEnabled = more.IsEnabled = true;
                        next.IsEnabled = !capture.IsCancellationRequested;
                        auto.IsEnabled = !capture.IsCancellationRequested && (!DesktopCapture.UsesPortal || cast?.CanScroll == true);
                    }
                    // Let the compositor remove the preview before reading the desktop again.
                    if (!capture.IsCancellationRequested) await Task.Delay(450, token);
                    continue;
                }
                var pulse = driver;
                if (manual && !take && pulse == null) { await Task.Delay(100, token); continue; }
                if (manual)
                {
                    take = false;
                    bar.Hide();
                    await Task.Delay(350, token);
                }
                try
                {
                    capture.Token.ThrowIfCancellationRequested();
                    if (pulse != null)
                    {
                        if (pulse != driver || previewRequested) continue;
                        try
                        {
                            await pulse.Step();
                            await Task.Delay(280, capture.Token);
                        }
                        catch (Exception ex) when (!token.IsCancellationRequested)
                        {
                            if (pulse == driver) StopAuto(ex is OperationCanceledException
                                ? "自动滚动超时，已停止。" : ex.Message);
                            continue;
                        }
                        if (token.IsCancellationRequested || previewRequested) continue;
                    }
                    bool cut = trim.IsChecked == true;
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(capture.Token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(90));
                    using var frame = await read(timeout.Token);
                    capture.Token.ThrowIfCancellationRequested();
                    if (frame == null)
                    {
                        if (pulse != null && pulse == driver && pulse.Observe(0) is string idle) StopAuto(idle);
                        if (manual) status.Text = "已取消，可重试";
                        continue;
                    }
                    int previous = session.Position;
                    int? delta = await Task.Run(() => session.Append(frame, cut), capture.Token);
                    capture.Token.ThrowIfCancellationRequested();
                    if (delta is int shift && include.IsChecked == true)
                    {
                        var bounds = OperatingSystem.IsMacOS() ? region : target;
                        pointer.Remember(bounds, session.Position, Math.Max(0, -previous - shift), frame, desktop.Width, area);
                    }
                    if (pulse != null && pulse == driver && pulse.Observe(delta) is string end) StopAuto(end);
                    else if (delta == null) Message("未对齐，请回滚重试");
                    else if (delta != 0 || manual) Message($"已拼接 {session.Length} px");
                    if (pulse == null && delta is int moved && moved != 0) direction = Math.Sign(moved);
                }
                catch (Exception) when (revoked.IsCancellationRequested && !token.IsCancellationRequested)
                {
                    KeepResult();
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    StopAuto("取帧超时，可重试");
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    if (cast != null) KeepResult(ex.Message);
                    else
                    {
                        StopAuto(ex.Message);
                        manual = true;
                        next.IsVisible = true;
                    }
                }
                finally
                {
                    if (!closed && !bar.IsVisible && !token.IsCancellationRequested) bar.Show();
                }
                if (!capture.IsCancellationRequested) await Task.Delay(220, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            driver?.Dispose();
            if (!closed) bar.Close();
        }
        if (!accepted && (session.Length <= (horizontal ? region.Width : region.Height) ||
            archive?.Wants(ArchiveTrigger.Long) != true)) return null;
        var result = session.Finish();
        if (include.IsChecked == true) pointer.Draw(result);
        if (!accepted)
        {
            using (result) archive?.Save(ArchiveTrigger.Long, result);
            return null;
        }
        return result;
    }

    private static async Task<SKBitmap?> GrabNext(PixelRect area, PixelRect target, PixelSize size,
        PixelRect region, WindowCast? cast, CancellationToken token)
    {
        if (!OperatingSystem.IsMacOS() && !DesktopCapture.UsesPortal && size == area.Size)
            return await DesktopCapture.Grab(target, false, token);
        using var frame = cast == null ? await DesktopCapture.Grab(area, false, token) : await cast.Read(false,token);
        if (frame == null) return null;
        using var crop = new SKBitmap();
        if (frame.Width != size.Width || frame.Height != size.Height ||
            !frame.ExtractSubset(crop, new SKRectI(region.X, region.Y, region.Right, region.Bottom)))
            throw new IOException("屏幕已变化，请重新选择。");
        return crop.Copy();
    }
}
