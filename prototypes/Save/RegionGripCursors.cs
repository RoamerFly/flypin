using Avalonia;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;
using System.Runtime.InteropServices;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    // The five selection cursors use the same 32px paths and contrasting
    // strokes as SelectionCursor in 1.0.1. Reuse them between capture sessions.
    private static readonly Dictionary<(StandardCursorType,int),Cursor> gripCursors = [];

    [DllImport("user32")] private static extern int GetSystemMetrics(int key);

    private static Cursor GripCursor(StandardCursorType kind,double scale)
    {
        int size = kind == StandardCursorType.Cross ? 0 :
            Math.Clamp(OperatingSystem.IsWindows() ? GetSystemMetrics(13) : (int)Math.Round(scale*32),24,64);
        if (gripCursors.TryGetValue((kind,size),out var found)) return found;
        Cursor Make()
        {
            if (size == 0) return new Cursor(kind);
            try
            {
                using var pixels = DrawGripCursor(kind,size);
                using var image = new Bitmap(PixelFormat.Bgra8888,AlphaFormat.Premul,pixels.GetPixels(),
                    new PixelSize(size,size),new Vector(96,96),pixels.RowBytes);
                return new Cursor(image,new PixelPoint(size/2,size/2));
            }
            catch (Exception error) when (error is NotSupportedException or InvalidOperationException or ArgumentException)
            {
                return new Cursor(kind);
            }
        }
        return gripCursors[(kind,size)] = Make();
    }

    private static SKBitmap DrawGripCursor(StandardCursorType kind,int size)
    {
        var image = new SKBitmap(size,size,SKColorType.Bgra8888,SKAlphaType.Premul);
        using var canvas = new SKCanvas(image);
        canvas.Clear(SKColors.Transparent);
        canvas.Translate(size/2f,size/2f);
        canvas.Scale(size/32f);
        canvas.RotateDegrees(kind switch {
            StandardCursorType.SizeNorthSouth => 90,
            StandardCursorType.TopLeftCorner => 45,
            StandardCursorType.TopRightCorner => -45,
            _ => 0
        });
        using var path = new SKPath();
        path.MoveTo(-11,0); path.LineTo(11,0);
        path.MoveTo(-6,-5); path.LineTo(-11,0); path.LineTo(-6,5);
        path.MoveTo(6,-5); path.LineTo(11,0); path.LineTo(6,5);
        using var paint = new SKPaint { IsAntialias=true,Style=SKPaintStyle.Stroke,
            StrokeCap=SKStrokeCap.Round,StrokeJoin=SKStrokeJoin.Round };
        void Stroke(SKColor color,float width)
        {
            paint.Color = color;
            paint.StrokeWidth = width;
            canvas.DrawPath(path,paint);
            if (kind != StandardCursorType.SizeAll) return;
            canvas.Save();
            canvas.RotateDegrees(90);
            canvas.DrawPath(path,paint);
            canvas.Restore();
        }
        Stroke(new SKColor(9,31,27),4.8f);
        Stroke(new SKColor(247,255,251),2.2f);
        return image;
    }
}
