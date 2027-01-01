using System.Globalization;

namespace FlyPin.Desktop;

// The recorder counts frames captured before its first progress message
// and while it drains a paused segment. Carry that exact total across starts.
internal sealed class RecordingClock(TimeProvider time)
{
    private long? started;
    private int frames, segments;

    internal int SealedCount => segments;
    internal int SealedFrames => frames;
    internal void Reset()
    {
        if (started.HasValue) throw new InvalidOperationException("请先暂停录制。");
        frames = segments = 0;
    }

    internal void Start() => started = time.GetTimestamp();

    internal void CancelUnconfirmedSegment()
    {
        if (!started.HasValue || segments == 0 || frames <= 0)
            throw new IOException("没有可保留的已录片段。");
        started = null;
    }

    internal void Pause(string reply)
    {
        string[] fields = reply.Split(' ');
        if (started == null || fields.Length != 3 || fields[0] != "PAUSED" ||
            !int.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out int count) ||
            !int.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out int total) ||
            count != segments + 1 || total <= frames)
            throw new IOException("无法确认录屏片段时长，已保留录制文件。");
        frames = total;
        segments = count;
        started = null;
    }

    internal TimeSpan Elapsed => TimeSpan.FromTicks((long)frames * TimeSpan.TicksPerSecond / RecordingExport.Fps) +
        (started.HasValue ? time.GetElapsedTime(started.Value) : TimeSpan.Zero);

    internal int Frame => checked(frames + (started.HasValue
        ? (int)(time.GetElapsedTime(started.Value).TotalSeconds * RecordingExport.Fps) : 0));

    internal string Display()
    {
        var elapsed = Elapsed;
        return $"{(int)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}";
    }
}
