using System.Diagnostics;
using Avalonia;
using SkiaSharp;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Threading;

namespace FlyPin.Desktop;

internal static class ShortcutChecks
{
#if FLYPIN_DIAGNOSTICS
    // Exercise cross-process forwarding in an isolated namespace on every desktop.
    internal static async Task VerifyChannel()
    {
        var profile = ShortcutProfile.Parse(ShortcutProfile.Defaults);
        if (profile.Count != 5 || profile[new ShortcutBinding("2",2)] != 1 ||
            ShortcutBinding.Parse("shift + CONTROL + y") != ShortcutBinding.Parse("Ctrl+Shift+Y") ||
            ShortcutBinding.Parse("Alt+1")!.Value.Codes != (49u,18u,49u) ||
            ShortcutBinding.Parse("F8")!.Value.Codes != (0x77u,0x64u,0xffc5u) ||
            ShortcutBinding.Parse("Ctrl+F12")!.Value.Codes != (123u,111u,0xffc9u))
            throw new IOException("Shortcut mapping changed");
        foreach (var chord in new[] { "Ctrl+","Shift+Shift+F2","Ctrl+1+2","Ctrl+F31","Alt",
            "Ctrl+ShiftKey" })
        {
            try { ShortcutBinding.Parse(chord); throw new IOException("Accepted invalid shortcut "+chord); }
            catch (InvalidDataException) { }
        }
        var scope = "test-" + Guid.NewGuid().ToString("N");
        using var host = new DesktopActivation(scope);
        var received = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Listen(capture => Dispatcher.UIThread.Post(() => received.TrySetResult(capture == DesktopAction.Capture)));
        var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        if (Path.GetFileNameWithoutExtension(info.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            info.ArgumentList.Add(typeof(Program).Assembly.Location);
        info.ArgumentList.Add("--test-signal");
        info.ArgumentList.Add(scope);
        using var process = Process.Start(info) ?? throw new IOException("Shortcut helper failed");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        if (process.ExitCode != 0 || !await received.Task.WaitAsync(TimeSpan.FromSeconds(3)))
            throw new IOException("Shortcut did not reach editor");
    }

#endif
    private const string CG = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    [DllImport(CG)] private static extern nint CGEventCreateKeyboardEvent(nint source, ushort key, byte down);
    [DllImport(CG)] private static extern void CGEventSetIntegerValueField(nint evt, uint field, long value);
    [DllImport(CG)] private static extern byte CGPreflightPostEventAccess();
    [DllImport(CG)] private static extern nint CGEventCreate(nint source);
    [DllImport(CG)] private static extern CursorPoint CGEventGetLocation(nint evt);
    [DllImport(CG)] private static extern void CGEventPost(uint location, nint evt);
    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static extern void CFRelease(nint value);
    [DllImport("user32")] private static extern void keybd_event(byte key, byte scan, uint flags, nuint info);

    [DllImport("user32")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32")] private static extern void mouse_event(uint flags, int dx, int dy, uint data, nuint info);
    [StructLayout(LayoutKind.Sequential)] private struct CursorPoint { public double X, Y; }
    [DllImport(CG)] private static extern nint CGEventCreateMouseEvent(nint source, uint type, CursorPoint point, uint button);
    [DllImport(CG)] private static extern uint CGMainDisplayID();
    [DllImport(CG)] private static extern nuint CGDisplayPixelsWide(uint display);

    internal static async Task ClickFixture(PixelPoint position, nint expected, bool external = false, bool right = false)
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
            throw new InvalidOperationException("Expected disposable desktop");
        if (OperatingSystem.IsWindows())
        {
            if (!SetCursorPos(position.X, position.Y)) throw new IOException("Cannot point at test window");
            mouse_event(right ? 8u : 2u, 0, 0, 0, 0);
            mouse_event(right ? 16u : 4u, 0, 0, 0, 0);
        }
        else if (OperatingSystem.IsMacOS())
        {
            Console.WriteLine($"Mac event access {CGPreflightPostEventAccess()}");
            foreach (uint type in right ? new uint[] { 5, 3, 4 } : new uint[] { 5, 1, 2 })
            {
                var evt = CGEventCreateMouseEvent(0, type, new CursorPoint { X=position.X, Y=position.Y }, right ? 1u : 0u);
                if (evt == 0) throw new IOException("Cannot create click");
                if (type != 5) CGEventSetIntegerValueField(evt, 1, 1); // single click
                CGEventPost(0, evt);
                CFRelease(evt);
                if (type == 5)
                {
                    await Task.Delay(250);
                    MacPointer.CheckTarget(expected, external);
                    var sample = CGEventCreate(0);
                    if (sample == 0) throw new IOException("Cannot inspect cursor location");
                    var actual = CGEventGetLocation(sample);
                    CFRelease(sample);
                    Console.WriteLine($"Mac pointer {actual.X},{actual.Y} targeting {position}");
                }
                if (type is 1 or 3) await Task.Delay(80);
            }
        }
        await Task.Delay(600);
    }

    // Only invoked on a disposable runner while the native fixture is visible.
    internal static async Task VerifyPointer(PixelRect rect)
    {
        int desktopWidth = OperatingSystem.IsMacOS() ? (int)CGDisplayPixelsWide(CGMainDisplayID()) : 0;
        const int scroll = 190;
        using var stamp = new ScrollPointer(false);
        using var frame = new SKBitmap(rect.Width, rect.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        frame.Erase(SKColors.DarkSlateBlue);
        foreach (int offset in new[] { 0, scroll })
        {
            int x = rect.X + (offset == 0 ? rect.Width / 4 : rect.Width / 2);
            int y = rect.Y + rect.Height / 2;
            if (OperatingSystem.IsWindows())
            {
                mouse_event(1, 2, 1, 0, 0);
                if (!SetCursorPos(x, y)) throw new IOException("Cannot move fixture pointer");
            }
            else
            {
                var evt = CGEventCreateMouseEvent(0, 5, new CursorPoint { X=x, Y=y }, 0);
                if (evt == 0) throw new IOException("Cannot create pointer event");
                CGEventPost(0, evt);
                CFRelease(evt);
            }
            await Task.Delay(350);
            stamp.Remember(rect, offset, 0, frame, desktopWidth);
        }
        using var result = new SKBitmap(rect.Width, rect.Height+scroll);
        result.Erase(SKColors.DarkSlateBlue);
        stamp.Draw(result);
        int changed = 0;
        for (int y = 0; y < result.Height; y++)
            for (int x = 0; x < result.Width; x++)
            {
                if (result.GetPixel(x,y) == SKColors.DarkSlateBlue) continue;
                if (Math.Abs(x-rect.Width/2) > 64 || Math.Abs(y-rect.Height/2-scroll) > 64)
                    throw new IOException($"Unexpected pointer pixels at {x},{y}");
                changed++;
            }
        if (changed < 4) throw new IOException($"Missing pointer in {rect}, display width {desktopWidth}");
        Console.WriteLine($"PASS native single pointer final position changed={changed}");
    }

    internal static void TestKey(byte key, byte scan, ushort macCode)
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
            throw new InvalidOperationException("Expected disposable desktop");
        if (OperatingSystem.IsWindows())
        {
            keybd_event(key, scan, 0, 0);
            keybd_event(key, scan, 2, 0);
        }
        else if (OperatingSystem.IsMacOS())
        {
            foreach (byte state in new byte[] { 1, 0 })
            {
                var evt = CGEventCreateKeyboardEvent(0, macCode, state);
                if (evt == 0) throw new IOException("Cannot create key event");
                CGEventPost(0, evt);
                CFRelease(evt);
            }
        }
    }

    // Only used on disposable CI desktops after successfully claiming F1.
    internal static async Task VerifyNative(Window window)
    {
        int count = 0;
        using (GlobalShortcut.Register(window, () => count++))
        {
            TestKey(0x70, 0x3b, 0x7a);
            await Task.Delay(800);
            if (count != 1) throw new IOException($"Expected one global F1 event, received {count}");
        }
        using var reacquired = GlobalShortcut.Register(window, () => { });
    }
}
