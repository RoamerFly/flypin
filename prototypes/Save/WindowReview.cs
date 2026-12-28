using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using SkiaSharp;

namespace FlyPin.Desktop;

internal sealed record WindowRegion(PixelSize Initial, PixelRect Bounds, CaptureShape? Shape = null)
{
    internal PixelRect Map(PixelSize size)
    {
        static int Edge(int at, int from, int to) => (int)(((long)at * to + from / 2) / from);
        int x = Edge(Bounds.X, Initial.Width, size.Width);
        int y = Edge(Bounds.Y, Initial.Height, size.Height);
        int end = Edge(Bounds.Right, Initial.Width, size.Width);
        int bottom = Edge(Bounds.Bottom, Initial.Height, size.Height);
        if (x < 0 || y < 0 || end > size.Width || bottom > size.Height || x >= end || y >= bottom)
            throw new IOException("窗口缩放后选区不可用，请重新选择。");
        return new(x, y, end - x, bottom - y);
    }

    internal async Task<LegacyReview> Save(SKBitmap frame, ReviewSeed? seed, string home, CancellationToken cancel)
    {
        var size = new PixelSize(frame.Width, frame.Height);
        var area = Map(size);
        using var slice = new SKBitmap();
        if (!frame.ExtractSubset(slice, new SKRectI(area.X, area.Y, area.Right, area.Bottom)))
            throw new IOException("无法截取窗口选区。");
        var shot = new ReviewCapture(seed, null);
        shot.Capture(slice, new PixelRect(size), size, area, window: true, shape: Shape);
        return await shot.Save(home, cancel);
    }
}

internal static class WindowReview
{
    internal static async Task Run(Window owner, LegacyReview? source, string home, CancellationToken cancel)
    {
        using var choose = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        choose.CancelAfter(TimeSpan.FromSeconds(90));
        var seed = source == null ? null : await Task.Run(source.Seed, choose.Token);
        await using ILiveWindow? cast = DesktopCapture.UsesPortal
            ? await WindowCast.Open(choose.Token)
            : await LocalWindowCast.Open(owner, choose.Token, review: true);
        if (cast == null) return;
        using var session = CancellationTokenSource.CreateLinkedTokenSource(cancel, cast.Revoked);
        using var picker = CancellationTokenSource.CreateLinkedTokenSource(session.Token, choose.Token);
        WindowRegion region;
        LegacyReview record;
        using (var first = await cast.Read(true, picker.Token))
        {
            if (first == null) return;
            var (displays, index) = DesktopCapture.Displays(owner.Screens);
            CaptureShape? shape = null;
            var selection = await RegionPicker.Select(first, displays[index], revoked: picker.Token, picked: value => shape = value);
            if (selection is not PixelRect r) return;
            picker.Token.ThrowIfCancellationRequested();
            if (seed != null && r.Size != seed.Size)
                throw new IOException($"请选择与基准相同的 {seed.Size.Width} × {seed.Size.Height} px 区域。");
            region = new WindowRegion(new(first.Width, first.Height), r, shape);
            record = await Task.Run(() => region.Save(first, seed, home, picker.Token), picker.Token);
        }
        seed ??= await Task.Run(record.Seed, session.Token);
        session.Token.ThrowIfCancellationRequested();
        await Follow(owner, cast, region, seed, record, home, session);
    }

    private static async Task Follow(Window owner, ILiveWindow cast, WindowRegion region, ReviewSeed seed,
        LegacyReview record, string home, CancellationTokenSource session)
    {
        var token = session.Token;
        var panel = new Window { Title = "FlyPin · 正在跟随窗口", Width = 442, Height = 196,
            MinWidth = 400, MinHeight = 196, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var take = new Button { Content = "复拍并对照", IsEnabled = false };
        take.Classes.Add("accent");
        var stop = new Button { Content = "停止跟随" };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        panel.Content = new StackPanel { Margin = new Thickness(20), Spacing = 12, Children = {
            new TextBlock { Text = $"正在共享所选窗口 · 基准 {seed.Size.Width} × {seed.Size.Height} px", FontSize = 17 },
            new TextBlock { Text = "此共享模式跟随窗口，缩放时按基准尺寸还原。关闭此面板将停止共享。",
                TextWrapping = TextWrapping.Wrap },
            status, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10,
                HorizontalAlignment = HorizontalAlignment.Right, Children = { stop, take } }
        } };
        var next = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        take.Click += (_, _) => next.TrySetResult();
        stop.Click += (_, _) => panel.Close();
        panel.KeyDown += (_, e) => {
            if (e.Key == Key.Escape) { e.Handled = true; panel.Close(); }
        };
        panel.Closed += (_, _) => session.Cancel();
        var shown = panel.ShowDialog(owner);
        async Task Compare()
        {
            var diff = await Task.Run(() => record.Difference(token), token);
            token.ThrowIfCancellationRequested();
            var viewer = new ReviewViewer(record, diff);
            using var close = token.Register(() => Avalonia.Threading.Dispatcher.UIThread.Post(() => {
                if (viewer.IsVisible) viewer.Close();
            }));
            await viewer.ShowDialog(panel);
        }
        try
        {
            if (record.Retake) await Compare();
            status.Text = "已保存到本机历史。";
            while (!token.IsCancellationRequested)
            {
                take.IsEnabled = true;
                await next.Task.WaitAsync(token);
                next = new(TaskCreationOptions.RunContinuationsAsynchronously);
                take.IsEnabled = false;
                status.Text = "正在读取所选窗口…";
                using (var frame = await cast.Read(cast is LocalWindowCast, token))
                {
                    if (frame == null)
                    {
                        status.Text = "窗口尚未提供新画面，请更新内容后重试。";
                        continue;
                    }
                    record = await Task.Run(() => region.Save(frame, seed, home, token), token);
                }
                status.Text = "已保存复拍副本。";
                await Compare();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (panel.IsVisible) panel.Close();
            await shown;
        }
    }
}
