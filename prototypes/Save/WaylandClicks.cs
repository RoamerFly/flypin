using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;

namespace FlyPin.Desktop;

// CI only. XTest addresses a disposable nested compositor, never an app window.
// Both the receiver and pin are native Wayland clients without a DISPLAY.
internal static class WaylandClicks
{
    private static async Task Input(string commands)
    {
        var host = Environment.GetEnvironmentVariable("FLYPIN_POINTER_HOST");
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")) ||
            host == null || !System.Text.RegularExpressions.Regex.IsMatch(host, @"^:[0-9]+$"))
            throw new IOException("Expected a private compositor host");
        var info = new ProcessStartInfo("xdotool", commands) { UseShellExecute = false };
        info.Environment["DISPLAY"] = host;
        using var tool = Process.Start(info) ?? throw new IOException("No pointer test driver");
        await tool.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(4));
        if (tool.ExitCode != 0) throw new IOException("Pointer event failed");
    }

    internal static async Task<PixelPoint> Find(Window pin)
    {
        if (pin.PlatformImpl?.GetType().Assembly.GetName().Name != "Avalonia.Wayland")
            throw new IOException("Expected a native Wayland pin");
        // Wayland clients cannot assume a global origin. Probe the 1280x720
        // private host for a real enter event without clicking other windows.
        foreach (int y in new[] { 330, 170, 500, 90, 630 })
        foreach (int x in new[] { 580, 260, 950, 100, 1160 })
        {
            await Input($"mousemove {x} {y}");
            await Task.Delay(150);
            if (!pin.IsPointerOver) continue;
            Console.WriteLine($"Wayland pin under pointer at {x},{y}");
            return new PixelPoint(x,y);
        }
        throw new IOException("No pointer enter received in Wayland pin");
    }

    internal static async Task Click(PixelPoint point)
    {
        // Trigger repicking after the input region changes. All presses and
        // releases must still be delivered at exactly the same test point.
        await Input($"mousemove {point.X + 5} {point.Y} sleep 0.10 mousemove {point.X} {point.Y} sleep 0.15 mousedown 1 sleep 0.12 mouseup 1");
        await Task.Delay(550);
    }
}
