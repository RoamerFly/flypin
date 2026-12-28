using System.Diagnostics;
using Avalonia.Input.Platform;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using SkiaSharp;
using Avalonia.Platform.Storage;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // A separate desktop process must decode the public clipboard representation.
    // Only compare the known fixture pixels. Never persist clipboard contents.
    internal async Task CheckClipboard()
    {
        Activate();
        for (int i = 0; i < 16; i++)
        {
            await Task.Delay(200);
            using var read = await Clipboard!.TryGetBitmapAsync();
            if (read == null) continue;
            using var stream = new MemoryStream();
            read.Save(stream, new PngBitmapEncoderOptions());
            using var pixels = SKBitmap.Decode(stream.ToArray());
            if (pixels.Width != 640 || pixels.Height != 320 ||
                pixels.GetPixel(80, 80) != new SKColor(240, 10, 20) ||
                pixels.GetPixel(480, 80) != new SKColor(25, 50, 225) ||
                pixels.GetPixel(480, 240).Alpha != 0 || pixels.GetPixel(80, 240).Alpha != 128)
                throw new IOException("Clipboard dimensions, channels or alpha changed");
            return;
        }
        if (OperatingSystem.IsLinux())
        {
            var raw = await Clipboard!.TryGetValueAsync(DataFormat.CreateBytesPlatformFormat("image/png"));
            Console.WriteLine($"Clipboard PNG payload length {raw?.Length}");
        }
        throw new IOException($"No bitmap received from pin, reader active={IsActive}");
    }

    internal async Task VerifyPins(string output)
    {
        var store = Path.Combine(Portable.Data, "pin-prototype");
        bool nested = OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true"
            && Environment.GetEnvironmentVariable("FLYPIN_POINTER_HOST") != null;
        bool checkClicks = Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" &&
            (nested || OperatingSystem.IsMacOS() || OperatingSystem.IsWindows());
        int hits = 0, underneath = 0;
        Window? receiver = null;
        if (checkClicks)
        {
            receiver = new Window { WindowStartupLocation = WindowStartupLocation.CenterScreen,
                Width = 680, Height = 380, WindowDecorations = WindowDecorations.None,
                Content = new Border { Background = Avalonia.Media.Brushes.DarkGreen } };
            receiver.AddHandler(InputElement.PointerPressedEvent, (_, _) => underneath++, RoutingStrategies.Tunnel);
            if (nested) receiver.WindowState = WindowState.Maximized;
            receiver.Show();
            await Task.Delay(500);
        }
        PinCurrent(null, new RoutedEventArgs());
        await Task.Delay(500);
        var pin = pins.Single();
        Console.WriteLine("Pin handle " + pin.TryGetPlatformHandle()?.HandleDescriptor);
        var point = pin.PointToScreen(new Point(pin.Bounds.Width * .4, pin.Bounds.Height * .4));
        if (receiver != null)
        {
            pin.Activate();
            for (int n = 0; n < 20 && !pin.IsActive; n++) await Task.Delay(100);
            if (OperatingSystem.IsMacOS()) point = await MacPointer.VisibleSample(pin);
            Console.WriteLine($"Test click {point} pin={pin.Position} scale={pin.RenderScaling} active={pin.IsActive}");
            pin.AddHandler(InputElement.PointerPressedEvent, (_, _) => hits++, RoutingStrategies.Tunnel);
            if (nested)
                point = await WaylandClicks.Find(pin);
            else if (!new Rect(receiver.Bounds.Size).Contains(receiver.PointToClient(point)))
                throw new IOException("Receiver not below pin");
            if (nested) await WaylandClicks.Click();
            else await ShortcutChecks.ClickFixture(point, pin.TryGetPlatformHandle()!.Handle);
            if (hits != 1 || underneath != 0) throw new IOException($"Initial hit {hits}/{underneath}");
            if (nested) await WaylandClicks.Visible("initial");
        }
        pin.PassThrough();
        if (pin.IsHitTestVisible) throw new IOException("Pin pass-through failed: " + Message.Text);
        await Task.Delay(350);
        if (receiver != null)
        {
            if (nested) await WaylandClicks.Click();
            else await ShortcutChecks.ClickFixture(point, receiver.TryGetPlatformHandle()!.Handle);
            if (hits != 1 || underneath != 1) throw new IOException($"Pass-through hit {hits}/{underneath}");
            if (nested) await WaylandClicks.Visible("after-through-click");
        }
        pin.Recover(0);
        await Task.Delay(350);
        if (!pin.IsHitTestVisible || !pin.Topmost || !pin.IsVisible) throw new IOException("Pin not interactive");
        if (receiver != null)
        {
            if (nested) await WaylandClicks.Click();
            else await ShortcutChecks.ClickFixture(point, pin.TryGetPlatformHandle()!.Handle);
            if (hits != 2 || underneath != 1) throw new IOException($"Restored hit {hits}/{underneath}");
            Console.WriteLine("PASS desktop click targets pin / receiver / pin");
            if (nested)
            {
                await WaylandClicks.Visible("recovered");
                await WaylandClicks.Drag(pin, point);
            }
            receiver.Close();
        }
        Console.WriteLine("PASS pin input setting and recovery");
        pin.TogglePersistence();
        pin.ExitSession();
        RestorePins();
        await Task.Delay(500);
        pin = pins.Single();
        pin.Activate();
        await Task.Delay(300);
        Console.WriteLine($"Pin sender active={pin.IsActive}");
        await WithSeat(pin, pin.CopyBitmap);
        if (Environment.GetEnvironmentVariable("FLYPIN_TEST_SEAT") != null &&
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true")
        {
            // Check a native Wayland client before another Avalonia client.
            var info = new ProcessStartInfo("wl-paste", "--no-newline --type image/png")
                { UseShellExecute = false, RedirectStandardOutput = true };
            using var external = Process.Start(info) ?? throw new IOException("No native reader");
            using var data = new MemoryStream();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            await external.StandardOutput.BaseStream.CopyToAsync(data, timeout.Token);
            await external.WaitForExitAsync(timeout.Token);
            Console.WriteLine($"Wayland native paste bytes={data.Length} exit={external.ExitCode}");
            if (data.Length == 0) throw new IOException("Native client received empty PNG");
            using var image = SKBitmap.Decode(data.ToArray());
            Console.WriteLine($"Native PNG reader exit={external.ExitCode} bytes={data.Length} width={image?.Width}");
            if (external.ExitCode != 0 || image?.Width != 640 || image.Height != 320)
                throw new IOException("Native Wayland client did not receive a complete bitmap");
        }
        await ProbeChild(output, "pin");
        await ProbeChild(output, "pin");
        Console.WriteLine("PASS two independent bitmap pastes");
        Activate();
        await Task.Delay(400);
        string folder = Directory.CreateDirectory(Path.Combine(output, "文件 目录")).FullName;
        var files = new List<IStorageItem>();
        foreach (string name in new[] { "样图 一.png", "文档.txt", "样图 二.png" })
        {
            string path = Path.Combine(folder, name);
            if (name.EndsWith(".txt")) File.WriteAllText(path, "skip");
            else
            {
                using var image = new SKBitmap(files.Count == 0 ? 96 : 112, 58);
                image.Erase(SKColors.Teal);
                using var bytes = image.Encode(SKEncodedImageFormat.Png, 100);
                File.WriteAllBytes(path, bytes.ToArray());
            }
            files.Add(await StorageProvider.TryGetFileFromPathAsync(new Uri(path)) ?? throw new IOException("Missing fixture file"));
        }
        Console.WriteLine($"File sender active={IsActive}");
        if (PinInput.IsGnomeWayland(this))
        {
            var uris = string.Concat(files.Select(item => item.Path.AbsoluteUri + "\r\n"));
            await GnomeClipboard.Publish("text/uri-list", System.Text.Encoding.UTF8.GetBytes(uris));
        }
        else await WithSeat(pin.IsActive ? pin : this, () => Clipboard!.SetFilesAsync(files));
        await ProbeChild(output, "files");
        Console.WriteLine("PASS external file list, two pins and skipped text file");
        pin.Close();
        if (pins.Count != 0 || Directory.EnumerateFiles(store).Any())
            throw new IOException("Closed pin left saved data");
        Console.WriteLine("PASS pin restore, cross-process clipboard RGBA and snapshot cleanup");
        if (nested)
        {
            Hide();
            try
            {
                await WaylandClicks.CrossApplication(() => {
                    PinCurrent(null, new RoutedEventArgs());
                    return pins.Single();
                });
            }
            finally { Show(); Activate(); }
            await Task.Delay(400);
        }
    }

    internal async Task CheckFiles(string output)
    {
        Activate();
        await Task.Delay(500);
        await PasteFromClipboard(Path.Combine(Path.GetDirectoryName(output)!, "文件 目录"));
        var card = pins.Single();
        if (card.FilePaths is not { } paths || !paths.Select(Path.GetFileName).SequenceEqual(new[] { "样图 一.png", "文档.txt", "样图 二.png" }))
            throw new IOException("Clipboard file order changed");
        await ExpandImages(paths.ToArray());
        card.Close();
        if (!pins.Select(p => p.SnapshotSize.Width).SequenceEqual(new[] { 96, 112 }))
            throw new IOException($"File list created {pins.Count} pins");
    }

    private static async Task WithSeat(Window sender, Func<Task> action)
    {
        string? seat = Environment.GetEnvironmentVariable("FLYPIN_TEST_SEAT");
        if (string.IsNullOrEmpty(seat) || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
        {
            await action();
            return;
        }
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async void Handle(object? _, KeyEventArgs e)
        {
            if (e.Key != Key.F9) return;
            e.Handled = true;
            try { await action(); ready.TrySetResult(); }
            catch (Exception ex) { ready.TrySetException(ex); }
        }
        sender.KeyDown += Handle;
        try
        {
            var info = new ProcessStartInfo("xdotool", "key F9") { UseShellExecute = false };
            info.Environment["DISPLAY"] = seat;
            using var key = Process.Start(info) ?? throw new IOException("No test input");
            await key.WaitForExitAsync();
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Console.WriteLine("PASS clipboard send from keyboard event");
        }
        finally { sender.KeyDown -= Handle; }
    }

    private static async Task ProbeChild(string output, string mode)
    {
        var reader = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        if (Path.GetFileNameWithoutExtension(reader.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            reader.ArgumentList.Add(typeof(Program).Assembly.Location);
        string probe = Path.Combine(output, "reader-" + mode + "-" + Guid.NewGuid().ToString("N"));
        reader.ArgumentList.Add("--clipboard-smoke");
        reader.ArgumentList.Add(mode);
        reader.ArgumentList.Add(probe);
        using var client = Process.Start(reader) ?? throw new IOException("Clipboard reader failed to start");
        await client.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(16));
        if (client.ExitCode != 0)
        {
            var log = Path.Combine(probe, "failure.txt");
            throw new IOException(File.Exists(log) ? File.ReadAllText(log) : "Clipboard reader exited with error");
        }
    }
}
