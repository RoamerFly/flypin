using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task<string> RunDesktopCase(string directory, CancellationToken stop)
    {
        string Fixture(string name, int width)
        {
            string path = Path.Combine(directory, name);
            using var bitmap = new SKBitmap(width, 42);
            bitmap.Erase(SKColors.SkyBlue);
            if (name.EndsWith(".tiff")) File.WriteAllBytes(path, RasterExport.Tiff(bitmap));
            else
            {
                using var data = ChatImage.EncodePng(bitmap, width, 42);
                File.WriteAllBytes(path, data.ToArray());
            }
            return path;
        }

        string first = Fixture("首页 01.PNG", 61), second = Fixture("图 02.tiff", 93);
        string video = Path.ChangeExtension(first, ".mp4");
        var files = DesktopActivation.DocumentArguments(["--pin-file", first, second, first], out var pin);
        if (files?.Length != 2 || !pin || OpenAsPins.Read(Portable.Data) ||
            DesktopActivation.DocumentArguments(["--pin-file", first, video], out _) != null ||
            DesktopActivation.DocumentArguments(["--pin-file"], out _) != null ||
            DesktopActivation.DocumentArguments(["--pin-file", "https://example.org/file.png"], out _) != null)
            throw new IOException("Bad pin arguments or first-use preference");

        string scope = "test-" + Guid.NewGuid().ToString("N");
        using var host = new DesktopActivation(scope);
        ListenForActivation(host);
        LoadImage(Fixture("编辑中.png", 110));
        var edited = source;
        rotation = 1;
        async Task Send(string[] paths, bool explicitPin, int count)
        {
            using var client = DesktopActivation.ConnectExisting(scope)!;
            if (await client.ForwardDocuments([video], true) != 2 ||
                await client.ForwardDocuments(paths, explicitPin) != 0)
                throw new IOException("Pin command failed");
            while (openingDocuments || pins.Count < count) await Task.Delay(15, stop);
            if (source != edited || rotation != 1 || documentWindows.Count != 0 ||
                pins.Count != count || pins.Any(p => !p.IsVisible))
                throw new IOException("Editor replaced or invisible pins");
        }
        try
        {
            await Send(files, pin, 2);
            OpenAsPins.Write(Portable.Data, true);
            await Send([second], false, 3);
            if (!pins.Select(p => p.SnapshotSize.Width).SequenceEqual(new[] {61, 93, 93}))
                throw new IOException("Incorrect pin order or size");
            OpenAsPins.Write(Portable.Data, false);
        }
        finally { foreach (var image in pins.ToArray()) image.ExitSession(false); }

        var transfer = await CheckSettingsRecovery(directory, stop);
        return "file pin switch and explicit command, PNG/TIFF, de-duplication, edits retained, " + transfer;
    }
}
