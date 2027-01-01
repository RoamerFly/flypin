using System.Text;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task<string> CheckVideoWorkflow(string directory, CancellationToken stop)
    {
        // Only synthetic FFmpeg diagnostics and the real trim controls. Never
        // open a video, start a child process, or access a capture device.
        const string sample = "  Duration: 00:00:01.08, start: 0.000000, bitrate: 500 kb/s\n" +
            "  Stream #0:0: Video: mjpeg, 256x256, 25 fps, 25 tbr (attached pic)\n" +
            "  Stream #0:1(und): Video: h264, yuv420p, 640x360, 12 fps, 12 tbr\n" +
            "Output #0, rawvideo, to 'pipe:1':\n  Stream #0:0: Video: rawvideo, 30 fps, 30 tbr\n";
        using var data = new MemoryStream(Encoding.ASCII.GetBytes(sample));
        var timing = await VideoPreview.ReadTiming(data, stop);
        if (timing != (1.08, 12d)) throw new IOException("Unexpected input video timing");
        var dialog = new VideoExportDialog("", Path.Combine(directory, Guid.NewGuid().ToString("N") + ".mp4"));
        try
        {
            dialog.CheckRange(timing.Seconds, timing.Fps);
            return "video trim includes selected frame, crossed markers, final frame, 30 fps and short WebM";
        }
        finally
        {
            dialog.Close();
            await dialog.ReleasePreview().WaitAsync(stop);
        }
    }

    private sealed partial class VideoExportDialog
    {
        internal void CheckRange(double seconds, double? fps)
        {
            void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            void Move(Key key)
            {
                var e = new KeyEventArgs { Key = key, RoutedEvent = InputElement.KeyDownEvent };
                cursor.RaiseEvent(e);
                if (!e.Handled) throw new IOException("Unhandled trim key " + key);
            }
            void Expect(double from, double until, double previewAt)
            {
                double right = string.IsNullOrEmpty(end.Text) ? duration : ParseSeconds(end.Text);
                if (Math.Abs(ParseSeconds(start.Text) - from) > .000001 || Math.Abs(right - until) > .000001 ||
                    Math.Abs(cursor.Value - previewAt) > .000001)
                    throw new IOException($"Unexpected trim {start.Text} to {end.Text} at {cursor.Value}");
            }
            duration = seconds;
            frameRate = fps;
            UpdateRange();
            Move(Key.Right);
            Click(endHere);
            Expect(0, 2d/12, 1d/12);
            Move(Key.Right);
            Expect(0, 3d/12, 2d/12);
            Click(startHere);
            Expect(2d/12, 3d/12, 2d/12);
            Move(Key.End);
            Click(startHere);
            Expect(1, 1.08, 1);
            Move(Key.Home);
            Click(endHere);
            Expect(0, 1d/12, 0);
            Click(reset);
            Expect(0, 1.08, 0);

            duration = 1;
            frameRate = 30;
            UpdateRange();
            Move(Key.End);
            Move(Key.Left);
            Click(endHere);
            Expect(0, 29d/30, 28d/30);
            duration = .04;
            frameRate = null;
            Click(reset);
            UpdateRange();
            Move(Key.End);
            Click(endHere);
            Expect(0, .04, 0);
        }
    }
}
