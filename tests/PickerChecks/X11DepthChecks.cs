using Avalonia;
using SkiaSharp;

namespace FlyPin.Desktop;

internal static class X11DepthChecks
{
    public static async Task<int> Main(string[] args)
    {
        if (!OperatingSystem.IsLinux() || DesktopCapture.UsesPortal ||
            Environment.GetEnvironmentVariable("FLYPIN_DEPTH_FIXTURE") != "1") return 2;
        if (args is ["--test-worker"]) return DesktopCapture.RunWindowWorker();
        if (args is not ["--test-depth", _, _, _, _]) return 2;
        var area = new PixelRect(int.Parse(args[1]), int.Parse(args[2]), int.Parse(args[3]), int.Parse(args[4]));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var image = await DesktopCapture.Grab(area, true, deadline.Token);
        if (image == null || image.Width != area.Width || image.Height != area.Height)
            throw new IOException("X11 region became unavailable");
        SKColor[] expected = [SKColors.Red, SKColors.Lime, SKColors.Blue];
        for (int i = 0; i < expected.Length; i++)
        {
            var color = image.GetPixel(image.Width * (2 * i + 1) / 6, image.Height / 2);
            if (color != expected[i]) throw new IOException($"Stripe {i} read as {color}, expected {expected[i]}");
        }
        Console.WriteLine("PASS root");
        return 0;
    }
}
