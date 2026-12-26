using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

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
            Console.WriteLine($"Wayland client under pointer at {x},{y}");
            return new PixelPoint(x,y);
        }
        throw new IOException("No pointer enter received in Wayland pin");
    }

    internal static async Task FocusReader(Window reader)
    {
        // A raised pin can prevent a new reader from obtaining keyboard
        // focus. Reproduce selecting the paste target on the private seat.
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("FLYPIN_POINTER_HOST") == null) return;
        await Task.Delay(500);
        if (reader.IsActive) return;
        var content = reader.Content;
        try
        {
            reader.Content = new Border { Background = Avalonia.Media.Brushes.DarkGray };
            reader.WindowState = WindowState.Maximized;
            await Task.Delay(500);
            var point = await Find(reader);
            await Click();
            if (!reader.IsActive) throw new IOException("Clipboard reader did not gain focus");
            Console.WriteLine($"PASS focus paste target at {point}");
        }
        finally { reader.Content = content; }
    }

    internal static async Task Drag(Window pin, PixelPoint point)
    {
        // Derive movement from client-local pointer coordinates before and
        // after dragging. A stationary surface would see a delta of 96x60.
        Point? local = null;
        void Moved(object? _, PointerEventArgs e) => local = e.GetPosition(pin);
        pin.AddHandler(InputElement.PointerMovedEvent, Moved, RoutingStrategies.Tunnel);
        async Task<Point> Sample(int x, int y)
        {
            local = null;
            await Input($"mousemove {x - 3} {y} sleep 0.12 mousemove {x} {y}");
            await Task.Delay(250);
            return local ?? throw new IOException("No pointer motion on the pin");
        }
        try
        {
            var before = await Sample(point.X, point.Y);
            await Input("mousedown 1");
            try
            {
                await Task.Delay(200);
                for (int i = 1; i <= 6; i++)
                {
                    await Input($"mousemove {point.X + 16*i} {point.Y + 10*i}");
                    await Task.Delay(75);
                }
            }
            finally { await Input("mouseup 1"); }
            await Task.Delay(400);
            var after = await Sample(point.X + 96, point.Y + 60);
            var dx = 96 + before.X - after.X;
            var dy = 60 + before.Y - after.Y;
            Console.WriteLine($"Wayland drag delta {dx},{dy}, local {before} -> {after}");
            if (Math.Abs(dx - 96) > 3 || Math.Abs(dy - 60) > 3)
                throw new IOException("The pin did not follow the pointer");
            Console.WriteLine("PASS native Wayland drag");
        }
        finally { pin.RemoveHandler(InputElement.PointerMovedEvent, Moved); }
    }

    internal static async Task Click()
    {
        // The pointer remains stationary across both input-region changes.
        await Input("mousedown 1 sleep 0.12 mouseup 1");
        await Task.Delay(550);
    }

    internal static async Task Visible(string phase)
    {
        // Sample only the disposable nested host; never export desktop pixels.
        var info = new ProcessStartInfo("python") { UseShellExecute = false };
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add("""
            import os, sys
            from PIL import ImageGrab
            im = ImageGrab.grab(xdisplay=os.environ['FLYPIN_POINTER_HOST']).convert('RGB')
            reds = sum(n for n,(r,g,b) in im.getcolors(im.width * im.height)
                       if r > 150 and g < 75 and b < 75)
            print("Wayland red area", sys.argv[1], reds, flush=True)
            if reds < 20000:
                sys.exit(1)
            """);
        info.ArgumentList.Add(phase);
        using var process = Process.Start(info) ?? throw new IOException("No pixel probe");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(6));
        if (process.ExitCode != 0) throw new IOException("Pin not visible: " + phase);
    }
}
