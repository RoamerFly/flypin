using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;

namespace FlyPin.Desktop;

public partial class QuestionWindow
{
    private sealed record Turn(string Text, (ChatImage Data, Bitmap Preview)[] Images, Control[] Buttons,
        string Instructions = "", bool Capture = false)
    {
        internal string Prompt => string.IsNullOrWhiteSpace(Text) ? DefaultPrompt(Capture) : Text.Trim();
        internal int Cost { get; } = PromptCost(Text, Capture) + Instructions.Length
            + Images.Sum(i => i.Data.EncodedLength);
        internal string Heading => Images.Length == 0 ? "我" : $"我  ·  {Images.Length} 张图";

        internal string Summary
        {
            get
            {
                var text = Prompt;
                return (text.Length > 72 ? text[..72] + "…" : text).ReplaceLineEndings(" ");
            }
        }

        internal void Release()
        {
            foreach (var image in Images) image.Preview.Dispose();
        }
    }

    private readonly Queue<Turn> queue = new();
    private bool retryHead;
    private const int MaxPendingTurns = 64, MaxPendingImages = 128, MaxPendingCharacters = 32_000_000;
    // Match ScreenshotChat's context window. Never split a turn, or retain thumbnail controls in history.
    private const int ContextCharacters = 16_000_000, ContextTurns = 12;
    private sealed record Exchange(object User, object Answer, long Cost);
    private readonly List<Exchange> history = [];

    private int ContextStart(long cost)
    {
        int first = history.Count;
        while (first > 0 && history.Count - first < ContextTurns &&
               cost + history[first - 1].Cost <= ContextCharacters)
            cost += history[--first].Cost;
        return first;
    }

    private static string DefaultPrompt(bool capture) => capture ? "请回答这张截图中的问题。" : "请分析这些图片。";
    private static int PromptCost(string? text, bool capture = false) => string.IsNullOrWhiteSpace(text)
        ? Math.Max(text?.Length ?? 0, DefaultPrompt(capture).Length) : text.Length;

    private bool FitsDraft(int extra, bool adding, bool capture = false, int replace = -1)
    {
        long draft = pending.Sum(i => i.Data.EncodedLength) + (long)PromptCost(Draft.Text) + instructions.Length;
        if (replace >= 0) draft -= pending[replace].Data.EncodedLength;
        long cost = capture ? extra + (long)PromptCost("", true) + instructions.Length : draft + extra;
        if (adding && replace < 0 && pending.Count + queue.Sum(t => t.Images.Length) >= MaxPendingImages)
            Status.Text = "待发图片已达 128 张，请移除图片或等待队列发送。";
        else if (cost > ContextCharacters)
            Status.Text = "单条问题过大，请减少文字或分次发送图片。";
        else if (cost + (capture ? draft : 0) + queue.Sum(t => t.Cost) > MaxPendingCharacters)
            Status.Text = "待发内容过多，请等待队列发送后重试。";
        else return true;
        return false;
    }

    private static async Task<bool> Confirm(Window owner, string title, string message, string action)
    {
        var accept = new Button { Content = action };
        var cancel = new Button { Content = "取消", IsCancel = true };
        var dialog = new Window { Title = title, Width = 410, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = false,
            Content = new StackPanel { Margin = new Thickness(20), Spacing = 16, Children = {
                new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 10,
                    Children = { cancel, accept } }
            } }};
        accept.Click += (_, _) => dialog.Close(true);
        cancel.Click += (_, _) => dialog.Close(false);
        return await dialog.ShowDialog<bool>(owner);
    }

    private void ClearQueue()
    {
        allowCaptureSend = false;
        retryHead = false;
        while (queue.TryDequeue(out var turn)) turn.Release();
    }

    private void RefreshActions()
    {
        bool active = running != null;
        bool stopping = running?.IsCancellationRequested == true;
        bool paused = !active && queue.Count != 0;
        Connect.IsEnabled = Reset.IsEnabled = !active && !selecting;
        InterruptedReply.IsEnabled = !active && !selecting;
        Rules.IsEnabled = Add.IsEnabled = Again.IsEnabled = PasteImage.IsEnabled = !selecting;
        Enqueue.IsVisible = queue.Count > 0;
        Enqueue.IsEnabled = Skip.IsEnabled = !selecting;
        Skip.IsVisible = paused;
        Send.IsEnabled = !stopping && (active || !selecting);
        Send.Content = stopping ? "正在停止" : active ? "停止" : retryHead ? "重试" : paused ? "继续" : "发送";
        QueueInfo.Text = active ? $"排队 {queue.Count - 1} 条" : paused ? $"待发 {queue.Count} 条" : "";
        ToolTip.SetTip(QueueInfo, queue.Count == 0 ? null : string.Join("\n", queue.Select((item,index) =>
            $"{index+1}. {item.Images.Length} 张图 · {(item.Instructions.Length > 0 ? "含统一要求 · " : "")}{item.Summary}")));
    }

    private bool allowCaptureSend;
    private bool QueueCapture(SkiaSharp.SKBitmap image)
    {
        if (queue.Count >= MaxPendingTurns)
        {
            Status.Text = "已有 64 条待发问题，请等待回答后再截图。";
            return false;
        }
        if (!Attach(image, capture: true)) return false;
        // Screenshot turns never consume a typed follow-up or pasted picture.
        // A paused queue stays paused until its owner explicitly resumes it.
        var attachment = pending[^1];
        var button = Attachments.Children[^1];
        pending.RemoveAt(pending.Count - 1);
        Attachments.Children.Remove(button);
        allowCaptureSend |= queue.Count == 0 && connection != null;
        queue.Enqueue(new Turn("", [attachment], [button], instructions, Capture: true));
        pictureSequence++;
        if (pending.Count == 0)
        {
            try
            {
                using var data = QuestionThumbnail(image,110);
                using var stream = data.AsStream();
                string slices = attachment.Data.Tiles.Count > 1 ? $" · {attachment.Data.Tiles.Count} 段" : "";
                SetCapturePreview(new Bitmap(stream),$"截图 {pictureSequence} · {image.Width} × {image.Height}{slices}");
            }
            catch (Exception error) when (error is IOException or ArgumentException or InvalidOperationException or OutOfMemoryException)
            {
                // The actual turn is intact even if the optional preview fails.
                SetCapturePreview(null);
            }
        }
        RefreshActions();
        if (connection == null)
            Status.Text = $"待发送 {queue.Count} 条 · 请设置模型连接，连接后自动发送";
        else if (running == null && !allowCaptureSend)
            Status.Text = retryHead ? "队列暂停中。点击重试后继续发送待发截图。" : "队列暂停中。点击继续发送待发截图。";
        return true;
    }

    private async void DrainCaptures()
    {
        if (!IsVisible || !allowCaptureSend || connection == null || running != null || closed || configuring || selecting) return;
        allowCaptureSend = false;
        await SubmitAsync();
    }

    private void QueueDraft(object? sender, RoutedEventArgs e)
    {
        if (configuring || selecting || closed) return;
        if (string.IsNullOrWhiteSpace(Draft.Text) && pending.Count == 0)
        {
            Status.Text = "请先输入问题或添加图片。";
            return;
        }

        if (queue.Count >= MaxPendingTurns)
        {
            Status.Text = "已有 64 条待发问题，草稿已保留，请稍后再排队。";
            return;
        }
        if (!FitsDraft(0, false)) return;

        // Detach the actual controls so a failed request can return to the editor
        // without copying large bitmaps or losing the attachment removal handlers.
        queue.Enqueue(new Turn(Draft.Text ?? "", pending.ToArray(), Attachments.Children.ToArray(), instructions));
        if (pending.Count > 0) pictureSequence++;
        Attachments.Children.Clear();
        pending.Clear();
        Draft.Clear();
        RefreshActions();
        FocusDraft();
    }

    private async void SkipFirst(object? sender, RoutedEventArgs e)
    {
        if (running != null || selecting || configuring || !queue.TryPeek(out var first)) return;
        configuring = true;
        try
        {
            if (!await Confirm(this, "移除首条", $"移除这条问题和 {first.Images.Length} 张图片？\n{first.Summary}", "移除") || closed) return;
            queue.Dequeue().Release();
            retryHead = false;
            Transcript.ClearFailure();
            DisplayTurn("");
            RefreshActions();
            Status.Text = queue.Count > 0 ? "已移除首条，点击继续发送剩余问题。" : "已移除首条，草稿保留。";
        }
        finally { configuring = false; if (!closed) FocusDraft(); }
    }

    private async void Submit(object? sender, RoutedEventArgs e) => await SubmitAsync();

#if CLASSIC_NATIVE
    private HttpClient? captureTestTransport { get; set; }
#endif

    private async Task SubmitAsync(HttpClient? transport = null)
    {
#if CLASSIC_NATIVE
        transport ??= captureTestTransport;
#endif
        if (running != null)
        {
            if (!running.IsCancellationRequested) running.Cancel();
            RefreshActions();
            return;
        }
        if (selecting || configuring || closed || !TrySaveEditedRules()) return;
        if (connection == null) { Configure(null, new RoutedEventArgs()); return; }
        if (queue.Count == 0)
        {
            QueueDraft(null, new RoutedEventArgs());
            if (queue.Count == 0) return;
        }
        // Resuming skips QueueDraft. Return keyboard input to the unsent draft
        // now, before the reply arrives and the user might focus another control.
        else FocusDraft();
        allowCaptureSend = false;
        retryHead = false;
        var target = connection;
        while (!closed && queue.TryPeek(out var turn))
        {
            // The rules field stays editable while a reply is in progress.
            // Save new edits before draining the next item, without changing
            // the instructions already captured by an earlier question.
            if (rulesEdited && !TrySaveEditedRules())
            {
                RefreshActions();
                return;
            }
            bool success = await SendTurn(turn, target, transport);
            if (closed) return;
            if (!success)
            {
                DisplayTurn("");
                if (page!=pages.Count-1) ShowPage(pages.Count-1,true);
                retryHead = true;
                if (!turn.Capture && queue.Count == 1 && pending.Count == 0 && string.IsNullOrEmpty(Draft.Text) && !selecting &&
                    turn.Instructions == instructions)
                {
                    queue.Dequeue();
                    Draft.Text = turn.Text;
                    pending.AddRange(turn.Images);
                    foreach (var button in turn.Buttons) Attachments.Children.Add(button);
                    RefreshActions();
                }
                else
                {
                    RefreshActions();
                    Status.Text += " 队列暂停，点击重试后继续。";
                }
                if (!selecting) FocusDraft();
                return;
            }
            queue.Dequeue().Release();
        }
        if (!closed)
        {
            RefreshActions();
            Status.Text = "可以继续截图或输入文字追问。";
        }
    }

    // Reporting each SSE delta via Progress<T> queues one UI callback per
    // fragment, even when rendering is throttled. Drain one batch per frame.
    private sealed class StreamPreview : IProgress<string>
    {
        private readonly System.Text.StringBuilder text = new();
        private bool dirty;

        public void Report(string part)
        {
            if (part.Length == 0) return;
            lock (text)
            {
                text.Append(part);
                dirty = true;
            }
        }

        internal string? ReadChanges(bool includeDisplayed = false)
        {
            lock (text)
            {
                if (!dirty && !includeDisplayed) return null;
                dirty = false;
                return text.ToString();
            }
        }
    }

    private (object[] Messages, int Characters, int First) BuildRequest(Turn turn, object user)
    {
        int first = ContextStart(turn.Cost);
        long characters = turn.Cost;
        var request = new List<object>();
        if (turn.Instructions.Length > 0)
            request.Add(new { role = "system", content = turn.Instructions });
        for (int i = first; i < history.Count; i++)
        {
            characters += history[i].Cost;
            request.Add(history[i].User);
            request.Add(history[i].Answer);
        }
        request.Add(user);
        return (request.ToArray(), checked((int)characters), first);
    }

    private async Task<bool> SendTurn(Turn turn, ChatConnection target, HttpClient? transport)
    {
        fixtureTrace?.Invoke("begin");
        var user = ChatClient.User(turn.Prompt, turn.Images.Select(p => p.Data).ToArray());
        string prefix = $"{turn.Heading}\n{turn.Prompt}\n\n回答\n";
        Transcript.Begin(turn.Heading, turn.Prompt, turn.Images.Select(image=>image.Preview));
        DisplayTurn(prefix);
        using var operation = new CancellationTokenSource();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(operation.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(90));
        running = operation;
        RefreshActions();
        Status.Text = "正在等待回答，可继续输入并排队。";
        var progress = new StreamPreview();
        var timer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        timer.Tick += (_, _) =>
        {
            if (closed || running != operation || deadline.IsCancellationRequested) return;
            if (progress.ReadChanges() is not { } partial) return;
            DisplayTurn(prefix + partial);
            Status.Text = "正在接收回答，可继续输入并排队。";
        };
        timer.Start();
        string? reply = null;
        try
        {
            var request = BuildRequest(turn, user);
            reply = await ChatClient.Complete(target, request.Messages, request.Characters, progress, deadline.Token, fixtureTrace, transport);
            fixtureTrace?.Invoke("ui");
            deadline.Token.ThrowIfCancellationRequested();
            if (closed) return false;
            history.RemoveRange(0, request.First);
            // A later turn has its own system message. History stores just this exchange.
            history.Add(new Exchange(user, new { role = "assistant", content = reply },
                turn.Cost - turn.Instructions.Length + (long)reply.Length));
            history.RemoveRange(0, ContextStart(0));
            DisplayTurn(prefix + reply + "\n\n", commit: true);
            return true;
        }
        catch (OperationCanceledException) { if (!closed) Status.Text = operation.IsCancellationRequested ? "已停止，待发内容保留。" : "请求超时，请重试。"; }
        catch (InvalidDataException ex) { if (!closed) Status.Text = ex.Message; }
        catch (Exception ex)
        {
            if (closed) return false;
            fixtureTrace?.Invoke("error-" + ex.GetType().Name);
            Status.Text = ex is OutOfMemoryException ? "可用内存不足，请减少图片数量后重试。" :
                "无法完成回答，请检查连接和接口格式后重试。";
            if (ex is OutOfMemoryException) return false;
        }
        finally
        {
            timer.Stop();
            running = null;
            fixtureTrace?.Invoke(operation.IsCancellationRequested ? "cancelled" :
                deadline.IsCancellationRequested ? "deadline" : "returned");
        }
        // Keep the preview separate from the committed transcript and model context.
        // A failed retry that received no text must not erase the previous fragment.
        if (!closed)
        {
            string? excerpt=null;
            try
            {
                string? text = reply ?? progress.ReadChanges(includeDisplayed: true);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    // A complete fragment remains available in the paged reader.
                    excerpt=text.Length>PageSize ? text[..PageEnd(text,0)]+"…" : text;
                    interruptedReply = (turn.Summary, text);
                    InterruptedReply.IsVisible = true;
                }
            }
            catch (OutOfMemoryException) { Status.Text += " 内存不足，未能保留回答片段。"; }
            Transcript.RememberFailure(turn.Prompt,excerpt,Status.Text ?? "未能完成回答。");
        }
        return false;
    }
}
