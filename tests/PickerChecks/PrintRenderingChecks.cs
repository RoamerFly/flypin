using System.Text;
using System.Text.RegularExpressions;
using FlyPin.Core;
using SkiaSharp;
using Tmds.DBus.Protocol;

namespace FlyPin.Desktop;

// No Avalonia startup, native print dialogs, queues, D-Bus, user settings or files.
// The only submit delegate accepts synthetic in-memory PDFs and counts calls.
internal static class PrintRenderingChecks
{
    private static void Check(bool condition, string label)
    {
        if (!condition) throw new IOException(label);
        Console.WriteLine("PASS " + label);
    }

    private static bool Pages(byte[] bytes, int width, int height, int count)
    {
        var text = Encoding.Latin1.GetString(bytes);
        return text.StartsWith("%PDF-", StringComparison.Ordinal)
            && Regex.Matches(text, @"/Type\s*/Page\b").Count == count
            && Regex.Matches(text, $@"/MediaBox\s*\[\s*0\s+0\s+{width}\s+{height}\s*\]").Count == count;
    }

    private static void CheckMacSheet()
    {
        using var image = new SKBitmap(150, 100);
        image.Erase(SKColors.Red);
        var media = new PrintSheet(842, 595);
        var page = media.Fit(image.Width, image.Height);
        Check(Pages(PrintOutput.SinglePdf(image, media, default), 842, 595, 1) &&
            Math.Abs(page.X - 36) < .01 && Math.Abs(page.Width - 770) < .01 &&
            Math.Abs(page.Y * 2 + page.Height - 595) < .01,
            "Mac confirmed landscape A4, one page, centered, half-inch borders");
        media = new PrintSheet(612, 792, 72, 18, 24, 54);
        page = media.Fit(image.Width, image.Height);
        Check(Pages(PrintOutput.SinglePdf(image, media, default), 612, 792, 1) &&
            Math.Abs(page.X - 72) < .01 && Math.Abs(page.Width - 504) < .01 &&
            Math.Abs(page.Y - 219) < .01 && Math.Abs(page.Height - 336) < .01,
            "Mac confirmed portrait Letter, device and application margins intersect");
    }

    public static async Task Main(string[] args)
    {
        if (args is ["mac-sheet"]) { CheckMacSheet(); return; }
        Check(!PrintWindows.RequestedPrint(0, 0) && PrintWindows.RequestedPrint(0, 1) &&
            !PrintWindows.RequestedPrint(0, 2) && !PrintWindows.RequestedPrint(0, 3),
            "Windows extended dialog allows Print only, never Cancel, Apply, unknown");
        bool rejected = false;
        try { _ = PrintWindows.RequestedPrint(unchecked((int)0x80070057), 1); }
        catch (IOException) { rejected = true; }
        Check(rejected, "Windows dialog failure cannot be treated as confirmation");
        if (args is ["dialog"]) return;

        using var wide = new SKBitmap(96, 64);
        using var square = new SKBitmap(64, 64);
        using var portrait = new SKBitmap(64, 96);
        var forced = new PrintLayout(96, 64, PrintPaper.Letter, false, false);
        Check(PrintOutput.Landscape(wide, null) && !PrintOutput.Landscape(square, null) &&
            !PrintOutput.Landscape(portrait, null) && !PrintOutput.Landscape(wide, forced),
            "auto landscape, portrait, square and explicit orientation override");

        var area = PrintWindows.Position(96, 64, 4920, 3200, 600, 300, 5100, 3300, 90, 50);
        Check(area == SKRectI.Create(210, 850, 4500, 1500),
            "Windows Letter portrait, non-square DPI, hard offsets, half-inch margins");
        var clipped = PrintWindows.Position(96, 64, 6080, 2250, 600, 300, 6600, 2550, 420, 200);
        Check(clipped.Left == 0 && clipped.Width == 5880 && clipped.Height == 1960 &&
            clipped.Top >= 119 && clipped.Top <= 121 && clipped.Bottom <= 2250,
            "Windows landscape, custom printer clip restricts fitted area");
        bool failed = false;
        try { _ = PrintWindows.Position(96, 64, 600, 1200, 600, 300, 600, 1200, 0, 0); }
        catch (IOException) { failed = true; }
        Check(failed, "empty printable area refused");
        wide.Erase(SKColors.Transparent);
        wide.SetPixel(1, 1, new SKColor(255, 0, 0, 128));
        using var opaque = PrintWindows.OnWhite(wide);
        Check(opaque.GetPixel(0, 0) == SKColors.White && opaque.GetPixel(1, 1).Green is 127 or 128 &&
            wide.GetPixel(0, 0).Alpha == 0 && opaque.ColorType == SKColorType.Bgra8888,
            "white device background, alpha and original pixels preserved");
        CheckMacSheet();
        Check(Pages(PrintOutput.Pdf(wide, forced, default), 612, 792, 1),
            "preview retains explicit Letter portrait");

        var selected = PrintPortal.PageSetup(PrintPaper.Letter, true);
        selected["Orientation"] = VariantValue.String("reverse-landscape");
        selected["MarginLeft"] = VariantValue.Double(25.4);
        var sheet = PrintPortal.SelectedPaper(selected);
        var fit = sheet.Fit(96, 64);
        Check(Math.Abs(sheet.Width - 792) < 0.01 && Math.Abs(sheet.Height - 612) < 0.01 &&
            Math.Abs(fit.X - 72) < 0.01 && Math.Abs(fit.Width - 684) < 0.01 &&
            Math.Abs(fit.Y - 78) < 0.01 && Math.Abs(fit.Height - 456) < 0.01,
            "Linux selected landscape Letter with asymmetric margin, single page centered");
        Check(PrintPortal.PageSetup(PrintPaper.A3, false)["Name"].GetString() == "iso_a3" &&
            PrintPortal.PageSetup(PrintPaper.A4, true)["Orientation"].GetString() == "landscape",
            "Linux dialog hints include paper and orientation");

        int sent = 0;
        Task<bool> Submit(uint token, byte[] pdf)
        {
            sent++;
            return Task.FromResult(token == 42 && Pages(pdf, 792, 612, 1));
        }
        Task<PrintPortal.Prepared?> Selection(uint token) => Task.FromResult<PrintPortal.Prepared?>(new(token, sheet));
        Check(!await PrintPortal.Confirm(wide, null, () => Task.FromResult<PrintPortal.Prepared?>(null), Submit, default)
            && sent == 0, "cancelled dialog submits nothing");
        failed = false;
        try { await PrintPortal.Confirm(wide, null, () => Selection(0), Submit, default); }
        catch (IOException) { failed = true; }
        Check(failed && sent == 0, "missing confirmation token submits nothing");
        using var stop = new CancellationTokenSource();
        failed = false;
        try { await PrintPortal.Confirm(wide, null, () => { stop.Cancel(); return Selection(42); }, Submit, stop.Token); }
        catch (OperationCanceledException) { failed = true; }
        Check(failed && sent == 0, "cancel after selection before rendering submits nothing");
        Check(await PrintPortal.Confirm(wide, null, () => Selection(42), Submit, default) && sent == 1,
            "simulated consent produces exactly one in-memory selected-media PDF for the returned token");

        using var strip = new SKBitmap(523, 770 * 3);
        var colors = new[] { SKColors.Red, SKColors.Green, SKColors.Blue };
        using (var canvas = new SKCanvas(strip))
        using (var paint = new SKPaint())
            for (int i = 0; i < colors.Length; i++)
            {
                paint.Color = colors[i];
                canvas.DrawRect(0, 770 * i, 523, 770, paint);
            }
        var plan = new PrintLayout(strip.Width, strip.Height, PrintPaper.A4, false, true);
        bool raster = true;
        for (int i = 0; i < colors.Length; i++)
        {
            using var page = PrintOutput.Raster(strip, plan, i, 1);
            raster &= page.GetPixel(35, 36) == SKColors.White && page.GetPixel(36, 36) == colors[i] &&
                page.GetPixel(558, 805) == colors[i] && page.GetPixel(559, 805) == SKColors.White;
        }
        Check(raster && Pages(PrintOutput.Pdf(strip, plan, default), 595, 842, 3),
            "isolated preview preserves 3 page colors, 36-point borders and matching PDF media boxes");
    }
}
