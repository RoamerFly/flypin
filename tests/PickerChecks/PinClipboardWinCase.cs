using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using SkiaSharp;

namespace FlyPin.Desktop;

// DesktopCase.targets links only this case. The writer is a different process
// holding a native clipboard HWND on a disposable GitHub-hosted Windows runner.
public partial class SaveWindow
{
    [DllImport("user32")] private static extern nint GetClipboardOwner();
    [DllImport("user32")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32", EntryPoint = "GetWindowThreadProcessId")]
    private static extern uint ClipboardWindowProcess(nint window, out uint pid);

    internal async Task<string> RunDesktopCase(string directory, CancellationToken stop)
    {
        static string Env(string key) => Environment.GetEnvironmentVariable(key) ?? "";
        string temp = Env("RUNNER_TEMP");
        string route = Path.GetFileName(directory);
        if (!OperatingSystem.IsWindows() || Env("GITHUB_ACTIONS") != "true" ||
            Env("RUNNER_OS") != "Windows" || Env("RUNNER_ENVIRONMENT") != "github-hosted" ||
            !ulong.TryParse(Env("GITHUB_RUN_ID"), out _) || !Path.IsPathFullyQualified(temp) ||
            Path.GetDirectoryName(directory) != Path.Combine(temp, "flypin-pin-session") ||
            Portable.Data != Path.Combine(directory, "env", "data") || pins.Count != 0 ||
            !uint.TryParse(Env("FLYPIN_TEST_OWNER_PID"), out uint writer) || writer == Environment.ProcessId ||
            !uint.TryParse(Env("FLYPIN_TEST_SEQUENCE"), out uint sequence))
            throw new IOException("Requires the hosted Windows clipboard fixture and a private profile");

        void CheckOwner()
        {
            nint owner = GetClipboardOwner();
            if (owner == 0 || ClipboardWindowProcess(owner, out uint pid) == 0 ||
                pid != writer || GetClipboardSequenceNumber() != sequence)
                throw new IOException("Test clipboard owner or sequence changed");
        }

        string root = Path.Combine(temp, "flypin-pin-session", "inputs");
        string image = Path.Combine(root, "半透明 样图.png");
        string[]? files = route switch
        {
            "file" => [image],
            "multi" => [image, Path.Combine(root, "说明.txt")],
            "folder" => [Path.Combine(root, "样例 目录")],
            "alpha" or "text" or "color" => null,
            _ => throw new ArgumentException("Unknown input")
        };
        DesktopTheme.Initialize(Application.Current!);
        try
        {
            CheckOwner();
            await PasteFromClipboard(files == null ? null : root).WaitAsync(stop);
            CheckOwner();
            if (pins.Count != 1) throw new IOException($"Expected one pin, got {pins.Count}");
            var pin = pins[0];
            while (!pin.IsVisible || pin.ClientSize.Width <= 0 || pin.ClientSize.Height <= 0)
                await Task.Delay(20, stop);
            pin.UpdateLayout();
            string result = pin.VerifyWindowsClipboard(route, files);
            CheckOwner();
            return $"F04-29 {route} external Win32 clipboard -> {result}";
        }
        finally { foreach (var pin in pins.ToArray()) pin.ExitSession(false); }
    }
}

internal sealed partial class PinWindow
{
    internal string VerifyWindowsClipboard(string route, string[]? files)
    {
        string[] labels = this.GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.IsEffectivelyVisible && t.Bounds.Width > 0 && t.Bounds.Height > 0)
            .Select(t => t.Text ?? "").ToArray();
        if (route is "alpha" or "file")
        {
            if (bitmap == null || paths != null || original != null || picture?.Source == null ||
                !picture.IsEffectivelyVisible || picture.Bounds.Width <= 0 || picture.Bounds.Height <= 0)
                throw new IOException("Expected a visible image pin");
            using var pixels = SKBitmap.Decode(Png());
            if (pixels is not { Width: 130, Height: 90 })
                throw new IOException("Wrong size or a thumbnail was used in place of the image");
            if (pixels.GetPixel(0, 0).Alpha != 0 || pixels.GetPixel(70, 55).Alpha != 128 ||
                pixels.GetPixel(129, 89) != new SKColor(16, 112, 192, 255))
                throw new IOException($"Wrong pin pixels, alpha samples {pixels.GetPixel(0,0).Alpha} and {pixels.GetPixel(70,55).Alpha}");
            return "image 130x90 alpha=0,128,255";
        }
        if (route is "multi" or "folder")
        {
            if (files == null || paths == null || !paths.SequenceEqual(files) || original != null ||
                !labels.Contains("文件贴图") || !files.All(path => labels.Contains(Path.GetFileName(path))) ||
                (route == "folder" && !labels.Contains("文件夹")))
                throw new IOException("Incorrect file card, order or directory type");
            return $"files count={files.Length} ordered names and file types";
        }
        bool color = route == "color";
        string expected = color ? "#147FC2" : "FlyPin 清单\n第二行";
        if (paths != null || original?.ReplaceLineEndings("\n") != expected ||
            !labels.Contains(color ? "颜色贴图" : "文字贴图") ||
            !labels.Any(s => s.ReplaceLineEndings("\n") == expected) ||
            this.GetVisualDescendants().OfType<ColorSwatch>().Any(c => c.IsEffectivelyVisible) != color)
            throw new IOException("Incorrect card type, color swatch or text");
        return color ? "color with swatch" : "text with two lines";
    }
}
