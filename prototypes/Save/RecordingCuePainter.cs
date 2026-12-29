using Avalonia;
using SkiaSharp;

namespace FlyPin.Desktop;

internal static class RecordingCuePainter
{
    private static readonly SKColor OverlayMint = new(124, 238, 192);

    internal static byte[] Paint(int width, int height, byte[]? ink, PixelPoint? click,
        bool secondary, string? shortcut)
    {
        DesktopCapture.CheckImageSize(width, height);
        using var surface = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        if (ink is { Length: > 0 })
        {
            using var codec = SKCodec.Create(new MemoryStream(ink, writable: false));
            if (codec == null || codec.EncodedFormat != SKEncodedImageFormat.Png ||
                codec.Info.Width != width || codec.Info.Height != height ||
                codec.GetPixels(surface.Info, surface.GetPixels()) != SKCodecResult.Success)
                throw new IOException("无法读取对应录屏尺寸的标注图层。");
        }
        else surface.Erase(SKColors.Transparent);

        using (var canvas = new SKCanvas(surface))
        {
            ClassicCues(canvas,width,height,click,secondary,shortcut);
        }
        using var png = surface.Encode(SKEncodedImageFormat.Png, 100)
            ?? throw new IOException("无法生成录屏演示提示图层。");
        return png.ToArray();
    }

    // 1.0.1 RecordingCues.Paint draws directly into the recording bitmap.
    // All dimensions are physical pixels, independent of the display scale.
    private static void ClassicCues(SKCanvas canvas,int width,int height,PixelPoint? click,
        bool secondary,string? shortcut)
    {
        if (click is { } at && (uint)at.X < (uint)width && (uint)at.Y < (uint)height)
        {
            using var ring=new SKPaint {
                Color=secondary ? SKColors.Gold : OverlayMint, Style=SKPaintStyle.Stroke,
                StrokeWidth=3, IsAntialias=true
            };
            canvas.DrawCircle(at.X+.5f,at.Y+.5f,15,ring);
        }
        if (width<54 || height<42 || string.IsNullOrWhiteSpace(shortcut)) return;
        var label=shortcut.Trim();
        foreach (char c in label)
            if (c!=' ' && Glyph(c)==null) return;

        // The WinForms surface inherited its default 8.25 pt UI font.
        // Reserve the GDI+ MeasureString overhang on both ends.
        using var face=SKTypeface.FromFamilyName("Microsoft Sans Serif");
        using var font=new SKFont(face ?? SKTypeface.Default,11) {
            Edging=SKFontEdging.Antialias,LinearMetrics=true,Subpixel=true
        };
        if (!OperatingSystem.IsWindows() && !font.ContainsGlyphs(label))
        {
            Keycap(canvas,width,height,label);
            return;
        }
        using var paint=new SKPaint { IsAntialias=true,Color=new SKColor(9,42,41,232) };
        float overhang=font.Size/3;
        float textWidth=font.MeasureText(label,paint);
        int w=Math.Min(width-16,(int)Math.Ceiling(textWidth+overhang)+24);
        var cap=SKRect.Create((width-w)/2,height-39,w,29);
        canvas.DrawRoundRect(cap,10,10,paint);
        paint.Style=SKPaintStyle.Stroke;
        paint.StrokeWidth=1;
        paint.Color=OverlayMint;
        canvas.DrawRoundRect(cap,10,10,paint);
        paint.Style=SKPaintStyle.Fill;
        paint.Color=SKColors.White;
        if (textWidth+overhang>w)
        {
            float room=w-overhang-font.MeasureText("…",paint);
            int length=label.Length;
            while (length>0 && font.MeasureText(label.AsSpan(0,length),paint)>room) length--;
            label=label[..length]+"…";
        }
        var metrics=font.Metrics;
        canvas.DrawText(label,cap.MidX,cap.MidY-(metrics.Ascent+metrics.Descent)/2,
            SKTextAlign.Center,font,paint);
    }

    private static void Keycap(SKCanvas canvas, int width, int height, string label)
    {
        float advance = 0;
        foreach (char c in label)
        {
            if (c != ' ' && Glyph(c) == null) return;
            advance += Advance(c);
        }
        float box = advance + 10;
        float scale = Math.Clamp(Math.Min(width, height) / 300f, 2, 4.5f);
        scale = Math.Min(scale, Math.Min(width / (box + 4), height / 32f));
        canvas.Save();
        canvas.Translate((width - box * scale) / 2, height - 19 * scale);
        canvas.Scale(scale, scale);
        using var paint = new SKPaint { IsAntialias = true, Color = new SKColor(9, 42, 41, 232) };
        var cap = SKRect.Create(0, 0, box, 14);
        canvas.DrawRoundRect(cap, 4, 4, paint);
        paint.Style = SKPaintStyle.Stroke;
        paint.StrokeWidth = .5f;
        paint.Color = OverlayMint;
        canvas.DrawRoundRect(cap, 4, 4, paint);

        paint.Color = SKColors.White;
        paint.StrokeWidth = .95f;
        paint.StrokeJoin = SKStrokeJoin.Round;
        paint.StrokeCap = SKStrokeCap.Round;
        canvas.Translate(6, 4);
        foreach (char c in label)
        {
            if (Glyph(c) is { } strokes)
            {
                using var path = SKPath.ParseSvgPathData(strokes);
                canvas.DrawPath(path, paint);
            }
            canvas.Translate(Advance(c), 0);
        }
        canvas.Restore();
    }

    // Small, proportional single-stroke alphabet for English shortcut names.
    // The baseline is y=6 and descenders stop at y=8. No system font lookup.
    private static float Advance(char c) => c switch
    {
        'i' or 'l' => 2.5f,
        'I' or 'f' or 'j' or 't' or ' ' => 4,
        'r' => 5,
        'M' or 'W' or 'm' or 'w' => 8,
        _ => 6
    };

    private static string? Glyph(char c) => c switch
    {
        'A' => "M0 6L2 0L4 6M1 4H3",
        'B' => "M0 0V6H2Q4 6 4 4.5Q4 3 2 3H0M2 3Q3.7 3 3.7 1.5Q3.7 0 2 0H0",
        'C' => "M4 1Q3.3 0 2 0Q0 0 0 3Q0 6 2 6Q3.3 6 4 5",
        'D' => "M0 0V6H1.5Q4 6 4 3Q4 0 1.5 0Z",
        'E' => "M4 0H0V6H4M0 3H3",
        'F' => "M4 0H0V6M0 3H3",
        'G' => "M4 1Q3 0 2 0Q0 0 0 3Q0 6 2 6Q3 6 4 5V3H2.5",
        'H' => "M0 0V6M4 0V6M0 3H4",
        'I' => "M0 0H2M1 0V6M0 6H2",
        'J' => "M4 0V4Q4 6 2 6Q0 6 0 4.5",
        'K' => "M0 0V6M4 0L0 4M1.5 2.5L4 6",
        'L' => "M0 0V6H4",
        'M' => "M0 6V0L3 4L6 0V6",
        'N' => "M0 6V0L4 6V0",
        'O' or '0' => "M2 0Q0 0 0 3Q0 6 2 6Q4 6 4 3Q4 0 2 0Z",
        'P' => "M0 6V0H2Q4 0 4 1.7Q4 3.4 2 3.4H0",
        'Q' => "M2 0Q0 0 0 3Q0 6 2 6Q4 6 4 3Q4 0 2 0ZM2.5 4.5L4.5 6.5",
        'R' => "M0 6V0H2Q4 0 4 1.6Q4 3.2 2 3.2H0M2 3.2L4 6",
        'S' => "M4 1C3 -1 0 0 0 1.5C0 3.5 4 2.5 4 4.5C4 6 1 7 0 5",
        'T' => "M0 0H4M2 0V6",
        'U' => "M0 0V4Q0 6 2 6Q4 6 4 4V0",
        'V' => "M0 0L2 6L4 0",
        'W' => "M0 0L1.5 6L3 2L4.5 6L6 0",
        'X' => "M0 0L4 6M4 0L0 6",
        'Y' => "M0 0L2 3L4 0M2 3V6",
        'Z' => "M0 0H4L0 6H4",
        'a' => "M.5 2.5Q1 2 2 2Q4 2 4 3.5V6M4 4H1.5C-.5 4 -.5 6 1.5 6Q3 6 4 5",
        'b' => "M0 0V6M0 4C0 1.3 4 1.3 4 4C4 6.7 0 6.7 0 4",
        'c' => "M3.6 2.6C2 1 0 2.3 0 4C0 5.7 2 7 3.6 5.4",
        'd' => "M4 0V6M4 4C4 1.3 0 1.3 0 4C0 6.7 4 6.7 4 4",
        'e' => "M0 4H4C4 1.4 0 1.1 0 4Q0 6 2 6Q3 6 3.6 5.5",
        'f' => "M2.5 0Q1 0 1 1.5V6M0 2H2",
        'g' => "M4 2V6Q4 8 2 8Q1 8 .4 7.5M4 4C4 1.3 0 1.3 0 4C0 6.7 4 6.7 4 4",
        'h' => "M0 0V6M0 4C0 1.4 4 1.4 4 4V6",
        'i' => "M0 0V.1M0 2V6",
        'j' => "M2 0V.1M2 2V6Q2 8 0 8",
        'k' => "M0 0V6M3.6 2L0 4.5M1.5 3.5L4 6",
        'l' => "M0 0V6",
        'm' => "M0 2V6M0 3.5C0 1.5 3 1.5 3 3.5V6M3 3.5C3 1.5 6 1.5 6 3.5V6",
        'n' => "M0 2V6M0 4C0 1.4 4 1.4 4 4V6",
        'o' => "M0 4C0 1.3 4 1.3 4 4C4 6.7 0 6.7 0 4",
        'p' => "M0 2V8M0 4C0 1.3 4 1.3 4 4C4 6.7 0 6.7 0 4",
        'q' => "M4 2V8M4 4C4 1.3 0 1.3 0 4C0 6.7 4 6.7 4 4",
        'r' => "M0 2V6M0 4Q.5 2 2.7 2",
        's' => "M3.5 2.5C2 1.5 0 2.1 0 3C0 4.5 3.5 3.5 3.5 5C3.5 6 1.4 6.5 0 5.5",
        't' => "M1 .5V5Q1 6 2.5 6M0 2H2.5",
        'u' => "M4 2V6M0 2V4C0 6.6 4 6.6 4 4",
        'v' => "M0 2L2 6L4 2",
        'w' => "M0 2L1.5 6L3 3L4.5 6L6 2",
        'x' => "M0 2L4 6M4 2L0 6",
        'y' => "M0 2L2 6M4 2L1 8H0",
        'z' => "M0 2H4L0 6H4",
        '1' => "M.5 1.5L2 0V6M0 6H4",
        '2' => "M0 1.5C0 -.5 4 -.5 4 1.5Q4 2.5 2 4L0 6H4",
        '3' => "M0 0H4L1.5 2.8C5 2.3 5 6 2 6Q.5 6 0 5",
        '4' => "M3 6V0L0 4H4",
        '5' => "M4 0H.4L0 3C5 1 5 6 2 6Q.5 6 0 5",
        '6' => "M3.5 .5C1 -1 0 1 0 4C0 6.7 4 6.7 4 4C4 1.8 .5 1.8 0 4",
        '7' => "M0 0H4L1 6",
        '8' => "M2 3C-.6 3 -.6 0 2 0C4.6 0 4.6 3 2 3C-.6 3 -.6 6 2 6C4.6 6 4.6 3 2 3",
        '9' => "M.5 5.5C3 7 4 5 4 2C4 -.7 0 -.7 0 2C0 4.2 3.5 4.2 4 2",
        '+' => "M0 3H4M2 1V5",
        '-' => "M0 3H4",
        '/' => "M0 6L4 0",
        _ => null
    };
}
