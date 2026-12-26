using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;

namespace FlyPin.Desktop;

public partial class QuestionWindow
{
    private sealed record Turn(string Text, (ChatImage Data, Bitmap Preview)[] Images, Control[] Buttons)
    {
        internal string Prompt => string.IsNullOrWhiteSpace(Text) ? "请分析这些图片。" : Text.Trim();
        internal string Heading => Images.Length == 0 ? "我" : $"我  ·  {Images.Length} 张图";

        internal string Summary
        {
            get
            {
                var text = Prompt.ReplaceLineEndings(" ");
                return text.Length > 72 ? text[..72] + "…" : text;
            }
        }

        internal void Release()
        {
            foreach (var image in Images) image.Preview.Dispose();
        }
    }

    private readonly Queue<Turn> queue = new();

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
        while (queue.TryDequeue(out var turn)) turn.Release();
    }

    private void RefreshActions()
    {
        bool active = running != null;
        bool paused = !active && queue.Count != 0;
        Connect.IsEnabled = Reset.IsEnabled = !active && !selecting;
        Add.IsEnabled = Again.IsEnabled = PasteImage.IsEnabled = !selecting;
        Enqueue.IsVisible = queue.Count > 0;
        Enqueue.IsEnabled = Skip.IsEnabled = !selecting;
        Skip.IsVisible = paused;
        Send.IsEnabled = active || !selecting;
        Send.Content = active ? "停止" : paused ? "继续" : "发送";
        QueueInfo.Text = active ? $"排队 {queue.Count - 1} 条" : paused ? $"待发 {queue.Count} 条" : "";
        ToolTip.SetTip(QueueInfo, queue.Count == 0 ? null : string.Join("\n", queue.Select((item,index) =>
            $"{index+1}. {item.Images.Length} 张图 · {item.Summary}")));
    }

    private void QueueDraft(object? sender, RoutedEventArgs e)
    {
        if (configuring || selecting || closed) return;
        if (string.IsNullOrWhiteSpace(Draft.Text) && pending.Count == 0)
        {
            Status.Text = "请先输入问题或添加图片。";
            return;
        }

        // Detach the actual controls so a failed request can return to the editor
        // without copying large bitmaps or losing the attachment removal handlers.
        queue.Enqueue(new Turn(Draft.Text ?? "", pending.ToArray(), Attachments.Children.ToArray()));
        Attachments.Children.Clear();
        pending.Clear();
        Draft.Clear();
        RefreshActions();
        Draft.Focus();
    }

    private async void SkipFirst(object? sender, RoutedEventArgs e)
    {
        if (running != null || selecting || configuring || !queue.TryPeek(out var first)) return;
        configuring = true;
        try
        {
            if (!await Confirm(this, "移除首条", $"移除这条问题和 {first.Images.Length} 张图片？\n{first.Summary}", "移除") || closed) return;
            queue.Dequeue().Release();
            Display(transcript);
            RefreshActions();
            Status.Text = queue.Count > 0 ? "已移除首条，点击继续发送剩余问题。" : "已移除首条，草稿保留。";
        }
        finally { configuring = false; if (!closed) Draft.Focus(); }
    }

    private async void Submit(object? sender, RoutedEventArgs e) => await SubmitAsync();

    private async Task SubmitAsync()
    {
        if (running != null) { running.Cancel(); return; }
        if (selecting || configuring || closed) return;
        if (connection == null) { Configure(null, new RoutedEventArgs()); return; }
        if (queue.Count == 0) QueueDraft(null, new RoutedEventArgs());
        var target = connection;
        while (!closed && queue.TryPeek(out var turn))
        {
            bool success = await SendTurn(turn, target);
            if (closed) return;
            if (!success)
            {
                Display(transcript);
                if (queue.Count == 1 && pending.Count == 0 && string.IsNullOrEmpty(Draft.Text) && !selecting)
                {
                    queue.Dequeue();
                    Draft.Text = turn.Text;
                    pending.AddRange(turn.Images);
                    foreach (var button in turn.Buttons) Attachments.Children.Add(button);
                    RefreshActions();
                    Send.Content = "重试";
                }
                else
                {
                    RefreshActions();
                    Status.Text += " 队列暂停，点击继续可重试首条。";
                }
                if (!selecting) Draft.Focus();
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

    private async Task<bool> SendTurn(Turn turn, ChatConnection target)
    {
        var user = ChatClient.User(turn.Prompt, turn.Images.Select(p => p.Data).ToArray());
        string prefix = transcript + $"{turn.Heading}\n{turn.Prompt}\n\n回答\n";
        Display(prefix);
        using var operation = new CancellationTokenSource();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(operation.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(90));
        running = operation;
        RefreshActions();
        Status.Text = "正在等待回答，可继续输入并排队。";
        var partial = new System.Text.StringBuilder();
        long lastRender = Environment.TickCount64 - 50;
        var progress = new Progress<string>(part =>
        {
            if (closed || running != operation || deadline.IsCancellationRequested) return;
            partial.Append(part);
            long now = Environment.TickCount64;
            if (now - lastRender < 40) return;
            lastRender = now;
            Display(prefix + partial);
            Status.Text = "正在接收回答，可继续输入并排队。";
        });
        try
        {
            var reply = await ChatClient.Complete(target, [.. messages, user], progress, deadline.Token);
            deadline.Token.ThrowIfCancellationRequested();
            if (closed) return false;
            messages.Add(user);
            messages.Add(new { role = "assistant", content = reply });
            transcript = prefix + reply + "\n\n";
            Display(transcript);
            return true;
        }
        catch (OperationCanceledException) { Status.Text = operation.IsCancellationRequested ? "已停止，待发内容保留。" : "请求超时，请重试。"; }
        catch (InvalidDataException ex) { Status.Text = ex.Message; }
        catch (Exception) { Status.Text = "无法完成回答，请检查连接和接口格式后重试。"; }
        finally { running = null; }
        return false;
    }
}
