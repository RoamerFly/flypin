using System.Globalization;
using System.Text;
using FlyPin.Core;
using SkiaSharp;

namespace FlyPin.Desktop;

// The input is already upright. All layout and painting stay in source pixels
// and use worker-local fonts, independent of the UI dispatcher and its DPI.
internal static class TranslatedImage
{
    private const float Em = 32;
    private readonly record struct Cluster(int Offset, SKFont Font, float Width, bool Newline, bool BreakAfter);
    private readonly record struct Row(int Start, int End, float Width);

    internal static SKBitmap Render(SKBitmap original, (PixelBox Bounds, string Text)[] blocks,
        CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        DesktopCapture.CheckImageSize(original.Width, original.Height);
        var result = original.Copy(SKColorType.Bgra8888) ?? throw new IOException("无法创建译文图片。");
        var fonts = new List<SKFont>();
        try
        {
            cancel.ThrowIfCancellationRequested();
            using var canvas = new SKCanvas(result);
            using var paint = new SKPaint { IsAntialias = true };
            fonts.Add(NewFont(SKTypeface.Default));
            bool drawn = false;
            foreach (var (box, text) in blocks)
            {
                cancel.ThrowIfCancellationRequested();
                int left = Math.Max(box.X, 0), top = Math.Max(box.Y, 0);
                long right = Math.Min((long)box.X + box.Width, original.Width);
                long bottom = Math.Min((long)box.Y + box.Height, original.Height);
                if (right - left < 8 || bottom - top < 8 || string.IsNullOrWhiteSpace(text)) continue;
                var rect = new SKRect(left, top, right, bottom);
                var background = Background(original, left, top, (int)right, (int)bottom);
                canvas.Save();
                canvas.ClipRect(rect);
                paint.Color = background;
                canvas.DrawRect(rect, paint);
                // Match the original Color.GetBrightness() (HSL lightness).
                int high = Math.Max(background.Red, Math.Max(background.Green, background.Blue));
                int low = Math.Min(background.Red, Math.Min(background.Green, background.Blue));
                paint.Color = (high + low) / 510f < .48f ? SKColors.White : SKColors.Black;
                Draw(canvas, rect, text.Trim().ReplaceLineEndings("\n").Replace('\t', ' '), fonts, paint, cancel);
                canvas.Restore();
                drawn = true;
            }
            cancel.ThrowIfCancellationRequested();
            if (!drawn) throw new IOException("没有足够大的译文区域，请查看文字结果。");
            return result;
        }
        catch { result.Dispose(); throw; }
        finally { foreach (var font in fonts) font.Dispose(); }
    }

    // Sample the original, before any neighbouring regions were painted.
    // Only opaque edges contribute, so underlying glyphs cannot show through.
    private static SKColor Background(SKBitmap image, int left, int top, int right, int bottom)
    {
        int red = 0, green = 0, blue = 0, samples = 0;
        void Sample(int x, int y)
        {
            if (x < 0 || x >= image.Width || y < 0 || y >= image.Height) return;
            var c = image.GetPixel(x, y);
            if (c.Alpha != 255) return;
            red += c.Red; green += c.Green; blue += c.Blue;
            samples++;
        }
        Sample(left - 1, (top + bottom) / 2);
        Sample(right, (top + bottom) / 2);
        Sample((left + right) / 2, top - 1);
        Sample((left + right) / 2, bottom);
        return samples == 0 ? SKColors.White :
            new SKColor((byte)(red / samples), (byte)(green / samples), (byte)(blue / samples));
    }

    private static SKFont NewFont(SKTypeface face) => new(face, Em)
    {
        Edging = SKFontEdging.Antialias, LinearMetrics = true, Subpixel = true
    };

    private static SKFont Match(List<SKFont> fonts, int codepoint)
    {
        foreach (var font in fonts)
            if (font.ContainsGlyph(codepoint)) return font;
        using var face = SKFontManager.Default.MatchCharacter(codepoint);
        if (face == null) throw new IOException("系统缺少译文字体，请安装对应语言字体后重试。");
        var fallback = NewFont(face);
        fonts.Add(fallback);
        return fallback;
    }

    private static void Draw(SKCanvas canvas, SKRect box, string text, List<SKFont> fonts,
        SKPaint paint, CancellationToken cancel)
    {
        // Keep whole text elements together when fitting emoji and combining
        // marks. Measure once, then binary-search the largest readable scale.
        var chars = new List<Cluster>();
        float above = 0, below = 0;
        SKFont? previous = null;
        for (int offset = 0; offset < text.Length;)
        {
            if ((chars.Count & 31) == 0) cancel.ThrowIfCancellationRequested();
            int length = StringInfo.GetNextTextElementLength(text.AsSpan(offset));
            var part = text.AsSpan(offset, length);
            var rune = Rune.TryGetRuneAt(text, offset, out var r) ? r : Rune.ReplacementChar;
            bool newline = rune.Value == '\n';
            var font = newline ? fonts[0] : Match(fonts, rune.Value);
            if (font != previous)
            {
                var metrics = font.Metrics;
                above = Math.Max(above, -metrics.Ascent);
                below = Math.Max(below, metrics.Descent);
                previous = font;
            }
            chars.Add(new(offset, font, newline ? 0 : font.MeasureText(part, paint), newline,
                Rune.IsWhiteSpace(rune) || rune.Value >= 0x2E80 || rune.Value == '-'));
            offset += length;
        }

        float lineHeight = Math.Max(Em, above + below);
        float inset = box.Width < 16 ? 0 : 2;
        float width = box.Width - 2*inset, height = box.Height - (box.Height < 16 ? 0 : 2);
        int maximum = Math.Clamp((int)(height * Em / lineHeight), 1, 54);
        int minimum = Math.Min(8, maximum);
        var rows = new List<Row>();

        bool Wrap(int size)
        {
            rows.Clear();
            float room = width * Em / size;
            int maxRows = Math.Max(1, (int)(height * Em / size / lineHeight));
            int start = 0;
            while (start < chars.Count && rows.Count < maxRows)
            {
                int end = start, split = start;
                float used = 0, atSplit = 0;
                while (end < chars.Count && !chars[end].Newline && used + chars[end].Width <= room)
                {
                    if ((end & 31) == 0) cancel.ThrowIfCancellationRequested();
                    used += chars[end++].Width;
                    if (chars[end - 1].BreakAfter) { split = end; atSplit = used; }
                }
                if (end < chars.Count && !chars[end].Newline && split > start)
                {
                    end = split;
                    used = atSplit;
                }
                rows.Add(new(start, end, used));
                if (end == chars.Count) return true;
                if (end == start && !chars[end].Newline) return false;
                start = chars[end].Newline ? end + 1 : end;
            }
            return start == chars.Count;
        }

        int low = minimum, high = maximum;
        while (low < high)
        {
            cancel.ThrowIfCancellationRequested();
            int test = (low + high + 1) / 2;
            if (Wrap(test)) low = test;
            else high = test - 1;
        }
        bool shortened = !Wrap(low);
        float scale = low / Em;
        canvas.Translate(box.Left + inset, box.MidY - rows.Count * lineHeight * scale / 2);
        canvas.Scale(scale);
        float baseline = above;
        for (int i = 0; i < rows.Count; i++, baseline += lineHeight)
        {
            cancel.ThrowIfCancellationRequested();
            var (start, end, used) = rows[i];
            SKFont? dots = null;
            if (shortened && i == rows.Count - 1)
            {
                dots = Match(fonts, '…');
                float available = width / scale - dots.MeasureText("…", paint);
                while (end > start && used > available) used -= chars[--end].Width;
            }
            float x = 0;
            for (int j = start; j < end;)
            {
                cancel.ThrowIfCancellationRequested();
                int from = chars[j].Offset;
                var font = chars[j].Font;
                float next = x;
                do { next += chars[j++].Width; } while (j < end && chars[j].Font == font);
                int to = j == chars.Count ? text.Length : chars[j].Offset;
                canvas.DrawText(text[from..to], x, baseline, SKTextAlign.Left, font, paint);
                x = next;
            }
            if (dots != null) canvas.DrawText("…", x, baseline, SKTextAlign.Left, dots, paint);
        }
    }
}
