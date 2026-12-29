using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace FlyPin.Desktop;

// The split view occupies the workbench preview slot and never changes the
// editable source. Only the explicit comparison copy includes the orange diff.
internal sealed class PinReviewSplit(Bitmap before, Bitmap after, byte[] highlighted) : Control, IDisposable
{
    internal double Fraction = .5;
    internal event Action<double>? Dragged;
    private SKBitmap? draftSource;
    private WriteableBitmap? draft;
    internal bool Previewing => draft != null;
    private int DividerPixel => before.PixelSize.Width * (int)Math.Round(100*Fraction) / 100;

    // Workbench.cs Canvas.DrawMarkPreview draws both complete images and
    // clips at the divider. Magnifiers and mosaics must sample their own
    // source, never the other side. Keep only one composite display buffer
    // during a drag and decode the highlighted frame at most once.
    internal void ShowDraft(SKBitmap original, PinMark[] marks)
    {
        var size = before.PixelSize;
        int divider = DividerPixel;
        draft ??= new WriteableBitmap(size,new Vector(96,96),PixelFormat.Bgra8888,AlphaFormat.Premul);
        using (var output = draft.Lock())
        {
            void DrawPart(SKBitmap source,int start,int width)
            {
                using var painted = RegionPicker.RenderSelection(source,marks);
                using var pixels = painted.PeekPixels();
                var part = new SKImageInfo(width,size.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
                if (pixels == null || !pixels.ReadPixels(part,output.Address+4*start,output.RowBytes,start,0))
                    throw new IOException("无法生成对照标注预览。");
            }
            if (divider > 0) DrawPart(original,0,divider);
            if (divider < size.Width)
            {
                draftSource ??= SKBitmap.Decode(highlighted) ?? throw new IOException("无法读取复拍图。");
                DrawPart(draftSource,divider,size.Width-divider);
            }
        }
        InvalidateVisual();
    }

    internal void EndDraft()
    {
        if (draft == null) return;
        draftSource?.Dispose();
        draftSource = null;
        draft.Dispose();
        draft = null;
        InvalidateVisual();
    }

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
        double x = fit.X + DividerPixel*fit.Width/before.PixelSize.Width;
        if (draft != null) dc.DrawImage(draft,fit);
        else
        {
            if (Fraction > 0)
                using (dc.PushClip(new Rect(fit.Left,fit.Top,x-fit.Left,fit.Height))) dc.DrawImage(before,fit);
            if (Fraction < 1)
                using (dc.PushClip(new Rect(x,fit.Top,Math.Max(0,fit.Right-x),fit.Height))) dc.DrawImage(after,fit);
        }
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
    public void Dispose() { EndDraft(); before.Dispose(); after.Dispose(); }
}

public partial class SaveWindow
{
    private Grid? comparisonPanel;
    private PinReviewSplit? comparisonView;
    private SKBitmap? comparedSource;

    // Aurora.cs SplitBar: a 4 px track beginning 64 px from each edge,
    // a 14 px white thumb, immediate seeking and integer percentage steps.
    private sealed class DividerTrack(Slider owner) : Control
    {
        public override void Render(DrawingContext dc)
        {
            double y=Bounds.Height/2, right=Math.Max(11,Bounds.Width-10);
            double x=10+Math.Truncate((right-10)*owner.Value/100);
            dc.DrawLine(new Pen(Brush.Parse("#3C6360"),4),new(10,y),new(right,y));
            dc.DrawLine(new Pen(owner.Foreground,4),new(10,y),new(x,y));
            dc.DrawEllipse(Brushes.White,null,new Point(x,y),7,7);
        }
    }

    private static void StyleDivider(Slider slider)
    {
        var track = new DividerTrack(slider) { IsHitTestVisible=false };
        slider.Cursor = new Cursor(StandardCursorType.Hand);
        slider.Bind(Slider.ForegroundProperty,slider.GetResourceObservable("FlyPinMint"));
        slider.Template = new Avalonia.Controls.Templates.FuncControlTemplate<Slider>((_,_) =>
            new Grid { Background=Brushes.Transparent, Children={track} });
        slider.ValueChanged += (_,_)=>track.InvalidateVisual();
        slider.ActualThemeVariantChanged += (_,_)=>track.InvalidateVisual();
        void Seek(Point p) => slider.Value=Math.Clamp(Math.Truncate((p.X-10)*100/Math.Max(1,slider.Bounds.Width-20)),0,100);
        slider.AddHandler(PointerPressedEvent,(_,e) =>
        {
            if (!e.GetCurrentPoint(slider).Properties.IsLeftButtonPressed) return;
            slider.Focus();
            e.Pointer.Capture(slider);
            Seek(e.GetPosition(slider));
            e.Handled=true;
        },Avalonia.Interactivity.RoutingStrategies.Tunnel);
        slider.AddHandler(PointerMovedEvent,(_,e) =>
        {
            if (e.Pointer.Captured!=slider) return;
            Seek(e.GetPosition(slider));
            e.Handled=true;
        },Avalonia.Interactivity.RoutingStrategies.Tunnel);
        slider.AddHandler(PointerReleasedEvent,(_,e) =>
        {
            if (e.Pointer.Captured!=slider) return;
            e.Pointer.Capture(null);
            e.Handled=true;
        },Avalonia.Interactivity.RoutingStrategies.Tunnel);
        slider.AddHandler(KeyDownEvent,(_,e) =>
        {
            if (e.Key is not (Key.Left or Key.Right)) return;
            slider.Value=Math.Clamp(slider.Value+(e.Key==Key.Left ? -1 : 1),0,100);
            e.Handled=true;
        },Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    private void CloseComparison()
    {
        if (comparisonPanel == null) return;
        Preview.PropertyChanged -= CheckComparisonSource;
        workbenchBody.Children.Remove(comparisonPanel);
        if (comparisonView != null) PreviewArea.Children.Remove(comparisonView);
        Preview.IsVisible = true;
        comparisonPanel = null;
        comparisonView?.Dispose();
        comparisonView = null;
        comparedSource = null;
        if (!closed) RefreshWorkbenchLayout();
    }

    private void CheckComparisonSource(object? sender, AvaloniaPropertyChangedEventArgs args)
    {
        if (args.Property == Image.SourceProperty && source != comparedSource && !editingInk) CloseComparison();
    }

    private async Task ShowComparison(byte[] before, byte[] after, PinMark[] marks, CancellationToken stop,
        bool refresh = false, bool reportExclusions = false)
    {
        var previous = source;
        var current = comparisonView;
        var repeated = repeatedAt;
        var (tinted,count) = await Task.Run(() =>
        {
            var diff = new ReviewDiff(before,after,marks,repeated,stop);
            var regions = diff.Regions([],stop);
            return (diff.Highlight(regions),regions.Length);
        },stop);
        stop.ThrowIfCancellationRequested();
        if (previous != source || closed || workbenchAfter != after || (refresh && comparisonView != current)) return;
        using var raw = SKBitmap.Decode(tinted) ?? throw new IOException("无法读取复拍图。");
        using var result = EditorInkRenderer.Render(raw,marks);
        var left = CopyPreview(previous!);
        PinReviewSplit split;
        try { split = new PinReviewSplit(left, CopyPreview(result),tinted); }
        catch { left.Dispose(); throw; }
        // Edits re-render both sides while retaining the chosen divider.
        // Replacing a document, on the other hand, always starts at 50%.
        if (refresh && current != null) split.Fraction = current.Fraction;
        split.RenderTransform = previewTransform;
        split.RenderTransformOrigin = Preview.RenderTransformOrigin;
        split.IsHitTestVisible = !boardToolChosen;
        CloseComparison();
        comparisonView = split;
        comparedSource = source;
        var slider = new Slider { Minimum = 0, Maximum = 100, Value = split.Fraction * 100, SmallChange = 1,
            LargeChange = 10, TickFrequency = 1, IsSnapToTickEnabled = true };
        Avalonia.Automation.AutomationProperties.SetName(slider,"前后对照分界");
        StyleDivider(slider);
        split.Dragged += value => slider.Value = Math.Round(value * 100);
        slider.ValueChanged += (_,_) =>
        {
            split.Fraction = slider.Value / 100;
            if (split.Previewing && split == comparisonView) DrawGesture();
            else split.InvalidateVisual();
        };
        var bar = new Grid { ColumnDefinitions = new("54,*,54") };
        Place(bar,WorkbenchLabel("基准",12,"FlyPinLight")).Margin = new(12,0,0,0);
        Place(bar,slider,1);
        Place(bar,WorkbenchLabel("复拍",12,"FlyPinLight"),2).Margin = new(7,0,0,0);
        var copy = new MenuItem { Header = "复制对照图" };
        copy.Click += async (_,_) =>
        {
            try
            {
                byte[] sheet = LegacyReview.Compare(PinWindow.Flatten(before,marks),PinWindow.Flatten(tinted,marks),
                    $"前后对照 · {count} 处变化　{workbenchNote?.Text}");
                await PinWindow.PublishBitmap(this,sheet);
                Report("已复制对照图。");
            }
            catch (Exception error) { Report("无法复制对照图。" + error.Message); }
        };
        bar.ContextMenu = new ContextMenu { Items = { copy, WorkbenchItem("返回原图", CloseComparison) } };
        comparisonPanel = Place(workbenchBody,new Grid { Children = { bar } },row:2);
        Preview.IsVisible = false;
        PreviewArea.Children.Insert(PreviewArea.Children.IndexOf(Preview)+1,split);
        Preview.PropertyChanged += CheckComparisonSource;
        RefreshWorkbenchLayout();
        if (!refresh) Report(count == 0 ? "复拍完成，未检出显著差异。" : "橙色标出变化。拖动滑杆对照，或复制图文反馈。");
        else if (reportExclusions) Report(count == 0 ? "未检出显著差异。" : $"复拍图有 {count} 处变化。");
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
