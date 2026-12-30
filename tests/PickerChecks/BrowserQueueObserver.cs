using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace FlyPin.Desktop;

public partial class QuestionWindow
{
    // Test-only initial document. No connection, prompt submission or network.
    // After setup observe real F1, keyboard, scroll, cancellation and queue state.
    internal void ObserveBrowserQueue()
    {
        if (connection != null || queue.Count != 0 || pending.Count != 0)
            throw new IOException("Question fixture needs a clean offline profile");
        Draft.Text = "draft";
        string answer = string.Join("\n", Enumerable.Range(1, 48).Select(i => $"Local transcript row {i}"));
        string text = "我\nBrowser fixture\n\n回答\n" + answer;
        Transcript.Begin("我", "Browser fixture", null);
        Transcript.Update(text, true);
        Transcript.ShowText(text, 0, true, true);
        string? prior = null;
        string Center(Control control)
        {
            var p = control.PointToScreen(new Point(control.Bounds.Width/2,control.Bounds.Height/2));
            return $"{p.X},{p.Y}";
        }
        DispatcherTimer.Run(() =>
        {
            if (closed) return false;
            if (!IsVisible || Draft.Bounds.Width <= 0 || Transcript.Bounds.Height <= 0) return true;
            bool valid = connection == null && pending.Count == 0 && queue.Count == pictureSequence &&
                queue.All(t => t.Capture && t.Images.Length == 1 &&
                    t.Images[0].Preview.PixelSize == new PixelSize(240,180));
            string draft = Draft.Text == "draft" ? "same" :
                Draft.Text?.Replace("z","") == "draft" && Draft.Text.Length == 6 ? "edited" : "other";
            string value = $"question passive={foreground?.Passive} selecting={selecting} " +
                $"queued={queue.Count} valid={valid} draft={draft} focused={Draft.IsFocused} " +
                $"box={Center(Draft)} view={Center(Transcript)} offset={(int)Transcript.Offset.Y} " +
                $"cancelled={Status.Text?.Contains("已取消截图") == true}";
            if (value != prior) RegionPicker.InputLog(value);
            prior = value;
            return true;
        }, TimeSpan.FromMilliseconds(50));
    }
}
