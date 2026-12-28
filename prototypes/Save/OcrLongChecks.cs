using SkiaSharp;

namespace FlyPin.Desktop;

internal static class OcrLongChecks
{
    internal static async Task Run(string sample, string folder)
    {
        using var label = SKImage.FromEncodedData(Path.GetFullPath(sample));
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        int errors = 0;
        foreach (bool horizontal in new[] { false, true })
        {
            const int count = 81, spacing = 105;
            // The same label on either side of a join must not be removed as duplicate text.
            using var bitmap = horizontal ? new SKBitmap(spacing * count + 32, 84)
                                          : new SKBitmap(150, spacing * count + 32);
            using (var canvas = new SKCanvas(bitmap))
            {
                canvas.Clear(SKColors.White);
                for (int i = 0; i < count; i++)
                {
                    int x = horizontal ? i * spacing + 8 : 12;
                    int y = horizontal ? 12 : i * spacing + 9;
                    canvas.DrawImage(label, new SKRect(12, 10, 108, 56), new SKRect(x, y, x + 96, y + 46),
                        new SKSamplingOptions(SKFilterMode.Nearest));
                }
            }
            using var image = SKImage.FromBitmap(bitmap);
            foreach (int angle in new[] { 0, 3 })
            {
                using var input = angle == 0 ? SKImage.FromBitmap(bitmap) : Turn(image);
                string result = await OfflineOcr.Read(input, angle, timeout.Token);
                string name = (horizontal ? "wide" : "tall") + angle;
                File.WriteAllText(Path.Combine(folder, name + ".txt"), result);
                string compact = string.Concat(result.Where(c => !char.IsWhiteSpace(c)));
                int lines = result.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
                bool ok = compact == string.Concat(Enumerable.Repeat("截图验证", count)) &&
                    lines == (horizontal ? 1 : count) &&
                    (!horizontal || result == string.Join(" ", Enumerable.Repeat("截图验证", count)));
                if (!ok) errors++;
                File.AppendAllText(Path.Combine(folder, "summary.txt"),
                    $"{name}: {lines} lines, {compact.Length} characters, exact={ok}\n");
            }
        }
        using var blank = new SKBitmap(120, 4100);
        blank.Erase(SKColors.White);
        using var empty = SKImage.FromBitmap(blank);
        if (await OfflineOcr.Read(empty, 0, timeout.Token) != "") throw new IOException("Text on empty page");
        using var stop = new CancellationTokenSource();
        try
        {
            await OfflineOcr.Read(empty, 0, stop.Token, (part, total) => {
                if (part == 2) stop.Cancel();
            });
            throw new IOException("Long recognition ignored cancellation");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        if (Directory.EnumerateDirectories(Path.Combine(Portable.Data, "temp"), "ocr-*").Any())
            throw new IOException("Temporary long OCR files remain");
        File.AppendAllText(Path.Combine(folder, "summary.txt"), "Blank, cancel and cleanup PASS\n");
        if (errors != 0) throw new IOException($"Long OCR mismatch in {errors} cases");
    }

    private static SKImage Turn(SKImage image)
    {
        using var result = new SKBitmap(image.Height, image.Width);
        using var canvas = new SKCanvas(result);
        canvas.Translate(image.Height, 0);
        canvas.RotateDegrees(90);
        canvas.DrawImage(image, 0, 0);
        canvas.Flush();
        return SKImage.FromBitmap(result);
    }
}
