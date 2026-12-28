using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace FlyPin.Desktop;

// TranscriptPages owns the exact text used for copying and rollback. Keep
// semantic ranges alongside it; never parse model output to infer the speaker.
public sealed class ChatTranscript : ScrollViewer
{
    private sealed record Part(long Start, int HeadingLength, int Length, bool Mine, string Caption, byte[]? Picture);
    private readonly List<Part> committed = [];
    private readonly StackPanel rows = new() { Spacing = 8, Margin = new(6, 4) };
    private readonly List<Bitmap> pictures = [];
    private Part? question;
    private Part? answer;
    private long committedLength, visibleStart = -1;
    private bool scrollScheduled;
    internal string Text { get; private set; } = "";

    public ChatTranscript()
    {
        Content = rows;
        Background = Brushes.Transparent;
    }

    internal void Begin(string heading, string prompt, Bitmap? thumbnail)
    {
        byte[]? image = null;
        if (thumbnail != null)
        {
            using var stream = new MemoryStream();
            thumbnail.Save(stream, new PngBitmapEncoderOptions());
            image = stream.ToArray();
        }
        int headingLength = heading.Length + 1;
        question = new(committedLength, headingLength, headingLength + prompt.Length + 2, true, heading, image);
        answer = new(committedLength + question.Length, "回答\n".Length, 0, false, "回答", null);
    }

    internal void Update(string value, bool commit)
    {
        if (value.Length == 0) { question = answer = null; return; }
        if (question == null || answer == null) return;
        answer = answer with { Length = Math.Max(0, value.Length - question.Length) };
        if (!commit) return;
        committed.Add(question);
        committed.Add(answer);
        committedLength += value.Length;
        question = answer = null;
    }

    internal void Reset()
    {
        committed.Clear();
        committedLength = 0;
        question = answer = null;
        visibleStart = -1;
        ClearRows();
    }

    private void ClearRows()
    {
        rows.Children.Clear();
        foreach (var p in pictures) p.Dispose();
        pictures.Clear();
    }

    internal void ShowText(string text, long start, bool follow)
    {
        if (visibleStart != start || text != Text)
        {
            Text = text;
            visibleStart = start;
            ClearRows();
            int lo = 0, hi = committed.Count;
            while (lo < hi)
            {
                int middle = (lo + hi) / 2;
                var part = committed[middle];
                if (part.Start + part.Length <= start) lo = middle + 1; else hi = middle;
            }
            for (int i = lo; i < committed.Count && committed[i].Start < start + text.Length; i++)
                RenderPart(committed[i], start);
            if (question != null) RenderPart(question, start);
            if (answer != null) RenderPart(answer, start);
        }
        if (!follow) { Offset = default; return; }
        if (scrollScheduled) return;
        scrollScheduled = true;
        Dispatcher.UIThread.Post(() =>
        {
            scrollScheduled = false;
            if (visibleStart == start) ScrollToEnd();
        }, DispatcherPriority.Loaded);
    }

    internal void ShowError(string text)
    {
        var body = new SelectableTextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        body.Bind(TextBlock.ForegroundProperty, body.GetResourceObservable("FlyPinErrorInk"));
        var bubble = new Border { Padding = new(12, 8), CornerRadius = new(12), Child = body, Margin = new(0,0,26,0),
            HorizontalAlignment = HorizontalAlignment.Left };
        bubble.Bind(Border.BackgroundProperty, bubble.GetResourceObservable("FlyPinErrorSurface"));
        rows.Children.Add(bubble);
        visibleStart = -1;
        Dispatcher.UIThread.Post(ScrollToEnd, DispatcherPriority.Loaded);
    }

    private void RenderPart(Part part, long start)
    {
        if (part.Start + part.Length <= start || part.Start >= start + Text.Length) return;
        int first = (int)Math.Clamp(part.Start + part.HeadingLength - start, 0, Text.Length);
        int end = (int)Math.Clamp(part.Start + part.Length - start, first, Text.Length);
        var panel = new StackPanel { Spacing = 4 };
        var label = new TextBlock { Text = part.Caption, FontSize = 12, FontWeight = FontWeight.SemiBold };
        label.Bind(TextBlock.ForegroundProperty, label.GetResourceObservable("FlyPinMint"));
        panel.Children.Add(label);
        if (part.Picture != null && part.Start >= start)
        {
            using var input = new MemoryStream(part.Picture);
            var bitmap = new Bitmap(input);
            pictures.Add(bitmap);
            panel.Children.Add(new Image { Source = bitmap, MaxWidth = 115, MaxHeight = 58, Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Left });
        }
        var body = new SelectableTextBlock { Text = Text[first..end].TrimEnd('\n'), TextWrapping = TextWrapping.Wrap };
        body.Bind(TextBlock.ForegroundProperty, body.GetResourceObservable("FlyPinLight"));
        panel.Children.Add(body);
        var bubble = new Border { Padding = new(12, 8), CornerRadius = new(12), Child = panel,
            Margin = part.Mine ? new(26, 0, 0, 0) : new(0, 0, 26, 0),
            HorizontalAlignment = part.Mine ? HorizontalAlignment.Right : HorizontalAlignment.Left };
        bubble.Bind(Border.BackgroundProperty, bubble.GetResourceObservable(part.Mine ? "FlyPinChatQuestion" : "FlyPinField"));
        rows.Children.Add(bubble);
    }
}
