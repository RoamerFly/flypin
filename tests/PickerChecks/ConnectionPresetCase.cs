#if CLASSIC_NATIVE
using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private sealed partial class PreferenceEditor
    {
        internal void OpenVisionFixture() =>
            OpenDraft(new PreferenceDraft { Quick=QuickOptions.Defaults with { Folder=Root } },"视觉识别");
        internal bool VisionMatches(string address,string model,string token) =>
            draft.VisionAddress==address && draft.Model==model && draft.VisionKey==token;
    }

    private const string ProbeUrl="https://vision.invalid/v1/chat/completions";
    private sealed class ProbeHandler(bool hold) : HttpMessageHandler
    {
        internal readonly ConcurrentQueue<bool> Samples=new();
        internal readonly TaskCompletionSource Cancelled=new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancel)
        {
            using var json=JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(cancel));
            var body=json.RootElement;
            var messages=body.GetProperty("messages");
            var parts=messages[0].GetProperty("content");
            var uri=parts[1].GetProperty("image_url").GetProperty("url").GetString()!;
            using var image=SKBitmap.Decode(Convert.FromBase64String(uri[ChatImage.Prefix.Length..]));
            using var sample=LanguageService.Sample();
            Samples.Enqueue(request.Method==HttpMethod.Post && request.RequestUri?.AbsoluteUri==ProbeUrl &&
                request.Headers.Authorization==null && body.GetProperty("model").GetString()=="probe-fixture" &&
                messages.GetArrayLength()==1 && messages[0].GetProperty("role").GetString()=="user" &&
                parts.GetArrayLength()==2 && parts[0].GetProperty("type").GetString()=="text" &&
                parts[0].GetProperty("text").GetString()=="Read the exact text in the supplied image. Return only the text." &&
                parts[1].GetProperty("type").GetString()=="image_url" && uri.StartsWith(ChatImage.Prefix,StringComparison.Ordinal) &&
                image.Width==410 && image.Height==100 && image.Pixels.SequenceEqual(sample.Pixels));
            if (hold)
            {
                try { await Task.Delay(Timeout.Infinite,cancel); }
                catch (OperationCanceledException) { Cancelled.TrySetResult(); throw; }
            }
            var text=Samples.Count==1 ? "FLYPIN 8246" : "FLYPIN 8245";
            return new HttpResponseMessage(Samples.Count==3 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK)
            {
                Content=new StringContent(JsonSerializer.Serialize(new { choices=new[] {
                    new { message=new { content=text },finish_reason="stop" } } }),Encoding.UTF8,"application/json")
            };
        }
    }

    internal async Task CheckConnectionPreset(IClassicDesktopStyleApplicationLifetime app)
    {
        if (app.MainWindow!=this || !workbench || IsVisible || canReactivate || tray!=null || registered.Count!=0 ||
            source!=null || questions!=null || LanguageService.Vision!=null ||
            Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any()) throw new IOException("Isolated blank host required");
        string[] all=["settings","chat","verify","reset"];
        var selected=Environment.GetEnvironmentVariable("FLYPIN_CONNECTION_PRESET")?.Split(',') ?? all;
        if (selected.Except(all).Any() || selected.Distinct().Count()!=selected.Length)
            throw new IOException("Unknown or repeated connection case");
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(26));
        Task Wait(Func<bool> ready,string reason)=>InkUndoCase.Until(ready,reason,deadline.Token);
        static void Press(Button button)
        {
            if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled) throw new IOException("Inactive "+button.Name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        Window? Dialog(string title)=>app.Windows.SingleOrDefault(w=>w.Title==title && w.IsVisible);
        foreach (var id in selected)
        {
            using var handler=new ProbeHandler(id=="reset");
            using var sink=new HttpClient(handler);
            QuestionWindow? chat=null;
            Window? owner=null;
            PreferenceEditor? editor=null;
            Task<bool>? modal=null;
            try
            {
                if (id is "settings" or "reset")
                {
                    var page=new ClassicPreferences();
                    editor=new PreferenceEditor(this,page);
                    editor.OpenVisionFixture();
                    owner=page;
                    modal=ShowSettingsDialog(page,this);
                }
                else
                {
                    chat=new QuestionWindow(this);
                    chat.Show();
                    await Wait(()=>chat.IsVisible && chat.Bounds.Height>200,"question frame");
                    chat.OpenConnectionFixture(sink,id=="verify");
                    await Wait(()=>Dialog("问答模型连接")!=null,"model dialog");
                    owner=Dialog("问答模型连接")!;
                }
                await Wait(()=>owner.IsVisible && owner.Bounds.Height>200,id+" controls mounted");
                var panel=owner.GetVisualDescendants().OfType<VisionConnection>().Single();
                panel.ProbeTransport=sink;
                T Field<T>(string name) where T:Control=>panel.GetVisualDescendants().OfType<T>().Single(c=>c.Name==name);
                var provider=Field<ComboBox>("visionProvider");
                var models=Field<ComboBox>("visionModels");
                var url=Field<TextBox>("endpoint");
                var model=Field<TextBox>("model");
                var key=Field<TextBox>("key");
                var verify=Field<Button>("verifyVision");
                if (id is "settings" or "chat")
                {
                    void Require(bool ok,string detail)=>Check(ok,"F08-18 "+id+" "+detail);
                    string[] names=["DeepSeek","智谱 GLM","OpenAI","自定义接口（兼容 OpenAI）"];
                    string[] endpoints=["https://api.deepseek.com/chat/completions",
                        "https://open.bigmodel.cn/api/paas/v4/chat/completions","https://api.openai.com/v1/chat/completions"];
                    string[][] expected=[["deepseek-flash"],["glm-4.6v-flash","glm-4.6v-flashx","glm-4.6v"],
                        ["gpt-5.4-mini","gpt-5.4-nano"]];
                    Require(provider.SelectedIndex==0 && provider.Items.OfType<string>().SequenceEqual(names) &&
                        (editor==null || editor.VisionMatches("","","")) && panel.Hint.Text=="验证只发送内置测试图。" &&
                        (string?)verify.Content=="验证连接" && key.PasswordChar=='●',"defaults do not activate service");
                    await Snap(owner,"preset-"+id);
                    for (int i=0;i<expected.Length;i++)
                    {
                        provider.SelectedIndex=i;
                        owner.UpdateLayout();
                        Require(models.Items.OfType<string>().SequenceEqual(expected[i]) && models.SelectedIndex==0 &&
                            panel.Endpoint==endpoints[i] && panel.Model==expected[i][0] && panel.Key.Length==0 &&
                            models.IsEffectivelyVisible && !url.IsEffectivelyVisible && !model.IsEffectivelyVisible &&
                            panel.Height==216 && verify.IsEffectivelyVisible,names[i]+" reset and ordered model list");
                        key.Text="synthetic";
                        models.SelectedIndex=expected[i].Length-1;
                        Require(panel.Current().Model==expected[i][^1] && panel.Key=="synthetic" &&
                            (editor==null || editor.VisionMatches(endpoints[i],expected[i][^1],"synthetic")),
                            names[i]+" model change keeps same-service key");
                    }
                    provider.SelectedIndex=3;
                    owner.UpdateLayout();
                    Require(!models.IsEffectivelyVisible && url.IsEffectivelyVisible && model.IsEffectivelyVisible &&
                        panel.Height==268 && panel.Endpoint=="http://127.0.0.1:1234/v1/chat/completions" &&
                        panel.Model.Length==0 && panel.Key.Length==0,"custom fields and loopback default");
                    model.Text="probe-fixture";
                    key.Text="synthetic";
                    url.Text=ProbeUrl;
                    Require(panel.Key.Length==0 && panel.Current().Address.AbsoluteUri==ProbeUrl &&
                        (editor==null || editor.VisionMatches(ProbeUrl,"probe-fixture","")),"address edit clears key");
                    provider.SelectedIndex=0;
                    provider.SelectedIndex=3;
                    Require(panel.Endpoint==ProbeUrl && panel.Model=="probe-fixture" && panel.Key.Length==0 &&
                        handler.Samples.IsEmpty,"return to custom without submitting anything");
                    await Snap(owner,"preset-"+id+"-custom");
                    continue;
                }
                provider.SelectedIndex=3;
                url.Text=ProbeUrl;
                model.Text="probe-fixture";
                owner.UpdateLayout();
                if (panel.ProbeTransport!=sink || panel.Current().Address.AbsoluteUri!=ProbeUrl || panel.Key.Length!=0)
                    throw new IOException("Missing in-memory transport");
                if (id=="reset")
                {
                    Press(verify);
                    await Wait(()=>!handler.Samples.IsEmpty,"pending validation received");
                    Check(!verify.IsEnabled && (string?)verify.Content=="验证中…" &&
                        panel.Hint.Text=="正在检查图片识别能力…","F08-19 pending validation blocks double submit");
                    url.Text="https://other.invalid/v1/chat/completions";
                    await Wait(()=>handler.Cancelled.Task.IsCompleted && verify.IsEnabled,"cancel stale validation");
                    await Snap(owner,"preset-reset");
                    Check(handler.Samples.Single() && (string?)verify.Content=="验证连接" &&
                        panel.Hint.Text=="验证只发送内置测试图。" && Dialog("验证视觉连接")==null,
                        "F08-19 changing endpoint discards outstanding result");
                    continue;
                }
                Press(verify);
                await Wait(()=>verify.IsEnabled && (string?)verify.Content=="验证通过","successful validation");
                Check(panel.Hint.Text=="已连接，图片识别正常。" && handler.Samples.Single() &&
                    chat!.ConnectionDraftIntact(),"F08-19 successful validation only sends built-in pixels and prompt");
                await Snap(owner,"preset-success");
                int count=1;
                foreach (var reason in new[]{"未正确读出","HTTP 503"})
                {
                    Press(verify);
                    await Wait(()=>Dialog("验证视觉连接")!=null,"validation failure "+reason);
                    var alert=Dialog("验证视觉连接")!;
                    count++;
                    Check(alert.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.Text?.Contains(reason)==true) &&
                        panel.Hint.Text=="验证失败，请检查连接。" && handler.Samples.Count==count &&
                        handler.Samples.All(valid=>valid) && chat!.ConnectionDraftIntact(),
                        "F08-19 isolated validation and failure detail "+reason);
                    await Snap(alert,"preset-error-"+count);
                    Press(alert.GetVisualDescendants().OfType<Button>().Single(b=>(b.Content as string)=="确定"));
                    await Wait(()=>Dialog("验证视觉连接")==null && verify.IsEnabled && (string?)verify.Content=="重新验证",
                        "retry after "+reason);
                }
            }
            finally
            {
                Dialog("验证视觉连接")?.Close(false);
                if (owner?.IsVisible==true) owner.Close(false);
                if (modal!=null) await modal.WaitAsync(deadline.Token);
                if (chat?.IsVisible==true) chat.Close();
            }
        }
    }
}

public partial class QuestionWindow
{
    internal void OpenConnectionFixture(HttpClient sink,bool withDraft)
    {
        captureTestTransport=sink;
        if (withDraft)
        {
            using var sample=new SKBitmap(47,29);
            sample.Erase(SKColors.Coral);
            if (!Attach(sample)) throw new IOException("Could not stage draft image");
            Draft.Text="私有测试草稿";
        }
        Connect.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    internal bool ConnectionDraftIntact() => pending.Count==1 && queue.Count==0 && running==null &&
        connection==null && Draft.Text=="私有测试草稿";
}
#endif
