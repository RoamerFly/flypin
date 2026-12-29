#if CLASSIC_NATIVE
using System.Net;
using System.Text;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // Windows Q already covered the response and history boundaries. Run only
    // the selected missing path in each CI desktop with a private transport.
    internal async Task CheckQuestionBoundary(IClassicDesktopStyleApplicationLifetime app)
    {
        if (app.MainWindow!=this || Portable.Data!=Path.Combine(Root,"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any() || IsVisible || canReactivate ||
            source!=null || tray!=null || registered.Count!=0) throw new IOException("Expected an isolated chat");
        var chat=new QuestionWindow(this);
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(24));
        try
        {
            chat.Show();
            await InkUndoCase.Until(()=>chat.IsVisible && chat.Bounds.Height>300,"mount chat",limit.Token);
            await chat.BoundaryScenario(Environment.GetEnvironmentVariable("FLYPIN_QUESTION_BOUNDARY") ?? "",limit.Token);
        }
        finally { if (chat.IsVisible) chat.Close(); }
    }
}

public partial class QuestionWindow
{
    private sealed class TestReplyStream(byte[] payload):MemoryStream(payload,false)
    {
        public override bool CanSeek => false;
    }

    private sealed class BoundaryTransport(string route):HttpMessageHandler
    {
        internal int Calls;
        internal readonly TaskCompletionSource Entered=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Finish=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Cancelled=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal string? Initial;
        internal string? Retry;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            if (request.RequestUri?.AbsoluteUri!=OfflineQuestionUri || request.Headers.Authorization!=null)
                throw new IOException("Unexpected chat destination");
            int no=Interlocked.Increment(ref Calls);
            var body=await request.Content!.ReadAsStringAsync(token);
            if (no==1) Initial=body;
            else if (no==2) Retry=body;
            else throw new IOException("Repeated question");
            const string full="""{"choices":[{"message":{"content":"边界核对"},"finish_reason":"stop"}]}""";
            if (no==1 && route is "exit" or "stop")
            {
                using var callback=token.Register(()=>Cancelled.TrySetResult());
                Entered.TrySetResult();
                // Simulate a response already in transit even after cancellation.
                await Finish.Task.WaitAsync(TimeSpan.FromSeconds(10));
            }
            bool events=route=="stream";
            string text=events
                ? "data: {\"choices\":[{\"delta\":{\"content\":\"半句\"}}]}\n\n"
                : full;
            if (events && no==2) text+="data: [DONE]\n\n";
            byte[] bytes=Encoding.UTF8.GetBytes(text);
            if (route is "ordinary" or "stream")
            {
                int end=4*1024*1024+(no==1?1:0);
                int start=bytes.Length;
                Array.Resize(ref bytes,end);
                Array.Fill(bytes,(byte)' ',start,end-start);
                if (events && no==2)
                {
                    // Place the end marker last so the reader really consumes the full limit.
                    int marker=Encoding.UTF8.GetByteCount("data: [DONE]\n\n");
                    Array.Fill(bytes,(byte)' ',start-marker,marker);
                    bytes[end-marker-1]=(byte)'\n';
                    Encoding.UTF8.GetBytes("data: [DONE]\n\n").CopyTo(bytes,end-marker);
                }
            }
            var content=new StreamContent(new TestReplyStream(bytes));
            content.Headers.ContentType=new(events?"text/event-stream":"application/json");
            return new HttpResponseMessage(HttpStatusCode.OK){Content=content};
        }
    }

    internal async Task BoundaryScenario(string route,CancellationToken token)
    {
        if (connection!=null || instructions.Length!=0 || queue.Count!=0 || pending.Count!=0)
            throw new IOException("Fresh chat required");
        if (route=="context")
        {
            history.Add(new Exchange("older","A",4));
            history.Add(new Exchange("recent","B",6));
            var turn=new Turn("字",[],[]);
            var complete=BuildRequest(turn, "new");
            Check(complete.Characters==11 && complete.Messages.SequenceEqual(new object[]{"older","A","recent","B","new"}) &&
                ContextStart(15_999_990)==0 && ContextStart(15_999_991)==1 && ContextStart(15_999_995)==2,
                "F08-21 16M budget keeps complete contiguous pairs, oldest first");
            history.Clear();
            Draft.Text="图";
            Check(FitsDraft(15_999_999,true) && !FitsDraft(16_000_000,true) && Status.Text!.Contains("单条问题过大"),
                "F08-21 single question boundary is inclusive");
            var large=new Turn(new string('a',10_000_000),[],[]);
            queue.Enqueue(large);
            queue.Enqueue(large);
            Check(FitsDraft(11_999_999,true) && !FitsDraft(12_000_000,true) && Status.Text!.Contains("待发内容过多"),
                "F08-21 32M queue limit including pending draft");
            return;
        }
        if (route=="suffix")
        {
            for (int i=0;i<13;i++) history.Add(new Exchange("q"+i,"a"+i,6));
            var bounded=BuildRequest(new Turn("current",[],[],"rule"),"latest");
            Check(bounded.First==1 && bounded.Messages.Length==26 && bounded.Messages[1].Equals("q1") &&
                bounded.Messages[^2].Equals("a12") && bounded.Messages[^1].Equals("latest"),
                "F08-21 complete latest 12 pairs after instructions, then current question");
            return;
        }
        if (route is not ("ordinary" or "stream" or "stop" or "exit")) throw new ArgumentException(route);
        using var handler=new BoundaryTransport(route);
        using var transport=new HttpClient(handler);
        captureTestTransport=transport;
        connection=ChatConnection.Create(OfflineQuestionUri,OfflineQuestionModel,"");
        const string prompt="独立草稿";
        Draft.Text=prompt;
        if (route=="exit")
        {
            async Task Decide(string caption)
            {
                Reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Window? Dialog()=>OwnedWindows.SingleOrDefault(w=>w.Title=="新对话" && w.IsVisible);
                await InkUndoCase.Until(()=>Dialog()!=null,"reset confirmation",token);
                Dialog()!.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string==caption)
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await InkUndoCase.Until(()=>!configuring,"reset done",token);
            }
            await Decide("取消");
            Check(Draft.Text==prompt,"F08-23 cancelled clear retains unsent text");
            await Decide("清空");
            Check(string.IsNullOrEmpty(Draft.Text) && history.Count==0 && pending.Count==0 && queue.Count==0,
                "F08-23 confirmed new chat discards draft");
            Draft.Text=prompt;
        }
        Task sending=SubmitAsync();
        if (route is "stop" or "exit")
        {
            await handler.Entered.Task.WaitAsync(token);
            try
            {
                if (route=="exit")
                {
                    Check(!Reset.IsEnabled,"F08-23 active reply cannot be cleared in flight");
                    Close();
                }
                else Send.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await handler.Cancelled.Task.WaitAsync(token);
            }
            finally { handler.Finish.TrySetResult(); }
        }
        await sending.WaitAsync(token);
        if (route=="exit")
        {
            Check(closed && running==null && connection==null && history.Count==0 && queue.Count==0 &&
                interruptedReply==null && string.IsNullOrEmpty(Draft.Text) && handler.Calls==1,
                "F08-23 late answer after close cannot revive session");
            return;
        }
        Check(running==null && Draft.Text==prompt && Draft.IsEffectivelyEnabled && Send.IsEffectivelyEnabled &&
            queue.Count==0 && history.Count==0 && handler.Calls==1 &&
            Status.Text?.Contains(route=="stop"?"已停止":"4 MB")==true,
            "F08-24 "+route+" preserves editable question and shows reason "+Status.Text);
        if (route=="stream")
            Check(interruptedReply?.Text=="半句","F08-24 streamed fragment survives limit error");
        await SubmitAsync().WaitAsync(token);
        Check(handler.Calls==2 && handler.Initial==handler.Retry && running==null &&
            history.Count==1 && queue.Count==0 && string.IsNullOrEmpty(Draft.Text),
            "F08-24 "+route+" single exact retry commits one reply "+Status.Text);
    }
}
#endif
