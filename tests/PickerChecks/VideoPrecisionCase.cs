using System.Text;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task<string> CheckRealClip(string directory, CancellationToken stop)
    {
        string tool = Path.Combine(AppContext.BaseDirectory, "env", "bin", OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg");
        var input = Path.Combine(AppContext.BaseDirectory, "vfr.mp4");
        var frame = await VideoPreview.ReadAsync(input, 0, stop);
        using var preview = frame.Bitmap;
        if (frame.Frames is not { Count: 4, Variable: true } index || Math.Abs(frame.DurationSeconds - .9) > .001 ||
            Math.Abs(index.At(2) - .4) > .001)
            throw new IOException($"Expected 4 frames in 0.9s, got {frame.Frames?.Count} in {frame.DurationSeconds}");
        var output = Path.Combine(directory, "选帧 课堂.mp4");
        await FlyPin.Core.VideoExport.ExportAsync(tool, input, output, 0, frame.DurationSeconds,
            1, false, null, false, stop, preserveFrameTimes: true);
        var encoded = await VideoFrameTimes.TryRead(tool, output, false, null, stop);
        if (encoded == null || encoded.Count != index.Count ||
            Enumerable.Range(0, index.Count).Any(i => Math.Abs(encoded.At(i) - index.At(i)) > .001))
            throw new IOException($"Original presentation times lost in MP4, got {encoded?.Count} frames");
        return "FFmpeg VFR preview and MP4 timestamps 0, 100, 400, 800 ms, excluding silence tail";
    }

    internal async Task<string> CheckVideoPrecision(string directory, CancellationToken stop)
    {
        // Decode order differs from presentation order. The container is 5 s
        // because of its audio, but the final frame ends at 540 ms.
        const string packets = "#tb 0: 1/1000\n#media_type 0: video\n" +
            "0, -80,   0, 80, 1024, 0x12\n" +
            "0,   0, 240, 80,  900, 0x34\n" +
            "0,  80,  80, 80,  200, 0x56\n" +
            "0, 240, 460, 80,  200, 0x78\n";
        using var data = new MemoryStream(Encoding.ASCII.GetBytes(packets));
        var frames = await VideoFrameTimes.Parse(data, 12, stop) ?? throw new IOException("No video index");
        using var invalid = new MemoryStream(Encoding.ASCII.GetBytes(packets + "0, 300, 460, 80, 45, 0x99\n"));
        if (await VideoFrameTimes.Parse(invalid, 12, stop) != null) throw new IOException("Ambiguous frame index");
        var dialog = new VideoExportDialog("", Path.Combine(directory, Guid.NewGuid().ToString("N") + ".mp4"));
        try
        {
            dialog.CheckPrecision(frames);
            return "VFR display order, adjacent frame keys, inclusive end, 540 ms video in 5 s container, invalid index fallback";
        }
        finally
        {
            dialog.Close();
            await dialog.ReleasePreview().WaitAsync(stop);
        }
    }

    private sealed partial class VideoExportDialog
    {
        internal void CheckPrecision(VideoFrameTimes frames)
        {
            void Move(Key key) => cursor.RaiseEvent(new KeyEventArgs { Key = key, RoutedEvent = InputElement.KeyDownEvent });
            void Mark(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            void Expect(double value, double expected)
            {
                if (Math.Abs(value - expected) > .000001) throw new IOException($"Expected {expected}, got {value}");
            }
            SetTiming(5, 12, frames);
            Expect(duration, .54);
            Move(Key.Right);
            Expect(cursor.Value, .08);
            Move(Key.Right);
            Expect(cursor.Value, .24);
            Move(Key.Left);
            Expect(cursor.Value, .08);
            Mark(startHere);
            Mark(endHere);
            Expect(ParseSeconds(start.Text), .08);
            Expect(ParseSeconds(end.Text), .24);
            SetTiming(5, 12, null); // Later preview seeks return no second index.
            Move(Key.Right);
            Expect(cursor.Value, .24);
            Expect(ParseSeconds(end.Text), .46);
            Move(Key.End);
            Mark(endHere);
            Expect(cursor.Value, .46);
            Expect(ParseSeconds(end.Text), .54);
        }
    }
}
