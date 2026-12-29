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
    private sealed record Part(long Start, int HeadingLength, int Length, bool Mine, string Caption, byte[][] Pictures);
    private readonly List<Part> committed = [];
    private readonly StackPanel rows = new() { Spacing=10, Margin=new(12,12,31,10) };
    private readonly List<Bitmap> pictures = [];
    private Part? question;
    private Part? answer;
    // Uncommitted display only. No failed turn or fragment enters the copyable
    // pages, the model history or the list of completed exchanges.
    private sealed record Failure(Part Question,string Prompt,string Caption,string? Excerpt,string Error);
    private Failure? failure;
    internal bool HasFailure => failure!=null;
    private long committedLength, visibleStart = -1;
    private bool scrollScheduled;
    private bool following=true;
    private int screenshot;
    internal string Text { get; private set; } = "";

    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    public ChatTranscript()
    {
        Content = rows;
        Background = Brushes.Transparent;
        SizeChanged += (_,_) =>
        {
            foreach (var bubble in rows.Children.OfType<Border>()) Fit(bubble);
            if (following) ScheduleLatest();
        };
        ScrollChanged += (_,e) =>
        {
            // The first render can publish the scroll extent after the
            // window's Loaded callback. Defer until the actual range exists.
            if (e.ExtentDelta.Y!=0 || e.ViewportDelta.Y!=0)
            {
                if (following) ScheduleLatest();
            }
            else if (e.OffsetDelta.Y!=0 && !scrollScheduled)
                following=Offset.Y+Viewport.Height>=Extent.Height-6;
        };
    }

    internal void Begin(string heading, string prompt, IEnumerable<Bitmap>? thumbnails)
    {
        ClearFailure();
        following=true;
        var images=(thumbnails ?? []).Select(thumbnail=>
        {
            using var stream = new MemoryStream();
            thumbnail.Save(stream, new PngBitmapEncoderOptions());
            return stream.ToArray();
        }).ToArray();
        string title=images.Length==0 ? "追问" : $"截图 {screenshot+1}";
        int headingLength = heading.Length + 1;
        question = new(committedLength, headingLength, headingLength + prompt.Length + 2, true, title, images);
        answer = new(committedLength + question.Length, "回答\n".Length, 0, false, images.Length==0 ? "回答" : title+" 的回答", []);
    }

    internal void Update(string value, bool commit)
    {
        if (value.Length == 0) { question = answer = null; return; }
        if (question == null || answer == null) return;
        answer = answer with { Length = Math.Max(0, value.Length - question.Length) };
        if (!commit) return;
        if (question.Pictures.Length!=0) screenshot++;
        committed.Add(question);
        committed.Add(answer);
        committedLength += value.Length;
        question = answer = null;
    }

    internal void Reset()
    {
        failure=null;
        committed.Clear();
        committedLength = 0;
        following=true;
        screenshot=0;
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

    internal void RememberFailure(string prompt,string? excerpt,string error)
    {
        if (question==null || answer==null) return;
        failure=new Failure(question,prompt,answer.Caption,excerpt,error);
        visibleStart=-1;
    }

    internal void ClearFailure()
    {
        if (failure==null) return;
        failure=null;
        visibleStart=-1;
    }

    internal bool ForgetExcerpt()
    {
        if (failure?.Excerpt==null) return false;
        failure=failure with { Excerpt=null };
        visibleStart=-1;
        return true;
    }

    internal void ShowText(string text, long start, bool follow, bool lastPage)
    {
        bool changedPage=visibleStart!=start;
        if (changedPage || text != Text)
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
            if (lastPage && failure is { } failed)
            {
                AddBubble(failed.Question.Caption,failed.Prompt,failed.Question.Pictures,true,false);
                if (failed.Excerpt!=null) AddBubble(failed.Caption+"（未完成）",failed.Excerpt,[],false,false);
                ShowError(failed.Error);
            }
        }
        if (!follow) { following=false; if (changedPage) Offset=default; return; }
        if (following) ScheduleLatest();
    }

    internal void ShowError(string text)
    {
        AddBubble("发送失败 · 可重试",text,[],false,true);
        FollowLatest();
    }

    internal void FollowLatest()
    {
        following = true;
        ScheduleLatest();
    }

    private void ScheduleLatest()
    {
        if (scrollScheduled) return;
        scrollScheduled = true;
        Dispatcher.UIThread.Post(() =>
        {
            scrollScheduled = false;
            if (!following || rows.Children.Count==0) return;
            UpdateLayout();
            var last=rows.Children[^1];
            double start=Math.Max(0,rows.Margin.Top+last.Bounds.Top-6);
            if (last.Bounds.Height+6<=Viewport.Height) ScrollToEnd();
            else Offset=new Vector(0,Math.Min(start,Math.Max(0,Extent.Height-Viewport.Height)));
        }, DispatcherPriority.Loaded);
    }

    private void RenderPart(Part part, long start)
    {
        if (part.Start + part.Length <= start || part.Start >= start + Text.Length) return;
        int first = (int)Math.Clamp(part.Start + part.HeadingLength - start, 0, Text.Length);
        int end = (int)Math.Clamp(part.Start + part.Length - start, first, Text.Length);
        AddBubble(part.Caption,Text[first..end].TrimEnd('\n'),part.Start>=start ? part.Pictures : [],part.Mine,false);
    }

    private void AddBubble(string caption,string text,byte[][] previews,bool mine,bool error)
    {
        var panel = new StackPanel { Spacing=5 };
        var label = new TextBlock { Text=caption, FontSize=12, Height=22, VerticalAlignment=VerticalAlignment.Center };
        label.Bind(TextBlock.ForegroundProperty,label.GetResourceObservable(error ? "FlyPinErrorInk" : "FlyPinMint"));
        panel.Children.Add(label);
        foreach (var bytes in previews)
        {
            using var input = new MemoryStream(bytes);
            var bitmap = new Bitmap(input);
            pictures.Add(bitmap);
            var preview = new Image { Source=bitmap, Name="screenshotThumbnail", MaxHeight=Math.Min(128,Math.Max(16,bitmap.PixelSize.Height)),
                MaxWidth=bitmap.PixelSize.Width, MinHeight=16, Stretch=Stretch.Uniform,
                HorizontalAlignment=HorizontalAlignment.Left };
            Avalonia.Automation.AutomationProperties.SetName(preview,"已发送截图预览");
            panel.Children.Add(preview);
        }
        var body = new SelectableTextBlock { Text=text, TextWrapping=TextWrapping.Wrap, MinHeight=19,
            Margin=new Thickness(0,0,0,15) };
        SaveWindow.ConfigureResultMenu(body);
        body.Bind(TextBlock.ForegroundProperty,body.GetResourceObservable("FlyPinLight"));
        Avalonia.Automation.AutomationProperties.SetName(body,caption);
        panel.Children.Add(new ScrollViewer { Content=body, MaxHeight=540,
            HorizontalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Auto });
        var bubble = new Border { Name=mine ? "questionBubble" : error ? "errorBubble" : "answerBubble",
            Padding=new(11,5,11,4), BorderThickness=new(1), CornerRadius=new(14), Child=panel,
            HorizontalAlignment=mine ? HorizontalAlignment.Right : HorizontalAlignment.Left };
        Avalonia.Automation.AutomationProperties.SetName(bubble,caption);
        bubble.Bind(Border.BackgroundProperty,bubble.GetResourceObservable(mine ? "FlyPinChatQuestion" :
            error ? "FlyPinErrorSurface" : "FlyPinField"));
        bubble.Bind(Border.BorderBrushProperty,bubble.GetResourceObservable("FlyPinEdge"));
        Fit(bubble);
        rows.Children.Add(bubble);
    }

    private void Fit(Border bubble)
    {
        // ChatTranscript.cs:120–124,177–197. Reserve the 1.0.1 scrollbar
        // gutter even on platforms where the thumb floats over content.
        double available=Math.Max(135,Bounds.Width-43);
        double cap=Math.Max(125,Math.Floor(available*(bubble.Name=="questionBubble" ? .83 : .91)));
        bubble.MinWidth=Math.Min(142,cap);
        bubble.MaxWidth=cap;
        if (bubble.Name=="answerBubble") bubble.Width=cap;
    }
}
