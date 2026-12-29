using System.Diagnostics;
using System.Text;
using SkiaSharp;

namespace FlyPin.Desktop;

internal static partial class OfflineOcr
{
    // Keep OCR scratch files out of saved history and signed app bundles.
    // Managed installations retain their existing per-profile directory.
    internal static string TemporaryRoot(bool create = false) => !PortableLaunch.Managed
        ? Portable.Workspace("temp", create) : Path.Combine(Portable.Data, "temp");
#if CLASSIC_NATIVE
    internal static Action<ProcessStartInfo>? InspectWorkspaceStart { get; set; }
#endif

    private static async Task<string> ReadPart(SKImage image, int rotation, CancellationToken cancel, double scale, string? mode = null, Action<TableLayout>? table = null)
    {
        var env = Path.Combine(AppContext.BaseDirectory, "env");
        var node = Path.Combine(env, "bin", OperatingSystem.IsWindows() ? "node.exe" : "node");
        var worker = Path.Combine(env, "ocr", "ocr.cjs");
        foreach (var path in new[] {node, worker, Path.Combine(env, "ocr", "tesseract-core-lstm.js"),
                     Path.Combine(env, "ocr", "tesseract-core-lstm.wasm"),
                     Path.Combine(env, "ocr", "models", "chi_sim.traineddata"),
                     Path.Combine(env, "ocr", "models", "eng.traineddata")})
            if (!File.Exists(path))
                throw new IOException($"缺少文字识别组件 {Path.GetRelativePath(env, path)}，请修复安装或重新完整解压。");

        string temp = TemporaryRoot(create: true);
        string folder = Path.Combine(temp, "ocr-" + Guid.NewGuid().ToString("N"));
        string input = Path.Combine(folder, "input.png"), original = Path.Combine(folder, "original.png");
        string cells = Path.Combine(folder, "cells.json");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var token = timeout.Token;
        void Write(string path, double factor)
        {
            token.ThrowIfCancellationRequested();
            int w = Math.Max(1, (int)(image.Width * factor)), h = Math.Max(1, (int)(image.Height * factor));
            using var bitmap = rotation % 2 == 0 ? new SKBitmap(w, h) : new SKBitmap(h, w);
            using var canvas = new SKCanvas(bitmap);
            canvas.Clear(SKColors.White);
            canvas.Translate(bitmap.Width / 2f, bitmap.Height / 2f);
            canvas.RotateDegrees(rotation * 90);
            canvas.DrawImage(image, new SKRect(-w / 2f, -h / 2f, w / 2f, h / 2f),
                factor == 1 ? new SKSamplingOptions(SKFilterMode.Nearest) : new SKSamplingOptions(SKCubicResampler.Mitchell));
            canvas.Flush();
            if (table != null)
            {
                var layout = TableGrid.Locate(bitmap.Width, bitmap.Height, bitmap.GetPixels(), bitmap.RowBytes);
                File.WriteAllText(cells, layout.OcrBounds());
                table(layout);
            }
            using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            using var file = File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            png.SaveTo(file);
        }
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(folder);
        else Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            await Task.Run(() => {
                Write(input, scale);
                if (table == null && scale > 1) Write(original, 1);
            }, token);
            var start = new ProcessStartInfo(node) {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = env,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            start.Environment.Remove("NODE_OPTIONS");
            start.Environment.Remove("NODE_PATH");
            if (!PortableLaunch.Managed || !OperatingSystem.IsWindows())
            {
                start.Environment["TEMP"] = temp;
                start.Environment["TMP"] = temp;
                if (!OperatingSystem.IsWindows()) start.Environment["TMPDIR"] = folder;
            }
            start.ArgumentList.Add(worker);
            start.ArgumentList.Add(input);
            if (table != null) start.ArgumentList.Add(cells);
            else if (scale > 1 || mode != null)
            {
                start.ArgumentList.Add("");
                start.ArgumentList.Add(scale > 1 ? original : "");
                if (mode != null) start.ArgumentList.Add(mode);
            }
#if CLASSIC_NATIVE
            InspectWorkspaceStart?.Invoke(start);
#endif
            token.ThrowIfCancellationRequested();
            using var child = Process.Start(start) ?? throw new IOException("无法启动离线文字识别。");
            var output = child.StandardOutput.ReadToEndAsync();
            var error = child.StandardError.ReadToEndAsync();
            try { await child.WaitForExitAsync(token); }
            catch (OperationCanceledException)
            {
                if (!child.HasExited) child.Kill(true);
                await child.WaitForExitAsync();
                throw;
            }
            await Task.WhenAll(output, error);
            if (child.ExitCode != 0) throw new IOException("离线识别失败，请检查识别引擎和中英文模型。");
            return (await output).Trim();
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            throw new IOException("识别超时，请缩小选区重试。");
        }
        finally
        {
            File.Delete(cells);
            File.Delete(input);
            File.Delete(original);
            Directory.Delete(folder);
        }
    }
}
