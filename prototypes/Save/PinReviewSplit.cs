using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using SkiaSharp;

namespace FlyPin.Desktop;

// The split view occupies the workbench preview slot and never changes the
// editable source. Only the explicit comparison copy includes the orange diff.
internal sealed class PinReviewSplit(Bitmap before, Bitmap after) : Control, IDisposable
{
    internal double Fraction = .5;
    internal event Action<double>? Dragged;
    private Rect Fit()
    {
        var size = before.PixelSize;
        double factor = Math.Min(Bounds.Width / size.Width, Bounds.Height / size.Height);
        return new Rect(Bounds.Size).CenterRect(new Rect(0,0,size.Width * factor,size.Height * factor));
    }

    public override void Render(DrawingContext dc)
    {
        var fit = Fit();
        if (fit.Width <= 0 || fit.Height <= 0) return;
        double x = fit.X + Fraction * fit.Width;
        if (Fraction > 0)
            using (dc.PushClip(new Rect(fit.Left,fit.Top,x-fit.Left,fit.Height))) dc.DrawImage(before,fit);
        if (Fraction < 1)
            using (dc.PushClip(new Rect(x,fit.Top,Math.Max(0,fit.Right-x),fit.Height))) dc.DrawImage(after,fit);
        if (Fraction is > 0 and < 1)
            dc.DrawLine(new Pen(Brushes.Teal,2), new Point(x,fit.Top),new Point(x,fit.Bottom));
    }

    private void Drag(Point point)
    {
        var fit = Fit();
        if (fit.Width > 0) Dragged?.Invoke(Math.Clamp((point.X-fit.Left)/fit.Width,0,1));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        e.Pointer.Capture(this);
        Drag(e.GetPosition(this));
        e.Handled = true;
    }
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (e.Pointer.Captured == this) Drag(e.GetPosition(this));
    }
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (e.Pointer.Captured == this) e.Pointer.Capture(null);
    }
    public void Dispose() { before.Dispose(); after.Dispose(); }
}

public partial class SaveWindow
{
    private Grid? comparisonPanel;
    private PinReviewSplit? comparisonView;
    private SKBitmap? comparedSource;

    private void CloseComparison()
    {
        if (comparisonPanel == null) return;
        Preview.PropertyChanged -= CheckComparisonSource;
        PreviewArea.Children.Remove(comparisonPanel);
        Preview.IsVisible = true;
        comparisonPanel = null;
        comparisonView?.Dispose();
        comparisonView = null;
        comparedSource = null;
    }

    private void CheckComparisonSource(object? sender, AvaloniaPropertyChangedEventArgs args)
    {
        if (args.Property == Image.SourceProperty && source != comparedSource) CloseComparison();
    }

    private async Task ShowComparison(byte[] before, byte[] after, PinMark[] marks, CancellationToken stop)
    {
        var previous = source;
        var (tinted,count) = await Task.Run(() =>
        {
            var diff = new ReviewDiff(before,after,marks,repeatedAt,stop);
            var regions = diff.Regions([],stop);
            return (diff.Highlight(regions),regions.Length);
        },stop);
        stop.ThrowIfCancellationRequested();
        if (previous != source || closed || workbenchAfter != after) return;
        using var raw = SKBitmap.Decode(tinted) ?? throw new IOException("无法读取复拍图。");
        using var result = EditorInkRenderer.Render(raw,marks);
        CloseComparison();
        var left = CopyPreview(previous!);
        PinReviewSplit split;
        try { split = new PinReviewSplit(left, CopyPreview(result)); }
        catch { left.Dispose(); throw; }
        comparisonView = split;
        comparedSource = source;
        var slider = new Slider { Minimum = 0, Maximum = 100, Value = 50, SmallChange = 1, LargeChange = 10 };
        split.Dragged += value => slider.Value = value * 100;
        slider.ValueChanged += (_,_) => { split.Fraction = slider.Value / 100; split.InvalidateVisual(); };
        var bar = new Grid { ColumnDefinitions = new("Auto,*,Auto,Auto,Auto"), ColumnSpacing = 8, Margin = new(6,3) };
        Place(bar, ClassicText("基准"));
        Place(bar,slider,1);
        Place(bar,ClassicText("复拍"),2);
        var copy = Place(bar,ClassicButton("复制对照图", () => { }),3);
        copy.Click += async (_,_) =>
        {
            try
            {
                var item = new LegacyReview("",workbenchNote?.Text ?? "",true,baselineTime ?? DateTime.Now);
                byte[] sheet = LegacyReview.Compare(PinWindow.Flatten(before,marks),PinWindow.Flatten(tinted,marks),
                    $"前后对照 · {count} 处变化　{item.Note}");
                await PinWindow.PublishBitmap(this,sheet);
                Report("已复制对照图。");
            }
            catch (Exception error) { Report("无法复制对照图。" + error.Message); }
        };
        Place(bar,ClassicButton("返回原图", CloseComparison),4);
        var panel = new Grid { RowDefinitions = new("*,Auto") };
        panel.Bind(Panel.BackgroundProperty,panel.GetResourceObservable("FlyPinPanel"));
        Place(panel,split);
        Place(panel,bar,row:1);
        comparisonPanel = panel;
        Preview.IsVisible = false;
        PreviewArea.Children.Add(panel);
        Preview.PropertyChanged += CheckComparisonSource;
        Report(count == 0 ? "复拍完成，未检出显著差异。" : $"橙色标出 {count} 处变化，拖动滑杆对照。");
    }

    private async void ReopenComparison()
    {
        if (workbenchAfter == null || source == null) { Report("请先复拍。"); return; }
        try
        {
            var (seed,marks) = await BuildWorkbenchSeed(workbenchNote?.Text ?? "");
            if (workbenchAfter != null) await ShowComparison(seed.Baseline,workbenchAfter,marks,CancellationToken.None);
        }
        catch (Exception error) { if (!closed) Report("无法打开对照。" + error.Message); }
    }
}
