using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input.Platform;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class QuestionWindow
{
    private static void CheckTiles(bool vertical, int length)
    {
        const int width = 32;
        using var image = vertical ? new SKBitmap(width,length) : new SKBitmap(length,width);
        using (var canvas = new SKCanvas(image))
        using (var paint = new SKPaint())
        {
            for (int i = 0; i < length; i++)
            {
                paint.Color = new SKColor((byte)(i % 251), (byte)(i / 251), 137);
                if (vertical) canvas.DrawRect(0,i,width,1,paint);
                else canvas.DrawRect(i,0,1,width,paint);
            }
        }
        var photo = ChatImage.Encode(image);
        int span = Math.Min(length, 2048 + 7 * 1952);
        if (photo.Vertical != vertical || photo.Tiles.Count > 8) throw new IOException("Incorrect strip layout");
        int next = 0;
        foreach (string url in photo.Tiles)
        {
            using var tile = SKBitmap.Decode(Convert.FromBase64String(url.Split(',')[1]));
            int size = vertical ? tile.Height : tile.Width;
            if (size != Math.Min(2048,span-next)) throw new IOException("Incorrect tile size");
            if (span == length)
                for (int i = 0; i < size; i++)
                {
                    var pixel = vertical ? tile.GetPixel(7,i) : tile.GetPixel(i,7);
                    var expected = vertical ? image.GetPixel(7,next+i) : image.GetPixel(next+i,7);
                    if (pixel != expected) throw new IOException("Incorrect tile ordering");
                }
            next += size - 96;
        }
        if (next+96 != span) throw new IOException("Incomplete strip");
    }

    internal async Task CheckPortalAttachments()
    {
        const string text = "继续截图，保留草稿";
        Draft.Text = text;
        for (int step = 0; step < 4; step++)
        {
            bool received = false;
            await CollectScreenshot(size =>
            {
                received = true;
                return step == 2 ? null : new PixelRect(3,4,30,16);
            });
            if (!IsVisible || selecting || Draft.Text != text || received != (step >= 2) ||
                pending.Count != (step == 3 ? 2 : 1))
                throw new IOException($"Question recovery failed at portal step {step}");
            if (step == 1 && Status.Text?.Contains("未完成") != true)
                throw new IOException("Invalid portal response was silently accepted");
        }
        var uri = pending[1].Data.Tiles.Single();
        using var image = SKBitmap.Decode(Convert.FromBase64String(uri.Split(',')[1]));
        if (image.Width != 30 || image.Height != 16)
            throw new IOException("Pending image does not match portal selection");
        Console.WriteLine("PASS Wayland question decline, invalid URI, cancelled selection and retry 30x16");
    }

    private async Task CheckQueue()
    {
        if (!ushort.TryParse(Environment.GetEnvironmentVariable("FLYPIN_TEST_QUEUE_PORT"), out var port) || port == 0)
            throw new IOException("Missing private queue test endpoint");
        connection = ChatConnection.Create($"http://127.0.0.1:{port}/questions", "fixture", "");
        Draft.Text = "问一";
        var result = SubmitAsync();
        Draft.Text = "问二";
        AddCurrent(null, new RoutedEventArgs());
        QueueDraft(null, new RoutedEventArgs());
        Draft.Text = "问三";
        QueueDraft(null, new RoutedEventArgs());
        Draft.Text = "独立草稿";
        await result.WaitAsync(TimeSpan.FromSeconds(12));
        if (history.Count != 1 || queue.Count != 2 || queue.Peek().Text != "问二" ||
            !Skip.IsVisible || Draft.Text != "独立草稿" || Status.Text?.Contains("503") != true)
            throw new IOException("Queue did not preserve its failed head");
        await SubmitAsync().WaitAsync(TimeSpan.FromSeconds(12));
        if (queue.Count != 0 || history.Count != 3 || Skip.IsVisible || Draft.Text != "独立草稿" ||
            !string.Concat(pages).Contains("答四")) throw new IOException("Queue did not drain exactly once");
        history.Clear();
        ResetTranscript();
        await CheckLongQueue(port);
        history.Clear();
        ResetTranscript();
        await CheckLongAnswer(port);
        history.Clear();
        ResetTranscript();
        await CheckSustainedAnswers(port);
        if (Environment.GetEnvironmentVariable("FLYPIN_TEST_PAGE_CLIPBOARD") == "1" ||
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" &&
            Environment.GetEnvironmentVariable("FLYPIN_TEST_CONTEXT_MENU") == "1")
        {
            var clipboard = Clipboard ?? throw new IOException("Missing test clipboard");
            Earlier.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            CopyAll.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            for (int attempt = 0; attempt < 80 && Status.Text != "已复制当前对话全文。"; attempt++)
                await Task.Delay(30);
            if ((await clipboard.TryGetTextAsync())?.ReplaceLineEndings("\n") != string.Concat(pages))
                throw new IOException("Copy all did not include every transcript page");
            Console.WriteLine("PASS full transcript copied while reading a previous page");
        }
        connection = null;
        history.Clear();
        ResetTranscript();
        if (PageBar.IsVisible || pages.Count != 1 || pages[0] != "" || committedTail != "" || Transcript.Text != "")
            throw new IOException("Conversation reset retained an old page");
    }

    private void CheckTranscriptPages()
    {
        if (!PageBar.IsVisible || Later.IsEnabled || !Earlier.IsEnabled || pages.Count != committedPages || pages[^1] != committedTail)
            throw new IOException("Long answer did not open on its latest page");
        void Click(Avalonia.Controls.Button button) =>
            button.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        for (int i = pages.Count - 1; i > 0; i--) Click(Earlier);
        if (page != 0 || Earlier.IsEnabled) throw new IOException("Cannot reach first page");
        string? first = Transcript.Text;
        var snapshot = pages.ToArray();
        DisplayTurn(new string('x', PageSize * 2) + "正在回答");
        if (page != 0 || Transcript.Text != first) throw new IOException("Incoming text displaced the reader");
        DisplayTurn("");
        if (!pages.SequenceEqual(snapshot)) throw new IOException("Preview rollback changed the transcript");
        var joined = new System.Text.StringBuilder();
        for (int i = 0; i < pages.Count; i++)
        {
            if (i != 0) Click(Later);
            if (page != i || string.IsNullOrEmpty(Transcript.Text) || Transcript.Text.Length > PageSize)
                throw new IOException("Invalid page navigation");
            joined.Append(Transcript.Text);
        }
        if (joined.ToString() != string.Concat(pages)) throw new IOException("Missing text across page boundaries");
        Click(Earlier);
        Click(Latest);
        if (page != pages.Count-1 || Later.IsEnabled) throw new IOException("Latest page unavailable");
        foreach (var symbol in new[] { "🙂", "e\u0301", "👩‍💻", "\r\n" })
        {
            string unbroken = new string('x', PageSize-1) + symbol + "结束";
            if (PageEnd(unbroken, 0) != PageSize-1) throw new IOException("Split grapheme or line ending");
        }
    }

    private async Task CheckSustainedAnswers(ushort port)
    {
        connection = ChatConnection.Create($"http://127.0.0.1:{port}/pages", "fixture", "");
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        var start = GC.GetTotalAllocatedBytes();
        long slowest = 0;
        int turns = Environment.GetEnvironmentVariable("FLYPIN_TEST_SOAK") == "1" ? 256 : 14;
        for (int i = 1; i <= turns; i++)
        {
            long before = elapsed.ElapsedMilliseconds;
            Draft.Text = $"问题{i}";
            var response = SubmitAsync();
            Draft.Text = "保留草稿";
            await response.WaitAsync(TimeSpan.FromSeconds(12));
            Transcript.UpdateLayout();
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
            if (queue.Count != 0 || Draft.Text != "保留草稿" || !pages[^1].EndsWith($"末尾{i}\n\n"))
                throw new IOException("Multi-turn response lost the draft or reply");
            slowest = Math.Max(slowest, elapsed.ElapsedMilliseconds - before);
            if (i % 32 == 0)
                Console.WriteLine($"SOAK turn={i} ms={elapsed.ElapsedMilliseconds} allocated={GC.GetTotalAllocatedBytes()-start} rss={Environment.WorkingSet}");
        }
        Console.WriteLine($"MULTITURN ms={elapsed.ElapsedMilliseconds} max_turn_ms={slowest} chars={pages.Sum(p => p.Length)} allocated={GC.GetTotalAllocatedBytes()-start} rss={Environment.WorkingSet}");
        var expected = new System.Text.StringBuilder();
        string block = string.Concat(Enumerable.Repeat(string.Concat(Enumerable.Repeat("中文🙂", 32)) + "\n", 32));
        for (int i = 1; i <= turns; i++)
            expected.Append($"我\n问题{i}\n\n回答\n").Append(block).Append($"末尾{i}\n\n");
        if (string.Concat(pages) != expected.ToString())
            throw new IOException("Multi-turn transcript differs from replies");
        CheckTranscriptPages();
    }

    private async Task CheckLongAnswer(ushort port)
    {
        connection = ChatConnection.Create($"http://127.0.0.1:{port}/answer", "fixture", "");
        Draft.Text = "长文";
        var first = SubmitAsync();
        for (int attempt = 0; attempt < 250 && Transcript.Text?.Contains("暂停点") != true; attempt++)
            await Task.Delay(20);
        if (Transcript.Text?.Contains("暂停点") != true || running == null)
            throw new IOException("Streaming preview not visible before completion");
        Draft.Text = "保留草稿";
        await SubmitAsync();
        await first.WaitAsync(TimeSpan.FromSeconds(5));
        if (history.Count != 0 || queue.Count != 1 || Transcript.Text != "" || Draft.Text != "保留草稿")
            throw new IOException("Stopped stream contaminated the next turn");
        var retry = SubmitAsync();
        Draft.Text = "下一问";
        QueueDraft(null, new RoutedEventArgs());
        Draft.Text = "保留草稿";
        await retry.WaitAsync(TimeSpan.FromSeconds(25));
        string line = string.Concat(Enumerable.Repeat("中文🙂", 32)) + "\n";
        var answer = string.Concat(Enumerable.Repeat(line, 512)) + "末尾";
        if (history.Count != 2 || queue.Count != 0 || Draft.Text != "保留草稿" ||
            !string.Concat(pages).Contains(answer) || !string.Concat(pages).Contains("后续回答") ||
            string.Concat(pages).Contains("暂停点") || pages.Count != committedPages || pages[^1] != committedTail)
            throw new IOException("Long reply, follow-up or draft mismatch");
        CheckTranscriptPages();
    }

    private async Task CheckLongQueue(ushort port)
    {
        history.Add(new Exchange("older", "answer", 4));
        history.Add(new Exchange("newer", "answer", 6));
        if (ContextStart(15_999_990) != 0 || ContextStart(15_999_991) != 1 ||
            ContextStart(15_999_995) != 2)
            throw new IOException("Context budget did not select a contiguous suffix");
        history.Clear();
        Draft.Text = "图";
        if (!FitsDraft(15_999_999, true) || FitsDraft(16_000_000, true))
            throw new IOException("Incorrect single question limit");
        // The same immutable string stands in for two pending prompts without rendering either.
        var large = new Turn(new string('a', 10_000_000), [], []);
        queue.Enqueue(large);
        queue.Enqueue(large);
        if (!FitsDraft(11_999_999, true) || FitsDraft(12_000_000, true))
            throw new IOException("Incorrect combined queue limit");
        ClearQueue();
        using (var pixel = new SKBitmap(1, 1))
        {
            for (int i = 0; i < 128; i++)
                if (!Attach(pixel)) throw new IOException("Premature image limit");
            if (Attach(pixel) || pending.Count != 128 || Attachments.Children.Count != 128)
                throw new IOException("Unexpected attachment overflow");
            Attachments.Children[0].RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            if (pending.Count != 127 || !Attach(pixel) || pending.Count != 128)
                throw new IOException("Attachment capacity did not recover");
            ClearImages();
        }
        connection = ChatConnection.Create($"http://127.0.0.1:{port}/long", "fixture", "");
        for (int i = 1; i <= 64; i++)
        {
            Draft.Text = $"长队列{i}";
            AddCurrent(null, new RoutedEventArgs());
            QueueDraft(null, new RoutedEventArgs());
        }
        Draft.Text = "独立草稿";
        AddCurrent(null, new RoutedEventArgs());
        QueueDraft(null, new RoutedEventArgs());
        if (queue.Count != 64 || Draft.Text != "独立草稿" || pending.Count != 1 || Attachments.Children.Count != 1)
            throw new IOException("Queue overflow lost the editable draft");
        await SubmitAsync().WaitAsync(TimeSpan.FromSeconds(30));
        if (queue.Count != 0 || history.Count != 12 || pending.Count != 1 || Draft.Text != "独立草稿" ||
            !string.Concat(pages).Contains("长队列1\n") || !string.Concat(pages).Contains("长队列64\n"))
            throw new IOException("Incorrect long queue history or draft");
        ClearImages();
    }

    internal async Task CheckDialogs()
    {
        foreach (bool vertical in new[] { true, false })
            foreach (int length in new[] { 2048, 2049, 4317, 20000 }) CheckTiles(vertical,length);
        const string text = "第一张图\n第二张图";
        if (pending.Count != 1) throw new IOException("Original image missing");
        Draft.Text = text;
        AddCurrent(null, new RoutedEventArgs());
        Configure(null, new RoutedEventArgs());
        await Task.Delay(250);
        var setup = OwnedWindows.Single(w => w.IsVisible);
        if (setup.Title != "问答模型连接") throw new IOException("Missing model connection dialog");
        setup.Close();
        await Task.Delay(180);
        if (configuring || connection != null || Draft.Text != text || pending.Count != 2)
            throw new IOException("Dialog cancellation changed draft or connection");

        await CheckQueue();
        QueueDraft(null, new RoutedEventArgs());
        Draft.Text = text;
        AddCurrent(null, new RoutedEventArgs());
        AddCurrent(null, new RoutedEventArgs());
        foreach (bool confirm in new[] { false, true })
        {
            StartOver(null, new RoutedEventArgs());
            await Task.Delay(250);
            var dialog = OwnedWindows.Single(w => w.IsVisible);
            if (dialog.Title != "新对话") throw new IOException("Missing reset confirmation");
            dialog.Close(confirm);
            await Task.Delay(180);
            if (configuring || queue.Count != (confirm ? 0 : 1) || (confirm ? !string.IsNullOrEmpty(Draft.Text) || pending.Count != 0 :
                Draft.Text != text || pending.Count != 2))
                throw new IOException("Unexpected reset result");
        }
    }
}

public partial class SaveWindow
{
    internal async Task VerifyQuestionPortal()
    {
        AskImage(null, new RoutedEventArgs());
        var window = questions ?? throw new IOException("No chat");
        try
        {
            await Task.Delay(300);
            await window.CheckPortalAttachments();
        }
        finally { window.Close(); }
    }

    internal async Task VerifyQuestions(string output)
    {
        InstallTray();
        var first = tray;
        InstallTray();
        if (first == null || first != tray || !first.IsVisible || first.Icon == null ||
            TrayIcon.GetIcons(Application.Current!)?.Single() != first ||
            first.Menu?.Items.Count(i => i is not NativeMenuItemSeparator) != 6)
            throw new IOException($"Tray registration failed. Visible={first?.IsVisible}, icon={first?.Icon != null}, items={first?.Menu?.Items.Count}, attached={TrayIcon.GetIcons(Application.Current!)?.Count}");
        int snapshots = 0;
        CaptureDialog = () => snapshots++;
        try
        {
            DispatchTray(() => snapshots += 10);
            DispatchTray(() => ActivateEditor(true), true);
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
            if (snapshots != 1) throw new IOException("Unexpected modal capture routing");
        }
        finally { CaptureDialog = null; }
        var original = source;
        var name = Stem.Text;
        AskImage(null, new RoutedEventArgs());
        var window = questions ?? throw new IOException("No chat");
        try
        {
            await Task.Delay(350);
            AskImage(null, new RoutedEventArgs());
            if (questions != window || !window.IsVisible) throw new IOException("Lost chat");
            await window.CheckDialogs();
        }
        finally { window.Close(); }
        if (questions != null || source != original || Stem.Text != name)
            throw new IOException("Question changed image editor");
        File.WriteAllText(Path.Combine(output,"questions.txt"), "PASS two attachments, model cancel, draft, reset cancel and confirm, eight strip layouts, PASS tray registration and modal capture routing");
    }
}
