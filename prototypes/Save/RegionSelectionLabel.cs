using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using System.Globalization;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    // 1.0.1 SelectionToolbar.PaintSelection uses screen pixels for the frame,
    // grips, corner radii and gaps. Only the 9pt UI font follows the DPI.
    private static readonly Typeface DimensionFace = new(new FontFamily(
        "Microsoft YaHei UI, PingFang SC, Noto Sans CJK SC, sans-serif"));

    private readonly record struct DimensionLabel(string Value, FormattedText Text, Rect Box, Point At);

    private DimensionLabel SelectionLabel(PixelRect selection, Rect bounds, double scale)
    {
        int x0 = selection.X, y0 = selection.Y;
        if (OperatingSystem.IsMacOS() && !Browsing && physicalBounds is { } desktop)
        {
            // The location is in the same desktop points as custom capture.
            // The dimensions remain the exact source pixels being copied.
            x0 = (int)Math.Floor((double)x0*desktop.Width/selectionSize.Width);
            y0 = (int)Math.Floor((double)y0*desktop.Height/selectionSize.Height);
        }
        string value = $"{origin.X+x0}, {origin.Y+y0}   ·   {selection.Width} × {selection.Height} px";
        var text = new FormattedText(value,CultureInfo.CurrentCulture,FlowDirection.LeftToRight,
            DimensionFace,12,InkForeground);
        // TextRenderer.MeasureText includes space for overhanging glyphs.
        // Reserve it on both sides before adding the selector's 12px padding.
        double line = Math.Ceiling(16*scale);
        double overhang = Math.Ceiling(line/6) + Math.Ceiling(line/4);
        double width = Math.Ceiling(text.WidthIncludingTrailingWhitespace*scale) + overhang + 12;
        double x = Math.Clamp(Math.Round(bounds.Left*scale),0,Math.Max(0,Math.Round(Bounds.Width*scale)-width));
        double top = Math.Round(bounds.Top*scale);
        double y = top >= line+6 ? top-line-6 : top+5;
        if (!Browsing && monitorAreas.Length > 1)
        {
            // A staggered desktop can have invisible corners within the frame.
            // Preserve the original location across a continuous shared edge.
            PixelRect ScreenPixels(PixelRect monitor)
            {
                var m = SelectionBounds(monitor);
                int left = (int)Math.Round(m.Left*scale), upper = (int)Math.Round(m.Top*scale);
                return new PixelRect(left,upper,(int)Math.Round(m.Right*scale)-left,
                    (int)Math.Round(m.Bottom*scale)-upper);
            }
            var label = new PixelRect((int)x,(int)y,(int)width,(int)line+4);
            if (!label.Box().CoveredBy(monitorAreas.Select(m => ScreenPixels(m).Box()).ToArray()))
            {
                var screen = ScreenPixels(BestMonitor(monitorAreas,new PixelRect(selection.X,selection.Y,1,1)));
                x = Math.Clamp(x,screen.X,Math.Max(screen.X,screen.Right-width));
                y = Math.Clamp(y < screen.Y ? top+5 : y,screen.Y,Math.Max(screen.Y,screen.Bottom-line-4));
            }
        }
        var badge = new Rect(x/scale,y/scale,width/scale,(line+4)/scale);
        return new(value,text,badge,new Point(badge.Center.X-text.Width/2,badge.Center.Y-text.Height/2));
    }

    private void DrawBadge(DrawingContext dc, PixelRect box, Rect bounds)
    {
        // ScreenCapture.OnPaint shows only the pointer hint on hover and
        // during a new drag. The dimensions belong to a staged selection.
        if (recalled!=box) return;
        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        var label = SelectionLabel(box,bounds,scale);
        dc.DrawRectangle(BarBackground,null,label.Box,6/scale,6/scale);
        dc.DrawText(label.Text,label.At);
    }

    private void DrawSelectionFrame(DrawingContext dc, PixelRect box, Rect bounds)
    {
        // Masked images still have a rectangular resize frame. Compute the
        // centre in source pixels first, matching WinForms integer division
        // on odd widths, before mapping into the scaled image.
        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        dc.DrawRectangle(null,new Pen(InkAccent,2/scale),bounds);
        var grip = new Pen(Brush.Parse(Dark ? "#39635F" : "#9AB9AE"),1/scale);
        double middleX = bounds.Left + (box.Width/2)*bounds.Width/box.Width;
        double middleY = bounds.Top + (box.Height/2)*bounds.Height/box.Height;
        var fill = InkForeground;
        foreach (var x in new[] { bounds.Left,middleX,bounds.Right })
            foreach (var y in new[] { bounds.Top,middleY,bounds.Bottom })
                if (x!=middleX || y!=middleY)
                    dc.DrawRectangle(fill,grip,new Rect(x-3.5/scale,y-3.5/scale,7/scale,7/scale),2/scale,2/scale);
        DrawBadge(dc,box,bounds);
    }
}
