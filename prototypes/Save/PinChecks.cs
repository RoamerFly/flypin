using System.Diagnostics;
using Avalonia.Input.Platform;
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
        throw new IOException($"No bitmap received from pin, reader active={IsActive}");
    }

    internal async Task VerifyPins(string output)
    {
        var store = Path.Combine(Portable.Data, "pin-prototype");
        PinCurrent(null, new RoutedEventArgs());
        await Task.Delay(500);
        var pin = pins.Single();
        Console.WriteLine("Pin handle " + pin.TryGetPlatformHandle()?.HandleDescriptor);
        pin.PassThrough();
        if (pin.IsHitTestVisible) throw new IOException("Pin pass-through failed: " + Message.Text);
        await Task.Delay(350);
        pin.Recover(0);
        await Task.Delay(350);
        if (!pin.IsHitTestVisible || !pin.Topmost || !pin.IsVisible) throw new IOException("Pin not interactive");
        Console.WriteLine("PASS pin input setting and recovery");
        pin.TogglePersistence();
        pin.ExitSession();
        RestorePins();
        await Task.Delay(500);
        pin = pins.Single();
        pin.Activate();
        await Task.Delay(300);
        Console.WriteLine($"Pin sender active={pin.IsActive}");
        await pin.CopyBitmap();
        await ProbeChild(output, "pin");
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
        await Clipboard!.SetFilesAsync(files);
        await ProbeChild(output, "files");
        Console.WriteLine("PASS external file list, two pins and skipped text file");
        pin.Close();
        if (pins.Count != 0 || Directory.EnumerateFiles(store).Any())
            throw new IOException("Closed pin left saved data");
        Console.WriteLine("PASS pin restore, cross-process clipboard RGBA and snapshot cleanup");
    }

    internal async Task CheckFiles(string output)
    {
        Activate();
        await Task.Delay(500);
        await PasteFromClipboard(Path.Combine(Path.GetDirectoryName(output)!, "文件 目录"));
        if (!pins.Select(p => p.SnapshotSize.Width).Order().SequenceEqual(new[] { 96, 112 }))
            throw new IOException($"File list created {pins.Count} pins");
    }

    private static async Task ProbeChild(string output, string mode)
    {
        var reader = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        if (Path.GetFileNameWithoutExtension(reader.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            reader.ArgumentList.Add(typeof(Program).Assembly.Location);
        string probe = Path.Combine(output, "reader-" + mode);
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
