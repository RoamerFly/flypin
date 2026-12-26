using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using SkiaSharp;

namespace FlyPin.Desktop;

internal static class ScrollToolbar
{
    internal static PixelPoint? Placement(PixelRect area, PixelRect target, double scale, int toolbarWidth = 514)
    {
        int width = (int)Math.Ceiling(toolbarWidth * scale), height = (int)Math.Ceiling(60 * scale);
        int gap = (int)Math.Ceiling(12 * scale);
        int x = Math.Clamp(target.X, area.X, Math.Max(area.X, area.Right - width));
        int y = Math.Clamp(target.Y, area.Y, Math.Max(area.Y, area.Bottom - height));
        if (area.Bottom - target.Bottom >= height + gap) return new(x, target.Bottom + gap);
        if (target.Y - area.Y >= height + gap) return new(x, target.Y - height - gap);
        if (area.Right - target.Right >= width + gap) return new(target.Right + gap, y);
        if (target.X - area.X >= width + gap) return new(target.X - width - gap, y);
        return null;
    }

    internal static async Task<SKBitmap?> Run(ScrollSession session, PixelRect area, PixelRect region,
        PixelSize desktop, double scale, bool horizontal, WindowCast? cast = null)
    {
        var target = new PixelRect(area.X + region.X, area.Y + region.Y, region.Width, region.Height);
        var position = Placement(area, target, scale);
        bool manual = cast == null && (DesktopCapture.UsesPortal || !position.HasValue || desktop != area.Size);
        var status = new TextBlock {
            Text = cast != null ? "正在共享窗口 · 请慢滚" : horizontal ? "向左或向右缓慢滚动" : "向上或向下缓慢滚动",
            Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        var trim = new CheckBox { Width = 96, Content = "回滚裁切", Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center };
        using var pointer = new ScrollPointer(horizontal);
        var include = new CheckBox { Width = 68, Content = "指针", IsVisible = !DesktopCapture.UsesPortal,
            Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center };
        include.IsCheckedChanged += (_, _) => pointer.Clear();
        var done = new Button { Width = 66, Content = "完成", Classes = { "accent" } };
        var cancel = new Button { Width = 66, Content = "取消" };
        var next = new Button { Width = 76, Content = "下一帧", IsVisible = manual };
        var controls = new StackPanel {
            Orientation = Orientation.Horizontal, Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center, Children = { include, trim, next, cancel, done }
        };
        var grid = new Grid { ColumnDefinitions = new("*,Auto"), Margin = new Thickness(12, 0) };
        Grid.SetColumn(controls, 1);
        grid.Children.Add(status);
        grid.Children.Add(controls);
        var bar = new Window {
            Title = "FlyPin 滚动截图", Width = 514, Height = 60, CanResize = false,
            WindowDecorations = WindowDecorations.None, Topmost = true, ShowActivated = false,
            Background = Brush.Parse("#173E3B"), Content = grid,
            Position = position ?? area.Position
        };
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cast?.Revoked ?? default);
        bool accepted = false, take = false, closed = false;
        void Complete() { accepted = true; stop.Cancel(); }
        done.Click += (_, _) => Complete();
        cancel.Click += (_, _) => stop.Cancel();
        next.Click += (_, _) => take = true;
        bar.Closed += (_, _) => { closed = true; stop.Cancel(); };
        bar.KeyDown += (_, e) => {
            if (e.Key == Key.Escape) stop.Cancel();
            if (e.Key == Key.Enter && !manual) Complete();
        };
        var token = stop.Token;
        try
        {
            bar.Show();
            if (manual) status.Text = "滚动后点下一帧";
            await Task.Delay(450, token);
            while (!token.IsCancellationRequested)
            {
                if (manual && !take) { await Task.Delay(100, token); continue; }
                if (manual)
                {
                    take = false;
                    bar.Hide();
                    await Task.Delay(350, token);
                }
                try
                {
                    bool cut = trim.IsChecked == true;
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(90));
                    using var frame = await GrabNext(area, target, desktop, region, cast, timeout.Token);
                    if (frame == null) { if (manual) status.Text = "已取消，可重试"; continue; }
                    int previous = session.Position;
                    int? delta = await Task.Run(() => session.Append(frame, cut), token);
                    if (delta is int shift && include.IsChecked == true)
                    {
                        var bounds = OperatingSystem.IsMacOS() ? region : target;
                        pointer.Remember(bounds, session.Position, Math.Max(0, -previous - shift), frame, desktop.Width, area);
                    }
                    if (delta == null) status.Text = "未对齐，请回滚重试";
                    else if (delta != 0 || manual) status.Text = $"已拼接 {session.Length} px";
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    status.Text = "取帧超时，可重试";
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    if (cast != null) throw;
                    status.Text = ex.Message;
                    ToolTip.SetTip(status, ex.Message);
                    manual = true;
                    next.IsVisible = true;
                }
                finally
                {
                    if (!closed && !bar.IsVisible && !token.IsCancellationRequested) bar.Show();
                }
                await Task.Delay(220, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { if (!closed) bar.Close(); }
        if (cast?.Revoked.IsCancellationRequested == true) throw new IOException("窗口共享已结束，原图已保留。");
        if (!accepted) return null;
        var result = session.Finish();
        if (include.IsChecked == true) pointer.Draw(result);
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
