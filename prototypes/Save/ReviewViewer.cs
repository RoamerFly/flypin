using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace FlyPin.Desktop;

internal sealed class ReviewViewer : Window
{
    private readonly LegacyReview record;
    private readonly ReviewDiff diff;
    private readonly byte[] before;
    private byte[]? maskedBefore;
    private byte[]? after;
    private readonly SplitImage preview;
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button undo = new() { Content = "撤销忽略" };
    private readonly Button image = new() { Content = "复制对照图" };
    private readonly Button text = new() { Content = "复制文字" };
    private readonly CancellationTokenSource lifetime = new();
    private readonly List<PixelRect> masks = [];
    internal PixelRect[] Regions { get; private set; } = [];
    internal bool Ready => image.IsEnabled;

    internal ReviewViewer(LegacyReview record, ReviewDiff diff)
    {
        this.record = record;
        this.diff = diff;
        Title = "FlyPin · 复拍对照";
        Width = 950;
        Height = 620;
        MinWidth = 520;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        before = PinWindow.Flatten(diff.Before, diff.Marks);
        preview = new SplitImage(new Bitmap(new MemoryStream(before)), diff.Size);
        var slider = new Slider { Minimum = 0, Maximum = 100, Value = 50, SmallChange = 1, LargeChange = 10 };
        slider.ValueChanged += (_, _) => { preview.Position = slider.Value / 100; preview.InvalidateVisual(); };
        var bar = new Grid { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = 14 };
        foreach (Control c in new Control[] { new TextBlock { Text = "基准" }, slider, new TextBlock { Text = "复拍" } })
        {
            c.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
            Grid.SetColumn(c, bar.Children.Count);
            bar.Children.Add(c);
        }
        var actions = new WrapPanel { Children = { undo, image, text } };
        foreach (var button in actions.Children) button.Margin = new Thickness(0, 0, 8, 0);
        var grid = new Grid { RowDefinitions = new("Auto,*,Auto,Auto,Auto"), RowSpacing = 10, Margin = new Thickness(18) };
        foreach (var c in new Control[] { new TextBlock {
            Text = "滑动查看前后变化。在图上拖框可临时忽略该区域，关闭后不保留。", TextWrapping = TextWrapping.Wrap },
            preview, bar, status, actions })
        {
            Grid.SetRow(c, grid.Children.Count);
            grid.Children.Add(c);
        }
        Content = grid;
        preview.Ignore += async rect => await Ignore(rect);
        undo.Click += async (_, _) => { masks.RemoveAt(masks.Count - 1); await Update(); };
        image.Click += async (_, _) => {
            try { await PinWindow.PublishBitmap(this, Sheet()); status.Text = "已复制带标注的对照图。"; }
            catch (Exception ex) { status.Text = ex.Message; }
        };
        text.Click += async (_, _) => {
            try
            {
                await (Clipboard ?? throw new IOException("剪贴板不可用。")).SetTextAsync(Description);
                status.Text = "已复制对照说明。";
            }
            catch (Exception ex) { status.Text = ex.Message; }
        };
        image.IsEnabled = text.IsEnabled = undo.IsEnabled = preview.IsEnabled = false;
        Opened += async (_, _) => await Update();
        Closed += (_, _) => { lifetime.Cancel(); preview.Dispose(); };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
    }

    internal string Description => record.Description(diff, Regions.Length);
    internal byte[] Sheet() => LegacyReview.Compare(maskedBefore ?? before, after!, Description);

    internal async Task Ignore(PixelRect rect)
    {
        if (!Ready || rect.Width < 1 || rect.Height < 1) return;
        if (masks.Count >= 128) { status.Text = "临时忽略区域已达 128 个。"; return; }
        masks.Add(rect);
        await Update();
    }

    private async Task Update()
    {
        image.IsEnabled = text.IsEnabled = undo.IsEnabled = preview.IsEnabled = false;
        status.Text = "正在标出变化…";
        try
        {
            var cancel = lifetime.Token;
            var areas = await Task.Run(() => diff.Regions(masks, cancel), cancel);
            var tinted = await Task.Run(() => diff.Highlight(areas), cancel);
            cancel.ThrowIfCancellationRequested();
            var marks = diff.Marks.Concat(masks.Select(m => new PinMark(PinTool.Ignore, 0xff4682b4, 5,
                [new(m.X, m.Y), new(m.Right, m.Bottom)]))).ToArray();
            after = PinWindow.Flatten(tinted, marks);
            bool refreshFirst = maskedBefore != null || masks.Count != 0;
            maskedBefore = masks.Count == 0 ? null : PinWindow.Flatten(diff.Before, marks);
            if (refreshFirst) preview.SetBefore(new Bitmap(new MemoryStream(maskedBefore ?? before)));
            preview.SetAfter(new Bitmap(new MemoryStream(after)));
            Regions = areas;
            status.Text = Description.Split('\n')[0] + $"  ·  临时忽略 {masks.Count} 处";
            image.IsEnabled = text.IsEnabled = preview.IsEnabled = true;
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex) { status.Text = ex.Message; }
        finally { undo.IsEnabled = masks.Count > 0; }
    }

    private sealed class SplitImage(Bitmap first, PixelSize size) : Control, IDisposable
    {
        internal event Action<PixelRect>? Ignore;
        internal double Position = .5;
        private Bitmap? second;
        private Point? start;
        private Point end;
        private Rect Area => new Rect(Bounds.Size).CenterRect(new Rect(0, 0, size.Width * Ratio, size.Height * Ratio));
        internal void SetBefore(Bitmap value) { first.Dispose(); first = value; InvalidateVisual(); }
        private double Ratio => Math.Min(Bounds.Width / size.Width, Bounds.Height / size.Height);
        internal void SetAfter(Bitmap value) { second?.Dispose(); second = value; InvalidateVisual(); }
        public void Dispose() { first.Dispose(); second?.Dispose(); }

        public override void Render(DrawingContext ctx)
        {
            if (Ratio <= 0) return;
            var area = Area;
            ctx.FillRectangle(Brushes.Transparent, area);
            if (second == null) return;
            double split = area.X + Position * area.Width;
            using (ctx.PushClip(new Rect(area.X, area.Y, split - area.X, area.Height))) ctx.DrawImage(first, area);
            using (ctx.PushClip(new Rect(split, area.Y, Math.Max(0,area.Right - split), area.Height))) ctx.DrawImage(second, area);
            if (Position is > 0 and < 1)
                ctx.DrawLine(new Pen(Brushes.DodgerBlue, 2), new(split, area.Y), new(split, area.Bottom));
            if (start is Point p) ctx.DrawRectangle(null, new Pen(Brushes.DodgerBlue, 2), new Rect(p,end).Normalize());
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            var p = e.GetPosition(this);
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || !Area.Contains(p)) return;
            start = end = p;
            e.Pointer.Capture(this);
            e.Handled = true;
        }

        private Point Clamp(Point p) => new(Math.Clamp(p.X, Area.X, Area.Right), Math.Clamp(p.Y, Area.Y, Area.Bottom));

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            if (start == null) return;
            end = Clamp(e.GetPosition(this));
            InvalidateVisual();
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            start = null;
            InvalidateVisual();
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            if (start is not Point p || Ratio <= 0) return;
            var r = new Rect(Clamp(p), Clamp(e.GetPosition(this))).Normalize();
            start = null;
            e.Pointer.Capture(null);
            InvalidateVisual();
            if (r.Width < 1 || r.Height < 1) return;
            int x = (int)((r.X - Area.X) / Ratio), y = (int)((r.Y - Area.Y) / Ratio);
            int right = Math.Min(size.Width, (int)Math.Ceiling((r.Right - Area.X) / Ratio));
            int bottom = Math.Min(size.Height, (int)Math.Ceiling((r.Bottom - Area.Y) / Ratio));
            Ignore?.Invoke(new PixelRect(x, y, right - x, bottom - y));
        }
    }
}
