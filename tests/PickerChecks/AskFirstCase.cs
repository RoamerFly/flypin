#if CLASSIC_NATIVE
using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;
using static FlyPin.Desktop.TextFixtures;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckAskFirst(IClassicDesktopStyleApplicationLifetime app)
    {
        string[] all=["selection","connect","rules"];
        var requested=Environment.GetEnvironmentVariable("FLYPIN_ASK_FIRST")?.Split(',') ?? all;
        var initial=Portable.Data;
        if (initial!=Path.Combine(Path.GetFullPath(Root),"env","data") || Directory.EnumerateFileSystemEntries(initial).Any() ||
            requested.Except(all).Any() || requested.Distinct().Count()!=requested.Length || questions!=null ||
            source!=null || tray!=null || canReactivate || LanguageService.Vision!=null)
            throw new IOException("Requires a fresh detached editor without a configured connection");
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(22));
        foreach (var id in requested)
        {
            Portable.Data=Directory.CreateDirectory(Path.Combine(Root,"ask-"+id,"env","data")).FullName;
            try
            {
                var chat=new QuestionWindow(this);
                questions=chat;
                await chat.CheckFirstTurn(app,id,()=>SelectFirstQuestion(app,deadline.Token));
            }
            finally
            {
                questions?.Close();
                questions=null;
                Portable.Data=initial;
            }
        }
    }

    private async Task SelectFirstQuestion(IClassicDesktopStyleApplicationLifetime app,CancellationToken token)
    {
        // Start with a generated frame and staged rectangle. No desktop grab,
        // hotkey, real clipboard attachment or reuse of an existing selection.
        using var frame=new SKBitmap(960,640,SKColorType.Bgra8888,SKAlphaType.Premul);
        frame.Erase(SKColors.Magenta);
        var box=new PixelRect(125,118,142,84);
        using (var canvas=new SKCanvas(frame))
        using (var fill=new SKPaint { Color=SKColors.Teal })
            canvas.DrawRect(box.X,box.Y,box.Width,box.Height,fill);
        var area=new PixelRect(0,0,frame.Width,frame.Height);
        RegionAction? selected=null;
        var selection=RegionPicker.Select(frame,area,initial:box,action:value=>selected=value,revoked:token);
        Window? Current()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="选择截图区域" && w.GetVisualDescendants().OfType<RegionPicker>().Any());
        await UntilText(()=>Current() is {Bounds.Width:>300} || selection.IsCompleted,"question selection");
        var host=Current() ?? throw new IOException("No question selector");
        try
        {
            host.UpdateLayout();
            host.GetVisualDescendants().OfType<RegionPicker>().Single().PressFirstAsk();
            if (await selection.WaitAsync(token)!=box || selected!=RegionAction.Ask)
                throw new IOException("Ask action did not return the staged selection");
            SelectionDelivery? delivery=null;
            await UseSelection(frame,area,box,null,false,null,nested:true,directAction:selected,deliver:x=>delivery=x);
            using var item=delivery ?? throw new IOException("No question image");
            if (questions==null) throw new IOException("Question fixture closed");
            await DeliverSelection(item);
        }
        finally { if (host.IsVisible) host.Close(); }
    }
}

internal sealed partial class RegionPicker
{
    internal void PressFirstAsk()
    {
        if (Child?.IsVisible!=true || !toolButtons.TryGetValue(RegionAction.Ask,out var ask) ||
            !ask.IsEffectivelyVisible || !ask.IsEffectivelyEnabled)
            throw new IOException("Selection Ask command unavailable");
        Press(ask);
    }
}

public partial class QuestionWindow
{
    private const string OfflineQuestionUri="https://chat.invalid/v1/chat/completions";
    private const string OfflineQuestionModel="ask-first-fixture";

    private sealed class FirstReply(bool delayFirst) : HttpMessageHandler
    {
        internal readonly ConcurrentQueue<(JsonElement Messages,string RulesOnDisk)> Requests=new();
        internal readonly TaskCompletionSource Resume=new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancel)
        {
            if (request.RequestUri?.AbsoluteUri!=OfflineQuestionUri || request.Headers.Authorization!=null)
                throw new IOException("Unexpected offline destination or credentials");
            using var json=JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(cancel));
            if (json.RootElement.GetProperty("model").GetString()!=OfflineQuestionModel)
                throw new IOException("Unexpected question model");
            Requests.Enqueue((json.RootElement.GetProperty("messages").Clone(),
                File.Exists(InstructionsFile)?File.ReadAllText(InstructionsFile):""));
            if (delayFirst && Requests.Count==1) await Resume.Task.WaitAsync(cancel);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content=new StringContent(
                """{"choices":[{"message":{"content":"离线完成"},"finish_reason":"stop"}]}""",Encoding.UTF8,"application/json") };
        }
    }

    private static bool OnlyQuestion(JsonElement messages,string rule,SKColor expected,int prior=0)
    {
        if (messages.GetArrayLength()!=2+2*prior || messages[0].GetProperty("role").GetString()!="system" ||
            messages[0].GetProperty("content").GetString()!=rule) return false;
        var last=messages[1+2*prior];
        var parts=last.GetProperty("content");
        if (last.GetProperty("role").GetString()!="user" || parts.GetArrayLength()!=2 ||
            parts[0].GetProperty("text").GetString()!="请回答这张截图中的问题。") return false;
        var url=parts[1].GetProperty("image_url").GetProperty("url").GetString()!;
        using var raw=SKBitmap.Decode(Convert.FromBase64String(url[(url.IndexOf(',')+1)..]));
        return raw is {Width:142,Height:84} && raw.Pixels.All(p=>p==expected);
    }

    internal async Task CheckFirstTurn(IClassicDesktopStyleApplicationLifetime app,string id,Func<Task> select)
    {
        if (running!=null || pending.Count!=0 || connection!=null || queue.Count!=0 || SharedRules.Text?.Length>0)
            throw new IOException("Expected a blank offline question");
        using var script=new FirstReply(id=="rules");
        using var mock=new HttpClient(script);
        captureTestTransport=mock;
        if (id!="connect") connection=ChatConnection.Create(OfflineQuestionUri,OfflineQuestionModel,"");
        const string first="请用一句话回答。",next="列出两项依据。";
        using var image=new SKBitmap(142,84,SKColorType.Bgra8888,SKAlphaType.Premul);
        image.Erase(SKColors.Teal);
        Show();
        await UntilText(()=>IsVisible && SharedRules.IsEffectivelyVisible && SharedRules.Bounds.Width>0,
            "inline instructions");
        SharedRules.Text=first;
        await UntilText(()=>instructions==first,"first rules");
        async Task Idle(int count)
        {
            await UntilText(()=>running==null && !configuring && queue.Count==0 && history.Count==count,
                "question "+id+" turns="+count+" "+Status.Text);
        }
        Window? Dialog(string title)=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Owner==this && w.Title==title);
        static Button Action(Window w,string caption)=>w.GetVisualDescendants().OfType<Button>()
            .Single(b=>b.Content as string==caption);
        try
        {
            if (id=="selection")
            {
                const string words="只留在草稿中的文字";
                Draft.Text=words;
                using var pasted=new SKBitmap(77,43,SKColorType.Bgra8888,SKAlphaType.Premul);
                pasted.Erase(SKColors.Orange);
                if (!Attach(pasted)) throw new IOException("Draft fixture rejected");
                var prior=pending.Single();
                var button=Attachments.Children.Single();
                await select();
                await Idle(1);
                Check(OnlyQuestion(script.Requests.Single().Messages,first,SKColors.Teal) &&
                    Draft.Text==words && pending.Single()==prior && ReferenceEquals(Attachments.Children.Single(),button),
                    "F08-10 Ask sends only the selected rectangle and shared rules while retaining text and attachment");
            }
            else if (id=="connect")
            {
                AttachSelection(image);
                var queued=queue.Single();
                Check(queued.Capture && script.Requests.IsEmpty && Status.Text!.Contains("连接后自动发送"),
                    "F08-11 unconfigured capture waits without a request");
                async Task<Window> ConfigureFirst()
                {
                    Press(Connect);
                    await UntilText(()=>Dialog("问答模型连接")!=null,"model dialog "+Status.Text);
                    var dialog=Dialog("问答模型连接")!;
                    var controls=dialog.GetVisualDescendants().OfType<Control>().ToArray();
                    if (controls.OfType<CheckBox>().Any(b=>b.IsChecked==true))
                        throw new IOException("Model and credential storage must be off");
                    var providers=controls.OfType<ComboBox>().Single(c=>AutomationProperties.GetName(c)=="模型服务");
                    providers.SelectedIndex=QuestionModel.Presets.Length-1;
                    TextBox Field(string label)=>controls.OfType<TextBox>().Single(c=>AutomationProperties.GetName(c)==label);
                    Field("完整接口地址").Text=OfflineQuestionUri;
                    Field("视觉模型").Text=OfflineQuestionModel;
                    if (!string.IsNullOrEmpty(Field("API Key").Text))
                        throw new IOException("Unexpected credential in fresh profile");
                    return dialog;
                }
                Press(Action(await ConfigureFirst(),"取消"));
                await UntilText(()=>!configuring,"cancel connection");
                Check(ReferenceEquals(queue.Single(),queued) && connection==null && script.Requests.IsEmpty,
                    "F08-11 cancel retains the original queued capture");
                Press(Action(await ConfigureFirst(),"使用此连接"));
                await Idle(1);
                Check(OnlyQuestion(script.Requests.Single().Messages,first,SKColors.Teal) && !File.Exists(ModelFile) &&
                    connection?.Model==OfflineQuestionModel && !QueueInfo.Text!.Any(),
                    "F08-11 applying the first transient connection sends exactly once without pressing Send");
            }
            else
            {
                AttachSelection(image);
                await UntilText(()=>script.Requests.Count==1 && running!=null,"first reply held");
                SharedRules.Text=next;
                await UntilText(()=>instructions==next,"edit while first answer pending");
                image.Erase(SKColors.Navy);
                AttachSelection(image);
                Check(queue.Select(t=>t.Instructions).SequenceEqual([first,next]) && script.Requests.Count==1,
                    "F08-17 two queued screenshots keep their own inline instructions");
                script.Resume.TrySetResult();
                await Idle(2);
                var requests=script.Requests.ToArray();
                Check(requests.Length==2 && requests[0].RulesOnDisk==first && requests[1].RulesOnDisk==next &&
                    OnlyQuestion(requests[0].Messages,first,SKColors.Teal) &&
                    OnlyQuestion(requests[1].Messages,next,SKColors.Navy,1) &&
                    requests[1].Messages[1].GetRawText()==requests[0].Messages[1].GetRawText() &&
                    requests[1].Messages[2].GetProperty("role").GetString()=="assistant",
                    "F08-17 latest instructions saved before the next send and earlier exchange unchanged");
                Press(Reset);
                if (Status.Text?.Contains("再点一次新对话")==true) Press(Reset);
                else
                {
                    await UntilText(()=>Dialog("新对话")!=null,"new conversation");
                    Press(Action(Dialog("新对话")!,"清空"));
                }
                await Idle(0);
                image.Erase(SKColors.Gold);
                AttachSelection(image);
                await Idle(1);
                Check(script.Requests.Count==3 && SharedRules.Text==next &&
                    OnlyQuestion(script.Requests.Last().Messages,next,SKColors.Gold),
                    "F08-17 new conversation sends the retained rules without previous turns");
            }
        }
        finally
        {
            script.Resume.TrySetResult();
            foreach (var child in OwnedWindows.ToArray()) child.Close();
            Close();
        }
    }
}
#endif
