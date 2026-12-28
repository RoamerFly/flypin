using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private SaveCropOverlay? saveCrop;
    // Unlike the workbench, 1.0.1 measures zoom relative to the current
    // fitted image. Keep the ratio across window and screen scale changes.
    private double classicZoomRatio = 1;

    private void FitClassicPreview()
    {
        classicZoomRatio = 1;
        previewZoom = null;
        previewPan = default;
        LayoutPreview();
        saveCrop?.InvalidateVisual();
    }

    private void ZoomClassicPreview(double steps)
    {
        if (steps == 0 || !double.IsFinite(steps) || FitScale() <= 0) return;
        // A high resolution wheel can send fractions or several ticks per
        // event. The classic preview uses the direction once per event.
        double ratio = previewZoom.HasValue ? classicZoomRatio : 1;
        classicZoomRatio = Math.Clamp(ratio * (steps > 0 ? 1.2 : 1 / 1.2), .25, 8);
        ApplyClassicZoom();
    }

    private void ApplyClassicZoom()
    {
        var fit = FitScale();
        if (fit <= 0) return;
        previewZoom = fit * classicZoomRatio;
        LayoutPreview();
        saveCrop?.InvalidateVisual();
    }

    private void ToggleClassicCrop()
    {
        if (saveCrop != null) { ApplyClassicCropOrCancel(); return; }
        if (loadingImage || savingImage || source == null || preview == null || encoded == null)
        {
            Report("请等预览完成后再裁剪。");
            return;
        }
        CaptureSaveOriginal();
        saveCrop = new SaveCropOverlay(this);
        CropLayer.Children.Add(saveCrop);
        CropLayer.IsVisible = true;
        Crop.Content = "应用裁剪";
        Save.IsEnabled = false;
        Info.Text = "拖动选择要保留的区域，再点击应用裁剪。";
        saveCrop.Focus();
    }

    private void ApplyClassicCropOrCancel()
    {
        if (saveCrop is { Selection.Width: > 0, Selection.Height: > 0 } overlay)
            ApplyCrop(overlay.Selection);
        else CancelCrop();
    }

    // The crop rectangle is always expressed in oriented source pixels, never
    // encoded dimensions. Panning and preview zoom only change the projection.
    private sealed class SaveCropOverlay : Control
    {
        private readonly SaveWindow window;
        private PixelPoint? start;
        private IPointer? activePointer;
        private PixelRect previous;
        internal PixelRect Selection { get; private set; }

        internal SaveCropOverlay(SaveWindow owner)
        {
            window = owner;
            Focusable = true;
            ClipToBounds = true;
            Cursor = new Cursor(StandardCursorType.Cross);
            Avalonia.Automation.AutomationProperties.SetName(this,"裁剪选区");
            // Release before the grid removes this control. On detachment
            // Avalonia can otherwise transfer capture to the parent visual.
            window.CropLayer.PropertyChanged += CropVisibilityChanged;
            DetachedFromVisualTree += (_,_) =>
            {
                window.CropLayer.PropertyChanged -= CropVisibilityChanged;
                ReleaseDrag();
            };
        }

        private void CropVisibilityChanged(object? sender,AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property==IsVisibleProperty && !window.CropLayer.IsVisible) ReleaseDrag();
        }

        private void ReleaseDrag()
        {
            var pointer=activePointer;
            activePointer=null;
            start=null;
            if (pointer?.Captured==this) pointer.Capture(null);
        }

        private PixelSize SourceSize => new(window.OriginalWidth,window.OriginalHeight);
        private Rect Displayed()
        {
            if (window.preview is not { } preview) return default;
            // Map the arranged Uniform image, not the size its parent offered.
            // Fractional DPI can round the two controls differently. TranslatePoint
            // also accounts for the actual zoom transform and pan offset.
            var image=window.Preview;
            var bounds=new Rect(image.Bounds.Size);
            if (bounds.Width<=0 || bounds.Height<=0) return default;
            double scale=Math.Min(bounds.Width/preview.Size.Width,bounds.Height/preview.Size.Height);
            var content=bounds.CenterRect(new Rect(new Size(preview.Size.Width*scale,preview.Size.Height*scale)));
            if (image.TranslatePoint(content.TopLeft,this) is not Point first ||
                image.TranslatePoint(content.BottomRight,this) is not Point last) return default;
            return new Rect(first,last);
        }

        private PixelPoint Pixel(Point p)
        {
            var rect = Displayed();
            if (rect.Width <= 0 || rect.Height <= 0) return default;
            var size = SourceSize;
            static int Index(double delta,double span,int count)
            {
                // Keep the 1.0.1 floor rule for fractional positions. A point
                // exactly on a transformed edge may round-trip as n - 1 ulp.
                double value=Math.Clamp(delta*count/span,0,count);
                double edge=Math.Round(value);
                return (int)(Math.Abs(edge-value)<1e-7 ? edge : value);
            }
            return new PixelPoint(Index(p.X-rect.Left,rect.Width,size.Width),
                Index(p.Y-rect.Top,rect.Height,size.Height));
        }

        internal void Select(PixelPoint first, PixelPoint last)
        {
            Selection = new PixelRect(Math.Min(first.X,last.X),Math.Min(first.Y,last.Y),
                Math.Abs(last.X-first.X),Math.Abs(last.Y-first.Y)).Intersect(new PixelRect(SourceSize));
            InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            var area = Displayed();
            context.FillRectangle(Brushes.Transparent,new Rect(Bounds.Size));
            if (Selection.Width <= 0 || Selection.Height <= 0) return;
            var sx = area.Width/SourceSize.Width;
            var sy = area.Height/SourceSize.Height;
            var region = new Rect(area.X+Selection.X*sx,area.Y+Selection.Y*sy,Selection.Width*sx,Selection.Height*sy);
            var edge = ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark ? "#7CEEC0" : "#14684F";
            context.DrawRectangle(null,new Pen(Brush.Parse(edge),2),region);
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            if (activePointer!=null || e.GetCurrentPoint(this).Properties.PointerUpdateKind!=PointerUpdateKind.LeftButtonPressed) return;
            Focus();
            start = Pixel(e.GetPosition(this));
            previous=Selection;
            activePointer=e.Pointer;
            e.Pointer.Capture(this);
            e.Handled = true;
            InvalidateVisual();
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            if (activePointer==e.Pointer && start is PixelPoint first) Select(first,Pixel(e.GetPosition(this)));
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            if (activePointer!=e.Pointer || start is not PixelPoint first || e.InitialPressMouseButton != MouseButton.Left) return;
            var last=Pixel(e.GetPosition(this));
            if (last!=first) Select(first,last);
            start = null;
            activePointer=null;
            e.Pointer.Capture(null);
            e.Handled = true;
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            if (e.Pointer==activePointer)
            {
                start=null;
                activePointer=null;
                Selection=previous;
                InvalidateVisual();
            }
            base.OnPointerCaptureLost(e);
        }

        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            window.ZoomClassicPreview(e.Delta.Y);
            e.Handled = true;
        }
    }
}
