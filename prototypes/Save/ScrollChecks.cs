using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task VerifyScroll(string input, string output)
    {
        if (Environment.GetEnvironmentVariable("FLYPIN_CHECK_SCROLL_BEHAVIOR") is "1" or "horizontal")
        {
            await CheckScrollBehavior(output);
            return;
        }
        if (Environment.GetEnvironmentVariable("FLYPIN_CHECK_CLASSIC_SCROLL") == "1")
        {
            await CheckClassicScroll(output);
            return;
        }
        Folder.Text = output;
        foreach (string axis in new[] { "vertical", "horizontal" })
        {
            bool horizontal = axis == "horizontal";
            string path = Path.Combine(input, axis);
            var offsets = File.ReadAllLines(Path.Combine(path, "positions.txt")).Skip(1).Select(int.Parse).ToArray();
            int middle = offsets.Length / 2;
            SKBitmap Read(int index) => DesktopCapture.ReadImage(Path.Combine(path, $"{index}.png"));
            using var first = Read(0);
            using var cover = new SKBitmap(first.Width, first.Height);
            cover.Erase(SKColors.DarkSlateGray);
            foreach (string direction in new[] { "forward", "reverse", "trim" })
            {
                int start = direction == "reverse" ? middle : 0;
                int last = direction == "forward" ? middle : offsets.Length - 1;
                using var initial = Read(start);
                var session = new ScrollSession(initial, horizontal);
                for (int i = start + 1; i <= last; i++)
                {
                    int length = session.Length, origin = session.Position;
                    if (session.Append(cover) != null || session.Length != length || session.Position != origin)
                        throw new IOException("Obstruction changed stitch");
                    using var frame = Read(i);
                    var movement = session.Append(frame, direction == "trim");
                    if (movement != offsets[i] - offsets[i - 1] || session.Append(frame) != 0)
                        throw new IOException($"Bad scroll {axis} {direction} frame {i}, got {movement}");
                }
                SetSource(session.Finish(), horizontal);
                Stem.Text = axis + "-" + direction;
                Format.SelectedIndex = 0;
                await pendingPreview;
                WriteImage();
                if (direction != "forward") continue;
                Format.SelectedIndex = Array.IndexOf(Extensions, ".pdf");
                await pendingPreview;
                WriteImage();
                if (ImageSaveHistory.Load().LastFormat != ".pdf") throw new IOException("Lost PDF selection");
                try { WriteImage(); throw new Exception("Overwrote existing PDF"); }
                catch (IOException e) when (e.Message.Contains("同名")) { }
                Stem.Text = axis + "-rotated";
                Rotate(null, new Avalonia.Interactivity.RoutedEventArgs());
                await pendingPreview;
                WriteImage();
            }
        }
    }
}
