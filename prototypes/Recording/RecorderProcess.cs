using System.Diagnostics;
using System.Globalization;

internal sealed class OutputVolumeFullException() : IOException("录制输出卷已满。");

// Linux test backend. The recorders must stop even on SIGKILL of the client.
internal static class RecorderProcess
{
    internal static string BundledEncoder => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..",
        "bin", OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg"));

    internal static string Encoder => File.Exists(BundledEncoder) ? BundledEncoder :
        OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("FLYPIN_XVFB_TEST") == "1"
            ? "ffmpeg" : throw new FileNotFoundException("缺少 env/bin 中的 FFmpeg 组件。");

    internal static Process Start(ProcessStartInfo info)
    {
        // PR_SET_PDEATHSIG follows the creating thread. Keep it alive even if
        // the async caller gives its thread back to the pool.
        var started = new TaskCompletionSource<Process>(TaskCreationOptions.RunContinuationsAsynchronously);
        var owner = new Thread(() =>
        {
            try
            {
                string guard = Path.Combine(Path.GetDirectoryName(BundledEncoder)!, "flypin-capture-guard");
                string parent = Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
                // Standalone development builds can still use the host utility.
                bool bundled = File.Exists(guard) && Path.IsPathFullyQualified(info.FileName);
                string[] prefix = bundled ? [parent, info.FileName] :
                    ["--pdeathsig", "KILL", "/bin/sh", "-c",
                     """[ "$PPID" = "$1" ] || exit 125; shift; exec "$@" """,
                     "flypin", parent, info.FileName];
                info.FileName = bundled ? guard : "setpriv";
                for (int i = 0; i < prefix.Length; i++) info.ArgumentList.Insert(i, prefix[i]);
                var process = Process.Start(info) ?? throw new IOException("Recorder launch failed");
                using var lifetime = Process.GetProcessById(process.Id);
                started.SetResult(process);
                lifetime.WaitForExit();
            }
            catch (Exception error) { started.TrySetException(error); }
        }) { IsBackground = true };
        owner.Start();
        return started.Task.GetAwaiter().GetResult();
    }

    // Total duration is unbounded. Only abandon a stalled writer.
    internal static async Task WaitForOutput(Process process, string path)
    {
        var exited = process.WaitForExitAsync();
        var lastChange = Stopwatch.StartNew();
        long previous = -1;
        while (!exited.IsCompleted)
        {
            if (await Task.WhenAny(exited, Task.Delay(1000)) == exited) break;
            var file = new FileInfo(path);
            long length = file.Exists ? file.Length : 0;
            if (length != previous)
            {
                previous = length;
                lastChange.Restart();
            }
            else if (lastChange.Elapsed > TimeSpan.FromSeconds(60))
                throw new TimeoutException("Recorder output stalled");
        }
        await exited;
        // Check before the caller deletes the partial output and frees its blocks.
        if (process.ExitCode != 0)
        {
            long free;
            try
            {
                string location = Path.GetDirectoryName(Path.GetFullPath(path))!;
                free = new DriveInfo(OperatingSystem.IsWindows() ? Path.GetPathRoot(location)! : location).AvailableFreeSpace;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return; // Leave the encoder failure to the caller if volume info is unavailable.
            }
            if (free == 0) throw new OutputVolumeFullException();
        }
    }
}
