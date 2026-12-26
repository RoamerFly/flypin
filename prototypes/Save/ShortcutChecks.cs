using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Threading;

namespace FlyPin.Desktop;

internal static class ShortcutChecks
{
    // Exercise cross-process forwarding in an isolated namespace on every desktop.
    internal static async Task VerifyChannel()
    {
        var scope = "test-" + Guid.NewGuid().ToString("N");
        using var host = new DesktopActivation(scope);
        var received = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Listen(capture => Dispatcher.UIThread.Post(() => received.TrySetResult(capture)));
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

    private const string CG = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    [DllImport(CG)] private static extern nint CGEventCreateKeyboardEvent(nint source, ushort key, byte down);
    [DllImport(CG)] private static extern void CGEventPost(uint location, nint evt);
    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static extern void CFRelease(nint value);
    [DllImport("user32")] private static extern void keybd_event(byte key, byte scan, uint flags, nuint info);

    // Only used on disposable CI desktops after successfully claiming F1.
    internal static async Task VerifyNative(Window window)
    {
        int count = 0;
        using (GlobalShortcut.Register(window, () => count++))
        {
            if (OperatingSystem.IsWindows())
            {
                keybd_event(0x70, 0x3b, 0, 0);
                keybd_event(0x70, 0x3b, 2, 0);
            }
            else if (OperatingSystem.IsMacOS())
            {
                foreach (byte state in new byte[] { 1, 0 })
                {
                    var evt = CGEventCreateKeyboardEvent(0, 0x7a, state);
                    if (evt == 0) throw new IOException("Cannot create F1 event");
                    CGEventPost(0, evt);
                    CFRelease(evt);
                }
            }
            await Task.Delay(800);
            if (count != 1) throw new IOException($"Expected one global F1 event, received {count}");
        }
        using var reacquired = GlobalShortcut.Register(window, () => { });
    }
}
