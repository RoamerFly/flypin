using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    private int depth;
    private string? layerWarning;

    // Re-render the authorized image and picker in source pixels. Never make a
    // second desktop/portal request or include letterboxing in the result.
    internal sealed class Layers(Action<Action?> register) : IDisposable
    {
        private readonly Stack<(RegionPicker Parent, RenderTargetBitmap Snapshot)> stack = new();
        internal SKBitmap? Selected { get; private set; }
        internal void Register(Action? command) => register(command);

        internal void Push(RegionPicker parent,Action<PixelRect> accept,Action<RegionPicker> display)
        {
            var size = parent.selectionSize;
            var area = parent.ContentRect();
            if (area.Width <= 0 || area.Height <= 0) return;
            if (stack.Count >= 8 || (stack.Count+1L)*size.Width*size.Height*4 > 512L*1024*1024 ||
                parent.anchor != null || parent.moving != null)
            {
                parent.layerWarning = parent.anchor != null || parent.moving != null ?
                    "请先结束拖动" : "已达到截图层数或内存上限";
                parent.InvalidateVisual();
                return;
            }
            parent.layerWarning = null;
            RenderTargetBitmap? surface = null;
            try
            {
                surface = new RenderTargetBitmap(size,new Vector(96,96));
                using (var dc = surface.CreateDrawingContext())
                using (dc.PushTransform(Matrix.CreateTranslation(-area.X,-area.Y) *
                    Matrix.CreateScale(size.Width/area.Width,size.Height/area.Height)))
                {
                    parent.DrawPicker(dc, true);
                    if (parent.guides.NestedCaptureCursor && parent.hasPointer && area.Contains(parent.cursor))
                        DrawCrosshair(dc, parent.cursor);
                }
                var child = new RegionPicker(surface,accept) { Focusable = true, depth = stack.Count+1 };
                stack.Push((parent,surface));
                surface = null;
                display(child);
            }
            catch (Exception error)
            {
                surface?.Dispose();
                parent.layerWarning = "再次截图失败。" + error.Message;
                parent.InvalidateVisual();
            }
        }

        // The selector uses a cross cursor. Reproduce its hotspot without
        // querying the desktop or drawing selection guides into the image.
        private static void DrawCrosshair(DrawingContext drawing, Point point)
        {
            void Stroke(Pen pen)
            {
                drawing.DrawLine(pen, point.WithX(point.X - 10), point.WithX(point.X - 2));
                drawing.DrawLine(pen, point.WithX(point.X + 2), point.WithX(point.X + 10));
                drawing.DrawLine(pen, point.WithY(point.Y - 10), point.WithY(point.Y - 2));
                drawing.DrawLine(pen, point.WithY(point.Y + 2), point.WithY(point.Y + 10));
            }
            Stroke(new Pen(Brushes.Black, 3));
            Stroke(new Pen(Brushes.White, 1));
        }

        internal void Pop(Action<RegionPicker> display)
        {
            var (parent,surface) = stack.Pop();
            display(parent);
            surface.Dispose();
        }

        internal void AcceptLayer()
        {
            var surface = stack.Peek().Snapshot;
            var size = surface.PixelSize;
            Selected = new SKBitmap(size.Width,size.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
            using var buffer = new LockedFramebuffer(Selected.GetPixels(),size,Selected.RowBytes,
                new Vector(96,96),PixelFormat.Bgra8888,AlphaFormat.Premul,()=>{});
            surface.CopyPixels(buffer);
            while (stack.TryPop(out var layer)) layer.Snapshot.Dispose();
        }

        public void Dispose()
        {
            Register(null);
            while (stack.TryPop(out var layer)) layer.Snapshot.Dispose();
            Selected?.Dispose();
        }
    }
}
