using Avalonia.Controls;
using Avalonia.Interactivity;
using SkiaSharp;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task<string> CheckChatInterruption(string directory, CancellationToken stop)
    {
        string previous = Portable.Data;
        Portable.Data = Directory.CreateDirectory(Path.Combine(directory, Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var chat = new QuestionWindow(this);
            chat.Show();
            try { await chat.CheckInterruptedTurns(stop); }
            finally { chat.Close(); }
            if (CaptureDialog != null) throw new IOException("Unfinished reply left a capture handler");
            return "in-memory chat, interrupted SSE, retry, stop, isolated preview, retained queue, finish_reason, DONE, JSON";
        }
        finally { Portable.Data = previous; }
    }
}

public partial class QuestionWindow
{
    private sealed class PausedAnswer(byte[] data) : MemoryStream(data)
    {
        internal readonly TaskCompletionSource Waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (Position < Length) return await base.ReadAsync(buffer, token);
            Waiting.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
            return 0;
        }
    }

    // No HttpClientHandler, sockets, credentials, or clipboard access.
    private sealed class ScriptedChat : HttpMessageHandler
    {
        internal readonly List<JsonElement> Requests = [];
        private static string Delta(string value) =>
            "data: " + JsonSerializer.Serialize(new { choices = new[] { new { delta = new { content = value } } } }) + "\n\n";
        internal readonly PausedAnswer Paused = new(Encoding.UTF8.GetBytes(Delta("停止片段")));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            using var json = JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(token));
            Requests.Add(json.RootElement.GetProperty("messages").Clone());
            static HttpContent Sse(string data) => new StringContent(data, Encoding.UTF8, "text/event-stream");
            static HttpContent Answer(string text) => new StringContent(JsonSerializer.Serialize(
                new { choices = new[] { new { message = new { content = text } } } }), Encoding.UTF8, "application/json");
            if (Requests.Count == 3) return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            HttpContent response = Requests.Count switch
            {
                1 => Answer("已完成"),
                2 => Sse(Delta("断流片段")),
                4 => Sse(Delta("重试成功") + "data: {\"choices\":[{\"delta\":null,\"finish_reason\":\"stop\"}]}"),
                5 => Sse(Delta("排队完成") + "data: [DONE]\n\n"),
                6 => new StreamContent(Paused) { Headers = { ContentType = new MediaTypeHeaderValue("text/event-stream") } },
                7 => Answer("停止后重试成功"),
                _ => throw new IOException("Unexpected extra turn")
            };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = response };
        }
    }

    internal async Task CheckInterruptedTurns(CancellationToken stop)
    {
        ClearImages();
        connection = ChatConnection.Create("https://chat.invalid/v1/chat/completions", "offline", "");
        var script = new ScriptedChat();
        using var transport = new HttpClient(script);
        using var sample = new SKBitmap(16, 8);
        sample.Erase(SKColors.Teal);
        Draft.Text = "第一问";
        QueueDraft(null, new());
        AttachSelection(sample);
        Draft.Text = "图片分析";
        QueueDraft(null, new());
        Draft.Text = "后续问题";
        QueueDraft(null, new());
        Draft.Text = "保留草稿";
        await SubmitAsync(transport).WaitAsync(stop);
        if (history.Count != 1 || queue.Count != 2 || queue.Peek().Images.Length != 1 ||
            Draft.Text != "保留草稿" || !InterruptedReply.IsVisible || Status.Text?.Contains("中断") != true ||
            !string.Concat(pages).EndsWith("已完成\n\n"))
            throw new IOException("Premature EOF committed an answer or lost a pending turn");
        InterruptedReply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var modal = OwnedWindows.OfType<Window>().Single(w => w.IsVisible);
        if (((Grid)modal.Content!).Children.OfType<TextBox>().Single().Text != "断流片段")
            throw new IOException("Partial answer unavailable for review");
        modal.Close();
        while (configuring) await Task.Delay(10, stop);
        await SubmitAsync(transport).WaitAsync(stop);
        if (queue.Count != 2 || interruptedReply?.Text != "断流片段" || Status.Text?.Contains("503") != true)
            throw new IOException("A failed retry discarded the fragment");
        await SubmitAsync(transport).WaitAsync(stop);
        if (history.Count != 3 || queue.Count != 0 || Draft.Text != "保留草稿" ||
            interruptedReply?.Text != "断流片段" || !string.Concat(pages).EndsWith("排队完成\n\n"))
            throw new IOException("Retry failed to commit finish_reason or DONE exactly once");

        AttachSelection(sample);
        var image = pending.Single();
        var stopped = SubmitAsync(transport);
        await Task.WhenAny(stopped, script.Paused.Waiting.Task).WaitAsync(stop);
        if (running == null) throw new IOException("The simulated live answer closed prematurely");
        await SubmitAsync(transport);
        await stopped.WaitAsync(stop);
        if (history.Count != 3 || queue.Count != 0 || interruptedReply?.Text != "停止片段" ||
            pending.Single() != image || Draft.Text != "保留草稿" || !Equals(Send.Content, "重试"))
            throw new IOException("Stop did not restore the editable question");
        await SubmitAsync(transport).WaitAsync(stop);
        var requests = script.Requests;
        if (history.Count != 4 || !requests.Select(r => r.GetArrayLength()).SequenceEqual(new[] { 1, 3, 3, 3, 5, 7, 7 }) ||
            requests[1].GetRawText() != requests[2].GetRawText() || requests[1].GetRawText() != requests[3].GetRawText() ||
            requests[5].GetRawText() != requests[6].GetRawText() || string.Concat(pages).Contains("片段") ||
            requests.SelectMany(r => r.EnumerateArray()).Any(m => m.GetProperty("content").ToString().Contains("片段")))
            throw new IOException("Retry duplicated a message or included an interrupted answer");
        Reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        OwnedWindows.OfType<Window>().Single(w => w.Title == "新对话").Close(true);
        while (configuring) await Task.Delay(10, stop);
        if (interruptedReply != null || InterruptedReply.IsVisible || history.Count != 0)
            throw new IOException("Unfinished reply survived a new conversation");
    }
}
