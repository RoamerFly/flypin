using Avalonia;
using Avalonia.Input;
using Avalonia.Media;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // Store zoom in physical display pixels per output pixel. Transforms change
    // only the preview, never the export, selection geometry or retained image.
    private double? previewZoom;
    private Vector previewPan;
    private readonly MatrixTransform previewTransform = new();

    private void ConfigurePreviewZoom()
    {
        Preview.RenderTransformOrigin = RelativePoint.Center;
        Preview.RenderTransform = previewTransform;
        PreviewArea.SizeChanged += (_, _) => LayoutPreview();
        ScalingChanged += (_, _) => LayoutPreview();
        FitPreview.Click += (_, _) => ZoomPreview(null);
        ActualPixels.Click += (_, _) => ZoomPreview(1);
        ReduceZoom.Click += (_, _) => ChangePreviewZoom(-1);
        IncreaseZoom.Click += (_, _) => ChangePreviewZoom(1);
        PreviewArea.PointerWheelChanged += (_, e) =>
        {
            if (preview == null || CropLayer.IsVisible || e.Delta.Y == 0) return;
            ChangePreviewZoom(e.Delta.Y, e.GetPosition(PreviewArea));
            e.Handled = true;
        };
        IPointer? drag = null;
        Point start = default;
        Vector initial = default;
        PreviewArea.PointerPressed += (_, e) =>
        {
            if (preview == null || CropLayer.IsVisible ||
                !e.GetCurrentPoint(PreviewArea).Properties.IsLeftButtonPressed) return;
            if (e.ClickCount == 2) { ZoomPreview(null); e.Handled = true; return; }
            if (!previewZoom.HasValue) return;
            drag = e.Pointer;
            start = e.GetPosition(PreviewArea);
            initial = previewPan;
            drag.Capture(PreviewArea);
            e.Handled = true;
        };
        PreviewArea.PointerMoved += (_, e) =>
        {
            if (e.Pointer != drag || CropLayer.IsVisible) return;
            previewPan = initial + (e.GetPosition(PreviewArea) - start);
            LayoutPreview();
            e.Handled = true;
        };
        PreviewArea.PointerReleased += (_, e) =>
        {
            if (e.Pointer != drag) return;
            drag = null;
            e.Pointer.Capture(null);
            e.Handled = true;
        };
        PreviewArea.PointerCaptureLost += (_, _) => drag = null;
    }

    private double FitScale() => preview == null ? 0 : RenderScaling * Math.Min(
        PreviewArea.Bounds.Width / preview.PixelSize.Width, PreviewArea.Bounds.Height / preview.PixelSize.Height);

    private void ChangePreviewZoom(double steps, Point? anchor = null) =>
        ZoomPreview((previewZoom ?? FitScale()) * Math.Pow(1.2, Math.Clamp(steps, -4, 4)), anchor);

    private void ZoomPreview(double? scale, Point? anchor = null)
    {
        double fit = FitScale();
        if (fit <= 0 || CropLayer.IsVisible) return;
        if (anchor == null) previewPan = default;
        if (scale != null)
        {
            scale = Math.Clamp(scale.Value, Math.Min(.05, fit), Math.Max(8, fit));
            if (anchor is Point point)
            {
                var offset = point - new Point(PreviewArea.Bounds.Width / 2, PreviewArea.Bounds.Height / 2);
                previewPan = offset - (offset - previewPan) * (scale.Value / (previewZoom ?? fit));
            }
        }
        previewZoom = scale;
        LayoutPreview();
    }

    private void LayoutPreview()
    {
        double fit = FitScale();
        if (fit <= 0 || preview == null) return;
        double zoom = previewZoom ?? fit;
        double ratio = zoom / fit;
        double x = Math.Max(0, (preview.PixelSize.Width * zoom / RenderScaling - PreviewArea.Bounds.Width) / 2);
        double y = Math.Max(0, (preview.PixelSize.Height * zoom / RenderScaling - PreviewArea.Bounds.Height) / 2);
        previewPan = new Vector(Math.Clamp(previewPan.X, -x, x), Math.Clamp(previewPan.Y, -y, y));
        previewTransform.Matrix = Matrix.CreateScale(ratio, ratio) * Matrix.CreateTranslation(previewPan.X, previewPan.Y);
        PreviewPercent.Text = $"{zoom * 100:0.#}%";
        ReduceZoom.IsEnabled = zoom > Math.Min(.05, fit);
        IncreaseZoom.IsEnabled = zoom < Math.Max(8, fit);
    }
}
