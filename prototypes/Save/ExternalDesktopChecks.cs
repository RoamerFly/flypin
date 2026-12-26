using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // Native CI clients report their own input and foreground state. Never
    // send test events to a user desktop or rely on FlyPin's focus flag alone.
    internal async Task VerifyExternalDesktop(string folder)
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS()))
            throw new InvalidOperationException("Expected a disposable Windows or Mac desktop");
        var filename = OperatingSystem.IsWindows() ? "PinTarget.exe" : "PinTarget";
        var launch = new ProcessStartInfo(Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP")!, filename))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardInput = true
        };
        void Trace(string message)
        {
            Console.WriteLine(message);
            File.AppendAllText(Path.Combine(folder, "external.txt"), message + Environment.NewLine);
        }
        Hide();
        using var target = Process.Start(launch) ?? throw new IOException("Cannot start native receiver");
        target.StandardInput.AutoFlush = true;
        nint number = 0;
        async Task State(int expected, bool active)
        {
            await target.StandardInput.WriteLineAsync("state");
            string[] data = (await target.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10)) ?? "").Split(' ');
            Trace("Native receiver PID/window/presses/foreground: " + string.Join(" ", data));
            if (data.Length != 4 || int.Parse(data[0]) != target.Id || int.Parse(data[2]) != expected ||
                (active && data[3] != "1")) throw new IOException("Unexpected receiver state");
            var id = nint.Parse(data[1]);
            if (id <= 0 || (number != 0 && number != id)) throw new IOException("Receiver window changed");
            number = id;
        }
        async Task WaitFor(Func<bool> predicate, string phase)
        {
            for (int i = 0; i < 150; i++)
            {
                if (predicate()) return;
                await Task.Delay(100);
            }
            throw new IOException($"Timeout {phase}: visible={IsVisible}, active={IsActive}, capturing={capturing}, message={Message.Text}");
        }
        try
        {
            await State(0, false);
            await Task.Delay(600);
            PinCurrent(null, new RoutedEventArgs());
            var pin = pins.Single();
            int hits = 0;
            pin.AddHandler(InputElement.PointerPressedEvent, (_, _) => hits++, RoutingStrategies.Tunnel);
            pin.Activate();
            await Task.Delay(800);
            var point = OperatingSystem.IsMacOS() ? await MacPointer.VisibleSample(pin)
                : pin.PointToScreen(new Point(pin.Bounds.Width * .4, pin.Bounds.Height * .4));
            async Task Press(int expectedHits, int external, bool through)
            {
                await Task.Delay(450);
                await ShortcutChecks.ClickFixture(point, through ? number : pin.TryGetPlatformHandle()!.Handle, through);
                await State(external, through);
                if (hits != expectedHits) throw new IOException($"Expected {expectedHits} pin presses, got {hits}");
            }
            await Press(1, 0, false);
            pin.PassThrough();
            if (pin.IsHitTestVisible) throw new IOException("Pass-through not enabled");
            await Press(1, 1, true);
            pin.Recover(0);
            await Press(2, 1, false);
            Trace("PASS cross-process clicks pin / native app / pin");
            pin.Close();

            GlobalF1.IsChecked = true;
            if (shortcut == null) throw new IOException("F1 registration failed: " + Message.Text);
            if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime lifetime)
                throw new IOException("Expected a desktop lifetime");
            var original = source;
            int clicks = 1;
            foreach (bool cancel in new[] { true, false })
            {
                // Hide only the editor, leaving the external client as the foreground application.
                Hide();
                await Task.Delay(500);
                await ShortcutChecks.ClickFixture(point, number, true);
                await State(++clicks, true);
                ShortcutChecks.TestKey(0x70, 0x3b, 0x7a);
                await WaitFor(() => lifetime.Windows.Any(w => w.Content is RegionPicker && w.IsActive), "foreground F1 picker");
                await Task.Delay(650);
                var picker = lifetime.Windows.Single(w => w.Content is RegionPicker);
                Trace($"Picker active={picker.IsActive} position={picker.Position} bounds={picker.Bounds} state={picker.WindowState} focus={picker.IsKeyboardFocusWithin}");
                if (!picker.IsActive) throw new IOException("Picker lost activation");
                picker.KeyDown += (_, key) => Trace("Picker received " + key.Key);
                if (cancel) ShortcutChecks.TestKey(0x1b, 0x01, 0x35);
                else ShortcutChecks.TestKey(0x0d, 0x1c, 0x24);
                await WaitFor(() => !capturing && IsVisible, "return from picker");
                if (cancel)
                {
                    if (source != original) throw new IOException("Escape changed editor content");
                    Trace("PASS foreign foreground F1 and Escape preserved original");
                }
            }
            if (source == null || source == original || source.Width < 640 || source.Height < 360)
                throw new IOException("No fresh screen capture");
            for (int y = 4; y <= 6; y++)
            for (int x = 4; x <= 6; x++)
            {
                var color = source.GetPixel(source.Width*x/10, source.Height*y/10);
                if (Math.Abs(color.Red-215) > 24 || Math.Abs(color.Green-35) > 24 ||
                    Math.Abs(color.Blue-170) > 24 || color.Alpha != 255)
                    throw new IOException($"Unexpected foreground color at {x},{y}: {color}");
            }
            Folder.Text = folder;
            Format.SelectedIndex = 0;
            Stem.Text = "foreground";
            WriteImage();
            Trace($"PASS foreign foreground F1 and Enter captured native target {source.Width}x{source.Height}");
        }
        finally
        {
            GlobalF1.IsChecked = false;
            if (!target.HasExited)
            {
                target.StandardInput.Close();
                try { await target.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(4)); }
                catch (TimeoutException) { target.Kill(); await target.WaitForExitAsync(); }
            }
        }
    }
}
