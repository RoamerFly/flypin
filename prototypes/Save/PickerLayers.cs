using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    internal sealed record HistoryPageInfo(PixelRect Bounds, ReviewAnchor? Anchor, bool Edited, string Note);
    private int depth;
    private string? layerWarning;

    // Re-render the authorized image and picker in source pixels. Never make a
    // second desktop/portal request or include letterboxing in the result.
    internal sealed class Layers(Action<Action?> register, ShortcutBinding? captureKey,
        Func<bool> registered, string? portalLabel = null,
        Func<PixelRect,PixelSize,DesktopCapture.LayerPointer?>? readPointer = null) : IDisposable
    {
        internal Layers(Action<Action?> register) : this(register, ShortcutBinding.Parse(ShortcutProfile.Defaults[0]), () => false) { }

        private readonly KeyGesture? local = Gesture(captureKey);
        internal string? Label { get; } = portalLabel ?? captureKey?.ToString();
        internal bool GloballyRegistered => registered();
        internal bool Matches(KeyEventArgs e) => local != null && e.Key == local.Key && e.KeyModifiers == local.KeyModifiers;

        private static KeyGesture? Gesture(ShortcutBinding? key)
        {
            if (key is not { } chord) return null;
            var name = chord.Key.Length == 1 && char.IsDigit(chord.Key[0]) ? "D" + chord.Key : chord.Key;
            if (!Enum.TryParse<Key>(name, true, out var value)) return null;
            var modifiers = KeyModifiers.None;
            if ((chord.Mods & 1) != 0) modifiers |= KeyModifiers.Alt;
            if ((chord.Mods & 2) != 0) modifiers |= KeyModifiers.Control;
            if ((chord.Mods & 4) != 0) modifiers |= KeyModifiers.Shift;
            if ((chord.Mods & 8) != 0) modifiers |= KeyModifiers.Meta;
            return new KeyGesture(value, modifiers);
        }

        private readonly Stack<(RegionPicker Parent, RenderTargetBitmap Snapshot)> stack = new();
        internal SKBitmap? Selected { get; private set; }
        internal HistoryPageInfo? HistoryPage { get; private set; }
        internal void SelectHistory(SKBitmap frame, HistoryPageInfo page)
        {
            Selected = frame;
            HistoryPage = page;
        }
        internal void Register(Action? command) => register(command);

        internal void Push(RegionPicker parent,Action<PixelRect> accept,Action<RegionPicker> display)
        {
            if (!parent.FinishText(true) || parent.ink?.Active == true) return;
            var canvas = parent.Browsing ? parent.browser!.Root : parent;
            var size = canvas.selectionSize;
            var area = canvas.ContentRect();
            if (area.Width <= 0 || area.Height <= 0) return;
            if (stack.Count >= 8 || (stack.Count+1L)*size.Width*size.Height*4 > 512L*1024*1024)
            {
                parent.layerWarning = "已达到截图层数或内存上限";
                parent.InvalidateVisual();
                return;
            }
            parent.layerWarning = null;
            RenderTargetBitmap? surface = null;
            try
            {
                // Like 1.0.1 CreateSelector, freeze the pointer before rendering
                // the parent, including when the pointer is over its toolbar.
                using var pointer = parent.guides.NestedCaptureCursor && canvas.physicalBounds is PixelRect desktop
                    ? readPointer == null && DesktopCapture.UsesPortal
                        ? parent.WaylandLayerPointer(area,size)
                        : (readPointer ?? DesktopCapture.ReadLayerPointer)(desktop,size)
                    : null;
                surface = new RenderTargetBitmap(size,new Vector(96,96));
                using (var dc = surface.CreateDrawingContext())
                using (dc.PushTransform(Matrix.CreateTranslation(-area.X,-area.Y) *
                    Matrix.CreateScale(size.Width/area.Width,size.Height/area.Height)))
                {
                    // SnapshotLayer included the visible selection controls,
                    // guides, magnifier and hover caption, not just final ink.
                    var previous = parent.virtualFrom;
                    try
                    {
                        if (!parent.guides.NestedCaptureCursor) parent.virtualFrom = null;
                        parent.DrawPicker(dc, false);
                    }
                    finally { parent.virtualFrom = previous; }
                    // Nested captures should be able to document the visible controls, too.
                    if (parent.Child is { IsVisible: true } bar && bar.Bounds.Width > 0 && bar.Bounds.Height > 0)
                    {
                        var scale = new Vector(size.Width/area.Width,size.Height/area.Height);
                        var pixels = new PixelSize((int)Math.Ceiling(bar.Bounds.Width*scale.X),
                            (int)Math.Ceiling(bar.Bounds.Height*scale.Y));
                        using var controls = new RenderTargetBitmap(pixels,scale*96);
                        controls.Render(bar);
                        dc.DrawImage(controls,bar.Bounds);
                    }
                }
                pointer?.Paint(surface);
                var child = new RegionPicker(surface,accept) { Focusable = true, depth = stack.Count+1, picked = parent.picked };
                parent.FinishSelectionDrag(adjust: true);
                parent.ReleasePreview();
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
