#if CLASSIC_NATIVE
using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckInterruptedAnswer(IClassicDesktopStyleApplicationLifetime app)
    {
        string[] all=["layout","retry"];
        var selected=Environment.GetEnvironmentVariable("FLYPIN_INTERRUPTED_ANSWER")?.Split(',') ??
            (OperatingSystem.IsWindows() ? ["layout"] : all);
        if (app.MainWindow!=this || !workbench || IsVisible || canReactivate || tray!=null ||
            registered.Count!=0 || source!=null || questions!=null || LanguageService.Vision!=null ||
            Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any() ||
            selected.Except(all).Any() || selected.Distinct().Count()!=selected.Length)
            throw new IOException("Requires detached, empty question check");
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(24));
        foreach (var id in selected)
        {
            var chat=new QuestionWindow(this);
            try
            {
                chat.Show();
                await InkUndoCase.Until(()=>chat.IsVisible && chat.Bounds.Height>400,"interrupted window",stop.Token);
                await chat.InspectInterruption(id,stop.Token);
            }
            finally { chat.Close(); }
        }
    }
}

public partial class QuestionWindow
{
    private const string MissingTail="未完成片段-572";
    private const string AnswerEndpoint="https://answer.invalid/v1/chat/completions";
    private sealed class AnswerScript : HttpMessageHandler
    {
        internal readonly ConcurrentQueue<string> Bodies=new();
        internal readonly TaskCompletionSource Resume=new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            if (request.RequestUri?.AbsoluteUri!=AnswerEndpoint || request.Headers.Authorization!=null)
                throw new IOException("Unexpected destination");
            Bodies.Enqueue(await request.Content!.ReadAsStringAsync(token));
            if (Bodies.Count==1)
            {
                await Resume.Task.WaitAsync(token);
                // Valid delta followed by EOF, without finish_reason or [DONE].
                var delta=JsonSerializer.Serialize(new { choices=new[]{new {delta=new { content=MissingTail }}} });
                return new HttpResponseMessage(HttpStatusCode.OK) {
                    Content=new StringContent("data: "+delta+"\n\n",Encoding.UTF8,"text/event-stream") };
            }
            var reply=Bodies.Count==2 ? "已重新回答" : "追问完成";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content=new StringContent(
                JsonSerializer.Serialize(new { choices=new[]{new {message=new {content=reply},finish_reason="stop"}} }),
                Encoding.UTF8,"application/json") };
        }
    }

    internal async Task InspectInterruption(string id,CancellationToken token)
    {
        if (connection!=null || pending.Count>0 || queue.Count>0 || instructions.Length>0)
            throw new IOException("Expected fresh conversation");
        using var script=new AnswerScript();
        using var transport=new HttpClient(script);
        captureTestTransport=transport;
        using var frame=new SKBitmap(80,38);
        frame.Erase(SKColors.Coral);
        const string unsent="保留我的独立草稿", followup="再解释一下", error="回答传输中断，请重试。";
        Task Wait(Func<bool> ok,string reason)=>InkUndoCase.Until(ok,id+" "+reason,token);
        static void Press(Button button)
        {
            if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled || button.Bounds.Width<=0)
                throw new IOException("Unavailable action "+button.Content);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        Rect Box(Control c)=>new(c.TranslatePoint(default,this) ?? throw new IOException("Detached "+c.Name),c.Bounds.Size);
        Rect[] Anchors()
        {
            UpdateLayout();
            Control[] controls=[Connect,Rules,QueueInfo,Skip,Enqueue,SharedRules,Transcript,AttachmentRow,
                RemovePasted,Draft,Reset,Again,Send];
            return controls.Select(Box).ToArray();
        }
        var rows=(StackPanel)Transcript.Content!;
        bool Card(string name,string text)=>rows.Children.OfType<Border>().Any(b=>b.Name==name &&
            b.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.Text==text));
        AttachSelection(frame);
        connection=ChatConnection.Create(AnswerEndpoint,"synthetic","");
        var before=Anchors();
        Press(Send);
        await Wait(()=>running!=null && script.Bodies.Count==1,"hold initial SSE");
        if (id=="retry")
        {
            Draft.Text=followup;
            UpdateLayout();
            Press(Enqueue);
        }
        Draft.Text=unsent;
        script.Resume.TrySetResult();
        await Wait(()=>running==null && retryHead && InterruptedReply.IsVisible,"interrupted fragment and retry");
        UpdateLayout();
        Check((string?)Send.Content=="重试" && Send.IsEnabled && Latest.IsVisible &&
            Status.Text?.Contains(error)==true && Card("errorBubble","发送失败 · 可重试") &&
            Card("errorBubble",error) && Card("answerBubble","截图 1 的回答（未完成）") &&
            Card("answerBubble",MissingTail) && Card("questionBubble","截图 1") &&
            rows.GetVisualDescendants().OfType<Image>().Count(i=>i.Name=="screenshotThumbnail")==1,
            "F08-22 "+id+" failed screenshot, labelled incomplete reply, error and primary retry action");
        if (id=="retry")
        {
            Check(history.Count==0 && queue.Count==2 && Draft.Text==unsent &&
                script.Bodies.Count==1 && !string.Concat(pages).Contains(MissingTail),
                "F08-21/22/24 unexpected EOF preserves queue and independent draft, no fragment committed");
            Press(Send);
            await Wait(()=>running==null && queue.Count==0 && history.Count==2,"drain retried head and follow-up");
            var bodies=script.Bodies.ToArray();
            Check(bodies.Length==3 && bodies[0]==bodies[1] && (string?)Send.Content=="发送" &&
                !string.Concat(pages).Contains(MissingTail) && Draft.IsEnabled && Draft.Text==unsent,
                "F08-21/22/24 exactly one byte-equivalent retry, input restored, unsent text preserved");
            using var first=JsonDocument.Parse(bodies[0]);
            using var last=JsonDocument.Parse(bodies[2]);
            var request=first.RootElement.GetProperty("messages");
            var messages=last.RootElement.GetProperty("messages");
            var uri=request[0].GetProperty("content")[1].GetProperty("image_url").GetProperty("url").GetString()!;
            using var decoded=SKBitmap.Decode(Convert.FromBase64String(uri[ChatImage.Prefix.Length..]));
            Check(request.GetArrayLength()==1 && request[0].GetProperty("role").GetString()=="user" &&
                decoded.Width==80 && decoded.Height==38 && decoded.Pixels.All(c=>c==SKColors.Coral) &&
                messages.GetArrayLength()==3 && messages[0].GetRawText()==request[0].GetRawText() &&
                messages[1].GetProperty("role").GetString()=="assistant" &&
                messages[1].GetProperty("content").GetString()=="已重新回答" &&
                messages[2].GetProperty("role").GetString()=="user" && messages[2].GetProperty("content").GetString()==followup &&
                rows.Children.OfType<Border>().Count(b=>b.Name=="questionBubble")==2 &&
                !rows.Children.OfType<Border>().Any(b=>b.Name=="errorBubble"),
                "F08-21/22 image then follow-up, only complete answer in history, no duplicate question or stale error");
            return;
        }

        // Windows Q already covered stream semantics. Only exercise UI placement
        // and the independent reader here, including its clean-up path.
        Check(before.SequenceEqual(Anchors()),"F08-22 interrupted reader leaves default controls in place");
        Press(Latest);
        await Snap(this,"interrupted-normal");
        Check(Card("errorBubble",error) && Card("answerBubble",MissingTail),"F08-22 latest retains failed turn");
        async Task Reader(bool clear)
        {
            Press(InterruptedReply);
            Window? Active()=>OwnedWindows.SingleOrDefault(w=>w.Title=="截图问答 · 未完成回答" && w.IsVisible);
            await Wait(()=>Active() is { } w && w.Bounds.Height>250,"fragment reader");
            var dialog=Active()!;
            dialog.UpdateLayout();
            Check(dialog.GetVisualDescendants().OfType<TextBox>().Any(b=>b.IsReadOnly && b.Text==MissingTail),
                "F08-22 reader presents only incomplete text, "+(clear?"clear":"close"));
            if (!clear) await Snap(dialog,"interrupted-reader");
            Press(dialog.GetVisualDescendants().OfType<Button>().Single(b=>(b.Content as string)==(clear?"清除片段":"关闭")));
            await Wait(()=>Active()==null && !configuring && IsEnabled,"return from reader");
        }
        await Reader(false);
        Width=385; Height=450;
        await Wait(()=>Math.Abs(ClientSize.Width-385)<1.6 && Math.Abs(ClientSize.Height-450)<1.6,"minimum window");
        await Snap(this,"interrupted-minimum");
        var narrow=Anchors();
        var action=Box(InterruptedReply);
        Check(action.Width>=76 && action.Right<=Box(Skip).Left && Box(Skip).Right<=Box(Enqueue).Left &&
            Box(Enqueue).Right<=ClientSize.Width && Box(QueueInfo).Right<=action.Left && Box(Send).Right<=ClientSize.Width,
            "F08-22 reader, queue and retry accessible at 385x450");
        await Reader(true);
        Check(narrow.SequenceEqual(Anchors()) && !InterruptedReply.IsVisible && interruptedReply==null &&
            !Card("answerBubble",MissingTail) && Card("errorBubble",error) && Draft.Text==unsent &&
            (string?)Send.Content=="重试" && queue.Count==1 && script.Bodies.Count==1,
            "F08-22 clear removes only incomplete reply, keeps retry and anchors without resubmission");
        await Snap(this,"interrupted-cleared");
    }
}
#endif
