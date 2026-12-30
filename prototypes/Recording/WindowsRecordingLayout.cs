using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

// GDI may still deliver packets from the old DC while Windows is changing
// the display mode. A WM_DISPLAYCHANGE on the UI thread and FFmpeg's final
// frame count both arrive too late to identify that boundary.
internal sealed class WindowsRecordingLayout
{
    private readonly string pending;
    private readonly Func<Monitor[]?> read;
    private Monitor[]? initial;
    private bool changed;
    private int reported, confirmed;

    internal WindowsRecordingLayout(string pending, Func<Monitor[]?>? probe = null)
    {
        this.pending = pending;
        read = probe ?? ReadMonitors;
        Observe();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
    private struct Details
    {
        public int Size;
        public Bounds Monitor, Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst=32)] public string Device;
    }
    // Public DEVMODEW display fields only. No driver-private buffer.
    [StructLayout(LayoutKind.Explicit, Size=220)]
    private struct Mode
    {
        [FieldOffset(68)] public ushort Size;
        [FieldOffset(76)] public int X;
        [FieldOffset(80)] public int Y;
        [FieldOffset(84)] public uint Orientation;
        [FieldOffset(172)] public int Width;
        [FieldOffset(176)] public int Height;
    }
    internal readonly record struct Monitor(string Device, int X, int Y, int Width, int Height, uint Orientation);
    private delegate bool Visit(nint monitor, nint dc, ref Bounds bounds, nint state);
    [DllImport("user32")] private static extern bool EnumDisplayMonitors(nint dc, nint clip, Visit visit, nint data);
    [DllImport("user32", CharSet=CharSet.Unicode)] private static extern bool GetMonitorInfo(nint monitor, ref Details details);
    [DllImport("user32", CharSet=CharSet.Unicode)] private static extern bool EnumDisplaySettings(string device, int index, ref Mode mode);

    private static Monitor[]? ReadMonitors()
    {
        var items = new List<Monitor>();
        bool incomplete = false;
        bool Add(nint monitor, nint dc, ref Bounds bounds, nint state)
        {
            var info = new Details { Size=Marshal.SizeOf<Details>() };
            var mode = new Mode { Size=(ushort)Marshal.SizeOf<Mode>() };
            if (!GetMonitorInfo(monitor,ref info) || string.IsNullOrEmpty(info.Device) ||
                !EnumDisplaySettings(info.Device,-1,ref mode) || mode.Width<=0 || mode.Height<=0)
            {
                incomplete = true;
                return false;
            }
            items.Add(new(info.Device,mode.X,mode.Y,mode.Width,mode.Height,mode.Orientation));
            return true;
        }
        return EnumDisplayMonitors(0,0,Add,0) && !incomplete && items.Count > 0
            ? items.OrderBy(m=>m.Device,StringComparer.Ordinal).ToArray() : null;
    }

    private bool Observe()
    {
        // An unavailable first or intermediate sample cannot establish a
        // display change. Never shorten an ordinary take on a query failure.
        if (changed || read() is not { Length:>0 } current) return false;
        initial ??= current;
        changed = !initial.SequenceEqual(current);
        return !changed;
    }

    // The progress reader is the sole writer. Require a second observation
    // of the same desktop before trusting a batch, even if delivery of the
    // next progress line is delayed until FFmpeg drains at pause.
    internal void Progress(int frames)
    {
        if (!Observe() || frames <= reported) return;
        confirmed = reported;
        reported = frames;
    }

    internal int Retained(int frames)
    {
        Observe();
        return changed ? Math.Min(frames,confirmed) : frames;
    }

    // Only called after the progress pipe has drained and the encoder has
    // exited. An ordinary pause keeps the entire final count, as before.
    internal async Task<int> Finish(int frames)
    {
        int keep = Retained(frames);
        // With no confirmed picture, refuse automatic delivery but leave the
        // pending file untouched for explicit recovery and user review.
        if (keep == 0 || keep == frames) return keep;
        string target = Path.Combine(Path.GetDirectoryName(pending)!, Guid.NewGuid().ToString("N")+".layout.mkv");
        var info = new ProcessStartInfo(RecorderProcess.Encoder)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            ArgumentList = { "-nostdin", "-n", "-v", "error", "-xerror", "-nostats", "-progress", "pipe:1",
                "-protocol_whitelist", "file", "-f", "matroska", "-i", pending,
                "-map", "0:v:0", "-map", "0:a:0?", "-c", "copy",
                "-frames:v", keep.ToString(CultureInfo.InvariantCulture), target }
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
                actual != keep || new FileInfo(target).Length == 0)
                throw new IOException("Cannot confirm recording boundary after display change");
            File.Move(target,pending,overwrite:true);
            return keep;
        }
        finally
        {
            if (!process.HasExited) { process.Kill(); process.WaitForExit(); }
            if (File.Exists(target)) File.Delete(target);
        }
    }
}
