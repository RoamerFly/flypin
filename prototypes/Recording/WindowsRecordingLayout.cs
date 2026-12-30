using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

// GDI may still deliver packets from the old DC while Windows is changing
// the display mode. A WM_DISPLAYCHANGE on the UI thread and FFmpeg's final
// frame count both arrive too late to identify that boundary.
internal sealed class WindowsRecordingLayout(string pending)
{
    private readonly Monitor[]? initial = ReadMonitors();
    private bool changed;
    private int reported, confirmed;

    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds { public int Left, Top, Right, Bottom; }
    private readonly record struct Monitor(nint Id, int X, int Y, int Right, int Bottom);
    private delegate bool Visit(nint monitor, nint dc, ref Bounds bounds, nint state);
    [DllImport("user32")] private static extern bool EnumDisplayMonitors(nint dc, nint clip, Visit visit, nint data);

    private static Monitor[]? ReadMonitors()
    {
        var items = new List<Monitor>();
        bool Add(nint monitor, nint dc, ref Bounds bounds, nint state)
        {
            items.Add(new(monitor,bounds.Left,bounds.Top,bounds.Right,bounds.Bottom));
            return true;
        }
        return EnumDisplayMonitors(0,0,Add,0) && items.Count > 0 ? items.OrderBy(m=>m.Id).ToArray() : null;
    }

    private bool Stable() => !changed && initial != null &&
        ReadMonitors() is { } current && initial.SequenceEqual(current);

    // The progress reader is the sole writer. Require a second observation
    // of the same desktop before trusting a batch, even if delivery of the
    // next progress line is delayed until FFmpeg drains at pause.
    internal void Progress(int frames)
    {
        if (!Stable()) { changed = true; return; }
        if (frames <= reported) return;
        confirmed = reported;
        reported = frames;
    }

    // Only called after the progress pipe has drained and the encoder has
    // exited. An ordinary pause keeps the entire final count, as before.
    internal async Task<int> Finish(int frames)
    {
        if (Stable()) return frames;
        if (confirmed == 0)
        {
            // Do not let recovery publish an unconfirmed first frame. The
            // path is this worker's new pending slot, never a sealed clip.
            if (File.Exists(pending)) File.Delete(pending);
            return 0;
        }
        if (confirmed >= frames) return frames;
        string target = Path.Combine(Path.GetDirectoryName(pending)!, Guid.NewGuid().ToString("N")+".layout.mkv");
        var info = new ProcessStartInfo(RecorderProcess.Encoder)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            ArgumentList = { "-nostdin", "-n", "-v", "error", "-xerror", "-nostats", "-progress", "pipe:1",
                "-protocol_whitelist", "file", "-f", "matroska", "-i", pending,
                "-map", "0:v:0", "-map", "0:a:0?", "-c", "copy",
                "-frames:v", confirmed.ToString(CultureInfo.InvariantCulture), target }
        };
        // Remux only the affected fragment. SealAsync aligns the PCM track
        // with the retained frame count and flushes the result before rename.
        using var process = Process.Start(info) ?? throw new IOException("Cannot trim interrupted display capture");
        try
        {
            var progress = process.StandardOutput.ReadToEndAsync();
            await RecorderProcess.WaitForOutput(process,target);
            string? last = (await progress).Split('\n').LastOrDefault(line=>line.StartsWith("frame="));
            if (process.ExitCode != 0 || last == null || !int.TryParse(last[6..],out int actual) ||
                actual != confirmed || new FileInfo(target).Length == 0)
                throw new IOException("Cannot confirm recording boundary after display change");
            File.Move(target,pending,overwrite:true);
            return confirmed;
        }
        finally
        {
            if (!process.HasExited) { process.Kill(); process.WaitForExit(); }
            if (File.Exists(target)) File.Delete(target);
        }
    }
}
