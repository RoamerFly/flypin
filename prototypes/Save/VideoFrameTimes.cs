using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace FlyPin.Desktop;

// Packet presentation order, followed by the exclusive end of the last frame.
// Only index short local clips. A partial table would silently truncate exports.
internal sealed class VideoFrameTimes(double[] boundaries)
{
    private const int Limit = 54_000;
    internal int Count => boundaries.Length - 1;
    internal double Duration => boundaries[^1];
    internal double At(int index) => boundaries[index];
    internal bool Variable
    {
        get
        {
            double step = boundaries[1] - boundaries[0];
            for (int i = 1; i < Count; i++)
                if (Math.Abs(boundaries[i + 1] - boundaries[i] - step) > .001) return true;
            return false;
        }
    }

    internal int Nearest(double seconds)
    {
        int index = Array.BinarySearch(boundaries, seconds);
        if (index >= 0) return index;
        int next = ~index;
        if (next == 0) return 0;
        if (next > Count) return Count;
        return seconds - boundaries[next - 1] <= boundaries[next] - seconds ? next - 1 : next;
    }

    internal static async Task<VideoFrameTimes?> TryRead(string tool, string path, bool webm,
        double? fps, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            if (new FileInfo(path).Length > 256L * 1024 * 1024) return null;
            var start = new ProcessStartInfo(tool) {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                ArgumentList = {
                    "-hide_banner", "-nostdin", "-nostats", "-loglevel", "quiet", "-xerror", "-max_alloc", "268435456",
                    "-protocol_whitelist", "file", "-f", webm ? "matroska" : "mov", "-i", path,
                    "-map", "0:V:0", "-an", "-sn", "-dn", "-c:v", "copy", "-copytb", "1",
                    "-avoid_negative_ts", "disabled", "-frames:v", (Limit + 1).ToString(CultureInfo.InvariantCulture),
                    "-f", "framecrc", "pipe:1"
                }
            };
            start.Environment.Remove("FFREPORT");
            using var child = new Process { StartInfo = start };
            if (!child.Start()) return null;
            using var stop = timeout.Token.Register(() => VideoPreview.Stop(child));
            try
            {
                var times = await Parse(child.StandardOutput.BaseStream, fps, timeout.Token).ConfigureAwait(false);
                if (times == null) return null;
                await child.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                return child.ExitCode == 0 ? times : null;
            }
            finally { VideoPreview.Stop(child); }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or Win32Exception or UnauthorizedAccessException)
        {
            cancel.ThrowIfCancellationRequested();
            return null;
        }
    }

    internal static async Task<VideoFrameTimes?> Parse(Stream stream, double? fps, CancellationToken token)
    {
        // Inspect only bounded ASCII framecrc lines. Columns are stream, DTS,
        // PTS, packet duration, size, CRC. B frames can arrive out of order.
        var packets = new List<(long Pts, long Duration)>();
        double tick = 0;
        var buffer = new byte[16384];
        var line = new byte[1024];
        int used = 0, total = 0;
        while (true)
        {
            int read = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
            if (read == 0) break;
            total += read;
            if (total > 8 * 1024 * 1024) return null;
            for (int i = 0; i < read; i++)
            {
                if (buffer[i] != '\n')
                {
                    if (used == line.Length) return null;
                    line[used++] = buffer[i];
                    continue;
                }
                string text = Encoding.ASCII.GetString(line, 0, used).Trim();
                used = 0;
                if (text.StartsWith("#tb 0:", StringComparison.Ordinal))
                {
                    string[] parts = text[6..].Split('/');
                    if (tick != 0 || parts.Length != 2 ||
                        !int.TryParse(parts[0], CultureInfo.InvariantCulture, out int num) || num <= 0 ||
                        !int.TryParse(parts[1], CultureInfo.InvariantCulture, out int den) || den <= 0) return null;
                    tick = (double)num / den;
                }
                if (text.Length == 0 || text[0] == '#') continue;
                string[] fields = text.Split(',', 6, StringSplitOptions.TrimEntries);
                if (tick == 0 || fields.Length != 6 || fields[0] != "0" || packets.Count >= Limit ||
                    !long.TryParse(fields[2], CultureInfo.InvariantCulture, out long pts) || pts < 0 ||
                    !long.TryParse(fields[3], CultureInfo.InvariantCulture, out long duration) || duration < 0 ||
                    pts * tick > 1800) return null;
                packets.Add((pts, duration));
            }
        }
        if (used != 0 || packets.Count == 0) return null;
        packets.Sort();
        var result = new double[packets.Count + 1];
        for (int i = 0; i < packets.Count; i++)
        {
            result[i] = packets[i].Pts * tick;
            if (i != 0 && result[i] - result[i - 1] < .000001) return null;
        }
        double tail = packets[^1].Duration * tick;
        if (tail == 0 && fps is > 0) tail = 1 / fps.Value;
        if (tail == 0 && packets.Count > 1) tail = result[^2] - result[^3];
        result[^1] = result[^2] + tail;
        if (tail < .000001 || result[^1] > 1800) return null;
        return new VideoFrameTimes(result);
    }
}
