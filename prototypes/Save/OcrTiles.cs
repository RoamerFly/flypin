using System.Text.Json;
using SkiaSharp;

namespace FlyPin.Desktop;

internal static partial class OfflineOcr
{
    private sealed record Box(int X0, int Y0, int X1, int Y1, string Text);
    private sealed record Layout(bool NativeSize, Box[] Boxes);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static async Task<string> Read(SKImage image, int rotation, CancellationToken cancel,
        Action<int, int>? progress = null)
    {
        bool alongX = image.Width > image.Height;
        int span = Math.Max(image.Width, image.Height), breadth = Math.Min(image.Width, image.Height);
        if (span <= 4000)
            return await ReadPart(image, rotation, cancel, Math.Min(2, 4000.0 / span));

        // Each band owns a disjoint interval, with extra pixels on both sides for context.
        // Position, not matching strings, determines whether a line belongs to this band.
        const int band = 1560, margin = 160;
        int total = (span + band - 1) / band;
        bool horizontal = alongX == (rotation % 2 == 0);
        bool reverse = alongX ? rotation is 2 or 3 : rotation is 1 or 2;
        var parts = new List<Box>();
        double scale = Math.Min(2, 4000.0 / breadth);
        for (int i = 0; i < total; i++)
        {
            cancel.ThrowIfCancellationRequested();
            progress?.Invoke(i + 1, total);
            int from = (int)((long)i * span / total), to = (int)((long)(i + 1) * span / total);
            int left = Math.Max(0, from - margin), right = Math.Min(span, to + margin);
            int a = reverse ? span - right : left, b = reverse ? span - left : right;
            using var tile = image.Subset(alongX ? new SKRectI(a, 0, b, breadth) : new SKRectI(0, a, breadth, b));
            if (tile == null) throw new IOException("无法读取长图分段。");
            string data = await ReadPart(tile, rotation, cancel, scale, horizontal ? "words" : "rows");
            Layout? layout;
            try { layout = JsonSerializer.Deserialize<Layout>(data, Json); }
            catch (JsonException) { throw new IOException("长图文字识别组件版本不匹配，请修复安装。"); }
            if (layout?.Boxes == null) throw new IOException("未能读取文字位置。");
            double ratio = layout.NativeSize ? 1 : scale;
            foreach (var box in layout.Boxes)
            {
                int start = horizontal ? box.X0 : box.Y0, end = horizontal ? box.X1 : box.Y1;
                double middle = left + (start + end) / (2 * ratio);
                if (middle < from || middle >= to) continue;
                int X(int n) => (horizontal ? left : 0) + (int)Math.Round(n / ratio);
                int Y(int n) => (horizontal ? 0 : left) + (int)Math.Round(n / ratio);
                parts.Add(new Box(X(box.X0), Y(box.Y0), X(box.X1), Y(box.Y1), box.Text));
            }
        }
        return horizontal ? JoinWords(parts) : string.Join(Environment.NewLine, parts.Select(p => p.Text));
    }

    private static string FormatLine(List<Box> words)
    {
        // Tesseract reports Chinese words separately even when the source has no space.
        static bool Han(char c) => c is >= '\u3400' and <= '\u9fff';
        var text = new System.Text.StringBuilder();
        Box? last = null;
        foreach (var word in words.OrderBy(w => w.X0))
        {
            if (last != null)
            {
                int height = Math.Min(last.Y1 - last.Y0, word.Y1 - word.Y0);
                if (!Han(last.Text[^1]) || !Han(word.Text[0]) || word.X0 - last.X1 > height * 0.8)
                    text.Append(' ');
            }
            text.Append(word.Text);
            last = word;
        }
        return text.ToString();
    }

    private static string JoinWords(List<Box> boxes)
    {
        var lines = new List<string>();
        var row = new List<Box>();
        int center = 0;
        foreach (var word in boxes.OrderBy(b => b.Y0 + b.Y1))
        {
            if (row.Count > 0 && word.Y0 > center)
            {
                lines.Add(FormatLine(row));
                row.Clear();
            }
            if (row.Count == 0) center = (word.Y0 + word.Y1) / 2;
            row.Add(word);
        }
        if (row.Count > 0) lines.Add(FormatLine(row));
        return string.Join(Environment.NewLine, lines);
    }
}
