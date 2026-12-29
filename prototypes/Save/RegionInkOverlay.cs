using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace FlyPin.Desktop;

// The overlay, handles and text entry live on the original frozen desktop.
// Only source-relative marks cross the picker boundary, never toolbar pixels.
internal sealed partial class RegionPicker
{
    private RegionInk? ink;
    private WriteableBitmap? inkPreview;
    private PinMark[]? renderedMarks;
    private PixelRect renderedRegion;
    private Grid? surface;
    private readonly Canvas textLayer = new();
    private TextBox? textEntry;
    private MarkPoint textPoint;
    private bool editingLabel;
    private bool toolbarHidden;
    private bool inkMode;
    private bool magnify;
    private PixelPoint origin;
    private bool Dark => ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark;
    private IBrush InkForeground => Brush.Parse(Dark ? "#EFFAF2" : "#152F2A");
    private IBrush InkAccent => Brush.Parse(Dark ? "#7CEEC0" : "#14684F");
    private IBrush BarBackground => Brush.Parse(Dark ? "#071D20" : "#F3F8F6");

    private void RefreshInk()
    {
        HighlightTools();
        InvalidateVisual();
    }

    // Preserve vector endpoints, even when the source rectangle crosses them.
    // Only raster-sampling operations must be bounded by the actual pixel buffer.
    private static PinMark[] ForDrawing(PinMark[] marks, PixelSize size)
    {
        // Pixelate clips its writes and clamps its samples itself. Keep
        // its original endpoints so a cropped grid does not slide around.
        if (!marks.Any(m => m.Tool == PinTool.Magnify && !m.Valid(size))) return marks;
        var output = new List<PinMark>(marks.Length);
        foreach (var mark in marks)
        {
            if (mark.Tool != PinTool.Magnify) { output.Add(mark); continue; }
            var points = Array.ConvertAll(mark.Points, p => new MarkPoint(
                Math.Clamp(p.X, 0, size.Width), Math.Clamp(p.Y, 0, size.Height)));
            if (points[0].X != points[^1].X && points[0].Y != points[^1].Y)
                output.Add(mark with { Points = points });
        }
        return output.ToArray();
    }

    internal static SKBitmap RenderSelection(SKBitmap captured, PinMark[] marks)
    {
        var result = EditorInkRenderer.Render(captured, []);
        try
        {
            var bounds = new PixelRect(0, 0, result.Width, result.Height);
            PinMark.Composite(result, bounds, ForDrawing(marks, bounds.Size));
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    private Grid Surface() => surface ??= new Grid { Children = { this, textLayer } };

    private void ReleasePreview()
    {
        inkPreview?.Dispose();
        inkPreview = null;
        renderedMarks = null;
    }

    private void ResetInk()
    {
        FinishText(false);
        ink = null;
        inkMode = false;
        toolbarHidden = false;
        ReleasePreview();
    }

    private MarkPoint InkPoint(PixelRect box)
    {
        var area = ContentRect();
        if (ink?.Erasing != null)
            return new((float)((cursor.X-area.X)*selectionSize.Width/area.Width),
                (float)((cursor.Y-area.Y)*selectionSize.Height/area.Height));
        if (ink?.Tool is PinTool.Box or PinTool.Ellipse or PinTool.Arrow or PinTool.Mosaic or PinTool.Cover)
        {
            var point = Pixel(cursor);
            return new(Math.Clamp(point.X, box.X, box.Right-1), Math.Clamp(point.Y, box.Y, box.Bottom-1));
        }
        return new((float)Math.Clamp((cursor.X - area.X) * selectionSize.Width / area.Width, box.X, box.Right),
            (float)Math.Clamp((cursor.Y - area.Y) * selectionSize.Height / area.Height, box.Y, box.Bottom));
    }

    private void UseTool(PinTool? tool, bool toggle = true)
    {
        if (!CanChooseAction || !FinishText(true)) return;
        ink ??= new RegionInk(selectionSize);
        inkMode = tool.HasValue && (!toggle || !inkMode || tool != ink.Tool);
        CancelInkGesture();
        ink.Tool = inkMode ? tool!.Value : PinTool.Select;
        RefreshInk();
        if (!passive) Focus();
    }

    // Canvas.ResetGesture in 1.0.1 clears a dragged selection and its
    // pointer capture together. The next Escape can then leave the tool.
    private bool CancelInkGesture()
    {
        if (ink == null || !ink.Cancel()) return false;
        if (ink.Selected >= 0) ink.SelectMark(-1);
        if (moving == null && draftPointer?.Captured == this) draftPointer.Capture(null);
        return true;
    }

    private void FinishInkLine()
    {
        // A one-node draft has no line to commit, but still ends.
        if (ink is { DrawingPath: true } && !ink.FinishPath()) ink.Cancel();
        RefreshInk();
    }

    private bool TryGrip(PointerPressedEventArgs e, PixelRect box, Rect bounds)
    {
        if (ink is { Active: true } ||
            !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || !bounds.Inflate(5).Contains(cursor)) return false;
        var (x,y) = HitGrip(cursor,bounds);
        if (x == 0 && y == 0) return false;
        moving = (Pixel(cursor), box, x, y);
        UpdateActionBar();
        e.Pointer.Capture(this);
        e.Handled = true;
        return true;
    }

    private bool BeginInk(PointerPressedEventArgs e, PixelRect box)
    {
        if (ink == null || !inkMode) return false;
        var p = InkPoint(box);
        if (ink.IsPathTool)
        {
            ink.AddNode(p);
            if (e.ClickCount >= 2) ink.FinishPath();
            else ink.PreviewNode(p);
        }
        else if (ink.Tool is PinTool.Text or PinTool.Watermark) StartText(p, null);
        else
        {
            var bounds = SelectionBounds(box);
            var mask = ink.Tool == PinTool.Erase ? shape?.Preview(bounds) : null;
            bool Inside(MarkPoint sample) => sample.X >= box.X && sample.X < box.Right &&
                sample.Y >= box.Y && sample.Y < box.Bottom &&
                (mask == null || mask.FillContains(new Point(bounds.X+(sample.X-box.X)*bounds.Width/box.Width,
                    bounds.Y+(sample.Y-box.Y)*bounds.Height/box.Height)));
            if (!ink.Begin(p, e.KeyModifiers.HasFlag(KeyModifiers.Alt), e.KeyModifiers.HasFlag(KeyModifiers.Shift),
                ink.Tool == PinTool.Select ? 1 : bounds.Width/box.Width, ink.Tool == PinTool.Erase ? Inside : null))
            {
                RefreshInk();
                e.Handled = true;
                return true;
            }
            if (e.ClickCount == 2 && ink.Selected >= 0 && ink.Marks[ink.Selected] is
                    { Tool: PinTool.Text or PinTool.Watermark, Label: { } label } mark)
            {
                ink.Cancel();
                StartText(mark.Points[0], label.Text);
            }
            else
            {
                draftPointer = e.Pointer;
                e.Pointer.Capture(this);
            }
        }
        e.Handled = true;
        InvalidateVisual();
        return true;
    }

    private const string PassiveTextHint = "全屏中可用鼠标标注，退出全屏后可输入文字。";

    private void StartText(MarkPoint point, string? previous)
    {
        if (ink == null || recalled is not PixelRect box) return;
        if (passive)
        {
            layerWarning = PassiveTextHint;
            InvalidateVisual();
            return;
        }
        editingLabel = previous != null;
        textPoint = point;
        var area = ContentRect();
        double sx = area.Width / selectionSize.Width, sy = area.Height / selectionSize.Height;
        double left = area.Left + point.X * sx, top = area.Top + point.Y * sy;
        var editor = textEntry = new TextBox {
            Text = previous ?? "", PlaceholderText = "输入文字，回车确认", MaxLength = 2048,
            FontSize = Math.Max(12, ink.TextSize * sy), Foreground = new SolidColorBrush(Color.FromUInt32(ink.Color)),
            MinWidth = 150, MaxWidth = Math.Max(150, Math.Min(Bounds.Width - 12, (box.Right-point.X) * sx + 16)),
            MaxHeight = Math.Max(40, Bounds.Height - 12), AcceptsReturn = true,
            Background = Brushes.White, Padding = new Thickness(4), BorderBrush = Brush.Parse("#14866B")
        };
        Canvas.SetLeft(editor, Math.Clamp(left-4, 0, Math.Max(0, Bounds.Width-editor.MaxWidth-6)));
        Canvas.SetTop(editor, Math.Clamp(top-4, 0, Math.Max(0, Bounds.Height-editor.FontSize*1.5-20)));
        textLayer.Children.Add(editor);
        editor.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape || e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
            {
                e.Handled = true;
                FinishText(e.Key != Key.Escape);
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        editor.Focus();
        editor.SelectAll();
    }

    private bool FinishText(bool apply)
    {
        if (textEntry is not { } editor) return true;
        string value = editor.Text ?? "";
        if (apply && ink != null && !string.IsNullOrWhiteSpace(value) &&
            !(editingLabel ? ink.Marks[ink.Selected].Label?.Text == value || ink.SetText(value) : ink.AddText(textPoint, value)))
        {
            layerWarning = "文字区域过大，请缩短内容或减小字号。";
            editor.Focus();
            InvalidateVisual();
            return false;
        }
        textEntry = null;
        textLayer.Children.Remove(editor);
        layerWarning = null;
        RefreshInk();
        if (!passive) Focus();
        return true;
    }

    private bool HandleInkKey(KeyEventArgs e)
    {
        if (e.Key==Key.Escape && moving!=null && inkMode)
        {
            inkMode=false;
            CancelInkGesture();
            if (ink!=null) ink.Tool=PinTool.Select;
            RefreshInk();
            return true;
        }
        if (!CanChooseAction) return false;
        if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.None)
        {
            toolbarHidden = !toolbarHidden;
            UpdateActionBar();
            return true;
        }
        if (ink == null) return false;
        if (e.Key == Key.Escape)
        {
            if (!CancelInkGesture())
            {
                if (!inkMode) return false;
                UseTool(null);
            }
        }
        else if (ink.DrawingPath && e.Key == Key.Enter) FinishInkLine();
        else if (ink.DrawingPath && (e.Key == Key.Back ||
                 e.Key == Key.Z && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)) ink.PopNode();
        else if (e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta && e.Key is Key.Z or Key.Y)
        {
            if (ink.Active) CancelInkGesture();
            if (e.Key == Key.Z) ink.Undo(); else ink.Redo();
        }
        else if (e.Key == Key.Z && (e.KeyModifiers & ~KeyModifiers.Shift) is KeyModifiers.Control or KeyModifiers.Meta)
        {
            if (ink.Active) CancelInkGesture();
            ink.Clear();
        }
        else if (ink.Active) return true;
        else if (e.KeyModifiers == KeyModifiers.None && e.Key is Key.Delete or Key.Back) ink.Delete();
        // Arrow keys adjust the capture bounds, even while a mark is selected.
        else return false;
        RefreshInk();
        return true;
    }

    // Reuse the framebuffer during a stroke. Sampling effects need the actual
    // crop, simple vectors can be rendered on transparent pixels.
    private Bitmap RenderInk(PixelRect box, PinMark[] marks)
    {
        if (inkPreview != null && renderedRegion == box && renderedMarks == marks) return inkPreview;
        var relative = ForDrawing(ink!.InRegion(box, ink.ShapeGuide == null), box.Size);
        if (inkPreview?.PixelSize != box.Size) ReleasePreview();
        inkPreview ??= new WriteableBitmap(box.Size, new Vector(96,96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var target = inkPreview.Lock();
        using var canvas = new SKBitmap();
        if (!canvas.InstallPixels(new SKImageInfo(box.Width, box.Height, SKColorType.Bgra8888, SKAlphaType.Premul),
                target.Address, target.RowBytes)) throw new IOException("无法创建标注预览。");
        if (marks.Any(m => m.Samples || m.Tool == PinTool.Spotlight))
        {
            if (image.Format == PixelFormat.Bgra8888 && image.AlphaFormat is AlphaFormat.Premul or AlphaFormat.Opaque)
                image.CopyPixels(box, target.Address, target.RowBytes * box.Height, target.RowBytes);
            else
            {
                using var pixels = new SKBitmap(image.PixelSize.Width, image.PixelSize.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
                using var source = new LockedFramebuffer(pixels.GetPixels(), image.PixelSize, pixels.RowBytes,
                    new Vector(96,96), PixelFormat.Bgra8888, AlphaFormat.Premul, () => {});
                image.CopyPixels(source);
                using var cg = new SKCanvas(canvas);
                cg.Clear();
                cg.DrawBitmap(pixels, -box.X, -box.Y);
            }
            if (shape != null)
            {
                using var masked = shape.Apply(canvas);
                using var cg = new SKCanvas(canvas);
                cg.Clear();
                cg.DrawBitmap(masked, 0, 0);
            }
        }
        else canvas.Erase(SKColors.Transparent);
        PinMark.Composite(canvas, new PixelRect(0, 0, box.Width, box.Height), relative);
        renderedRegion = box;
        renderedMarks = marks;
        return inkPreview;
    }

    private void DrawSelection(DrawingContext dc, PixelRect box, Rect bounds, Geometry outline, bool snapshot)
    {
        // A grip drag temporarily hides the canvas. Keep marks in screen pixels
        // and redraw the visible portion against the released selection.
        if (moving == null && ink?.Preview is { Length: > 0 } preview)
        {
            using var clip = dc.PushGeometryClip(outline);
            var guide = ink.ShapeGuide;
            var marks = guide == null ? preview : ink.Marks;
            if (marks.Length > 0) dc.DrawImage(RenderInk(box, marks), bounds);
            if (guide != null)
                RegionInk.DrawGuide(dc,guide,p=>new Point(bounds.X+(p.X-box.X)*bounds.Width/box.Width,
                    bounds.Y+(p.Y-box.Y)*bounds.Height/box.Height),2*bounds.Width/box.Width);
            if (!snapshot && ink.Selected >= 0 && ink.Selected < marks.Length)
            {
                var points = marks[ink.Selected].SelectionPoints();
                Point Map(float x, float y) => new(bounds.X + (x-box.X)*bounds.Width/box.Width, bounds.Y + (y-box.Y)*bounds.Height/box.Height);
                var selection = new Rect(Map(points.Min(p => p.X),points.Min(p => p.Y)),
                    Map(points.Max(p => p.X),points.Max(p => p.Y))).Inflate(4);
                dc.DrawRectangle(null, new Pen(Brushes.White, 2), selection);
                dc.DrawRectangle(null, new Pen(InkAccent, 1, DashStyle.Dash), selection);
                if (marks[ink.Selected].HasNodes)
                    foreach (var node in marks[ink.Selected].Points)
                        dc.DrawEllipse(Brushes.White,new Pen(InkAccent,1), Map(node.X,node.Y),3,3);
            }
        }
        if (!snapshot && ink?.Erasing is { } sweep)
        {
            using var clip = dc.PushGeometryClip(outline);
            sweep.Draw(dc,p => new Point(bounds.X+(p.X-box.X)*bounds.Width/box.Width,
                bounds.Y+(p.Y-box.Y)*bounds.Height/box.Height),cursor);
        }
        if (Browsing) return;
        // Masks clip the picture. The eight handles and their connecting
        // border always describe the editable bounding box, even for an oval.
        dc.DrawRectangle(null, new Pen(InkAccent, 2), bounds);
        foreach (var x in new[] { bounds.Left, bounds.Center.X, bounds.Right })
            foreach (var y in new[] { bounds.Top, bounds.Center.Y, bounds.Bottom })
                if (x != bounds.Center.X || y != bounds.Center.Y)
                    dc.DrawRectangle(InkForeground, new Pen(Brush.Parse(Dark ? "#39635F" : "#9AB9AE"),1),
                        new Rect(x-3.5,y-3.5,7,7),2,2);
        DrawBadge(dc,box,bounds);
    }

    private void DrawBadge(DrawingContext dc, PixelRect box, Rect bounds)
    {
        var text = new FormattedText($"{origin.X+box.X}, {origin.Y+box.Y}   ·   {box.Width} × {box.Height} px",
            System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 14, InkForeground);
        double height = Math.Ceiling(text.Height);
        double left = Math.Clamp(bounds.Left, 0, Math.Max(0, Bounds.Width-text.Width-12));
        double y0 = bounds.Top >= height+6 ? bounds.Top-height-6 : bounds.Top+5;
        dc.DrawRectangle(BarBackground, null, new Rect(left, y0, text.Width+12, height+4), 6, 6);
        dc.DrawText(text, new Point(left+6,y0+2));
    }
}
