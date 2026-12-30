#if CLASSIC_NATIVE
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FlyPin.Core;
using SkiaSharp;
using Evidence=FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private const string TranslationTestAddress="https://translator.invalid/v1/chat/completions";
    private const string TranslationTestKey="fixture-custom-secret";
    private const string YoudaoTestKey="fixture-youdao-secret";
    private const string TranslationTestApp="fixture-youdao-app";
    private const string QuestionTestKey="fixture-independent-question";

    private sealed class TranslationTestHandler : HttpMessageHandler
    {
        internal bool Fail;
        internal int Youdao,Custom;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            bool custom=request.RequestUri?.AbsoluteUri==TranslationTestAddress;
            string text=await request.Content!.ReadAsStringAsync(token);
            if (text.Contains(QuestionTestKey) || text.Contains(YoudaoTestKey) || request.Method!=HttpMethod.Post)
                throw new IOException("Unexpected translation request fields");
            string encoded;
            if (custom)
            {
                using var doc=JsonDocument.Parse(text);
                var json=doc.RootElement;
                if (json.GetProperty("model").GetString()!="test-translator" ||
                    request.Headers.Authorization?.Parameter!=TranslationTestKey || text.Contains(TranslationTestApp))
                    throw new IOException("Wrong custom translation connection");
                encoded=json.GetProperty("messages")[0].GetProperty("content")[1].GetProperty("image_url")
                    .GetProperty("url").GetString()![ChatImage.Prefix.Length..];
                Custom++;
            }
            else
            {
                var form=text.Split('&').Select(p=>p.Split('=',2)).ToDictionary(p=>p[0],p=>WebUtility.UrlDecode(p[1]));
                if (request.RequestUri?.Host!="openapi.youdao.com" || request.Headers.Authorization!=null ||
                    form["appKey"]!=TranslationTestApp || form["sign"].Length!=64 || text.Contains(TranslationTestKey))
                    throw new IOException("Wrong Youdao translation connection");
                encoded=form["q"];
                Youdao++;
            }
            using var image=SKBitmap.Decode(Convert.FromBase64String(encoded));
            using var sample=LanguageService.Sample();
            if (image.Width!=410 || image.Height!=100 || !image.Pixels.SequenceEqual(sample.Pixels))
                throw new IOException("Translation check did not use its built-in image");
            string reply=custom ? """{"choices":[{"message":{"content":"fixture result"},"finish_reason":"stop"}]}""" :
                """{"errorCode":"0","resRegions":[{"tranContent":"fixture result"}]}""";
            return new HttpResponseMessage(Fail ? HttpStatusCode.Forbidden : HttpStatusCode.OK)
            { Content=new StringContent(reply,Encoding.UTF8,"application/json") };
        }
    }

    private sealed partial class PreferenceEditor
    {
        internal void TranslationProfileDraft(ChatConnection chat)
        {
            unavailable["login"]=unavailable["menu"]=unavailable["documents"]=unavailable["privacy"]="isolated";
            OpenDraft(new PreferenceDraft { Translation=LanguageService.Current,VisionAddress=chat.Address.AbsoluteUri,
                Model=chat.Model,VisionKey=chat.Token,Quick=QuickOptions.Defaults with { Folder=Evidence.Root } },"视觉识别");
        }
        internal bool TranslationDraftPrivate(ChatConnection chat) => draft.VisionAddress==chat.Address.AbsoluteUri &&
            draft.VisionKey==chat.Token && draft.Model==chat.Model && NoTranslationSecrets(Encoding.UTF8.GetString(ExportDraft()));

        internal async Task CheckProviderSwitchConsent()
        {
            foreach (bool remember in new[]{false,true})
            {
                var before=draft.Copy();
                before.RememberTranslation=remember;
                using var xml=new MemoryStream("<Preferences><CustomTranslation>true</CustomTranslation></Preferences>"u8.ToArray());
                var imported=await ReadImportedDraft(xml,before);
                Evidence.Check(imported.Translation.Custom && imported.RememberTranslation==null &&
                    !before.Translation.Custom && before.RememberTranslation==remember,
                    "F08-05 XML provider switch discards pending "+(remember ? "save" : "removal")+" for other provider");
            }
        }
    }

    private static bool NoTranslationSecrets(string text) =>
        !new[] { TranslationTestAddress,TranslationTestKey,YoudaoTestKey,TranslationTestApp,QuestionTestKey }
            .Any(v=>text.Contains(v,StringComparison.Ordinal));
    private static void TranslationClick(Button button)
    {
        if (!button.IsEffectivelyEnabled || !button.IsEffectivelyVisible) throw new IOException("Inactive translation command");
        button.BringIntoView();
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    internal async Task CheckTranslateProfiles(IClassicDesktopStyleApplicationLifetime app)
    {
        string desktop;
        if (OperatingSystem.IsWindows()) desktop=ProfileTestDesktop.Require();
        else
        {
            if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
                Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
                Environment.GetEnvironmentVariable("GITHUB_WORKSPACE") is not { Length:>0 } workspace ||
                !Evidence.Root.StartsWith(Path.Combine(workspace,"artifacts","parity")+Path.DirectorySeparatorChar,
                    StringComparison.Ordinal))
                throw new IOException("Expected a hosted parity directory for translation fixtures");
            desktop=Environment.GetEnvironmentVariable("GITHUB_RUN_ID") ?? throw new IOException("Missing run ID");
        }
        string home=Path.Combine(Evidence.Root,"env","data");
        if (app.MainWindow!=this || !workbench || IsVisible || canReactivate || tray!=null || registered.Count!=0 ||
            LanguageService.Vision!=null || LanguageService.Current!=new LanguageService() || Portable.Data!=home ||
            Directory.EnumerateFileSystemEntries(home).Any() || QuestionVault.TranslationStoreForTest!=null)
            throw new IOException("Expected an empty private workbench");
        string[] all=["youdao","custom","restart","remove"];
        var routes=Environment.GetEnvironmentVariable("FLYPIN_TRANSLATE_PROFILES")?.Split(',') ?? all;
        bool reader=routes is ["reader"];
        if (!reader && (routes.Except(all).Any() || routes.Distinct().Count()!=routes.Length))
            throw new ArgumentException("Invalid translation profile case");
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token=timeout.Token;
        var store=new Dictionary<string,byte[]>();
        bool deny=false;
        int accesses=0;
        QuestionVault.TranslationStoreForTest=(account,data,remove)=>
        {
            if (!account.StartsWith("FlyPin/Translation/",StringComparison.Ordinal)) throw new IOException("Wrong vault scope");
            accesses++;
            if (deny) throw new IOException("模拟拒绝保存翻译连接");
            if (remove) { store.Remove(account); return null; }
            if (data!=null) { store[account]=data.ToArray(); return null; }
            return store.GetValueOrDefault(account)?.ToArray();
        };
        var chat=ChatConnection.Create("https://question.invalid/v1/chat/completions","test-question",QuestionTestKey);
        try
        {
            if (reader)
            {
                var parent=Directory.GetParent(Evidence.Root)!;
                if (!Console.IsInputRedirected || parent.Name!="restart" || !Guid.TryParseExact(Path.GetFileName(Evidence.Root),"N",out _) ||
                    await Console.In.ReadLineAsync(token)!=desktop) throw new IOException("Invalid private profile reader");
                store=JsonSerializer.Deserialize<Dictionary<string,byte[]>>(await Console.In.ReadLineAsync(token) ?? "")!;
                Portable.Data=Path.Combine(parent.FullName,"env","data");
                DesktopTheme.Initialize(Application.Current!);
                Evidence.Check(accesses==0 && LanguageService.Current.Custom && !LanguageService.Current.Ready &&
                    LanguageService.Vision==null,"F08-05 cold start reads only choices, no network or credential access");
                await ReadTranslationProfiles(store,token);
                return;
            }
            foreach (string route in routes)
            {
                string folder=Path.Combine(Evidence.Root,route);
                Portable.Data=Directory.CreateDirectory(Path.Combine(folder,"env","data")).FullName;
                var handler=new TranslationTestHandler();
                using var transport=new HttpClient(handler);
                LanguageService.Vision=chat;
                LanguageService.Current=new LanguageService { Transport=transport };
                store.Clear();
                if (route=="remove")
                {
                    var fixture=LanguageService.Current with { AppId=TranslationTestApp,YoudaoKey=YoudaoTestKey,
                        Address=TranslationTestAddress,Model="test-translator",Token=TranslationTestKey };
                    LanguageService.Current=fixture;
                    string Ref(bool custom)=>Path.Combine(Portable.Data,QuestionVault.TranslationRef(custom));
                    foreach (bool custom in new[]{false,true})
                    {
                        string id=Guid.NewGuid().ToString("N");
                        File.WriteAllText(Ref(custom),id);
                        QuestionVault.SaveTranslation(Portable.Data,fixture with {Custom=custom},id);
                    }
                    string youdao=File.ReadAllText(Ref(false)),other=File.ReadAllText(Ref(true));
                    foreach (bool reopen in new[]{false,true})
                    {
                        var view=new ClassicPreferences();
                        var editor=new PreferenceEditor(this,view);
                        editor.TranslationProfileDraft(chat);
                        var modal=ShowSettingsDialog(view,this);
                        try
                        {
                            await InkUndoCase.Until(()=>view.Rows.Bounds.Width>0,"translation removal",token);
                            var remove=view.Rows.GetVisualDescendants().OfType<CheckBox>()
                                .SingleOrDefault(c=>c.Content as string=="删除本机保存的当前翻译连接");
                            if (reopen)
                            {
                                Evidence.Check(remove==null && !view.Rows.GetVisualDescendants().OfType<Button>()
                                    .Any(b=>b.Content as string=="载入翻译连接") && !File.Exists(Ref(false)) &&
                                    File.ReadAllText(Ref(true))==other && store.Count==1 &&
                                    store.Keys.Single().StartsWith("FlyPin/Translation/Custom/",StringComparison.Ordinal) &&
                                    handler.Custom+handler.Youdao==0,"F08-05 removed reference and controls, kept other provider");
                                TranslationClick(view.DismissButton);
                                await modal.WaitAsync(token);
                                continue;
                            }
                            await editor.CheckProviderSwitchConsent();
                            if (remove==null) throw new IOException("Missing translation removal command");
                            remove.IsChecked=true;
                            TranslationClick(remove);
                            deny=true;
                            TranslationClick(view.ApplyButton);
                            await InkUndoCase.Until(()=>view.Feedback.Text=="模拟拒绝保存翻译连接" && view.ApplyButton.IsEffectivelyEnabled,
                                "vault deletion refusal",token);
                            deny=false;
                            Evidence.Check(File.ReadAllText(Ref(false))==youdao && store.Count==2 && remove.IsChecked==true,
                                "F08-05 failed deletion restores the original reference and keeps the draft");
                            TranslationClick(view.ApplyButton);
                            if (!await modal.WaitAsync(token)) throw new IOException("Removal retry was not applied");
                        }
                        finally { if (view.IsVisible) view.Close(false); }
                    }
                    continue;
                }
                bool restart=route=="restart";
                foreach (bool custom in restart ? new[] { false,true } : new[] { route=="custom" })
                {
                    var view=new ClassicPreferences();
                    var editor=new PreferenceEditor(this,view);
                    editor.TranslationProfileDraft(chat);
                    var modal=ShowSettingsDialog(view,this);
                    try
                    {
                        await InkUndoCase.Until(()=>view.Rows.Bounds.Width>0,"translation settings mapped",token);
                        T Field<T>(string name) where T:Control => view.Rows.GetVisualDescendants().OfType<T>()
                            .Single(c=>AutomationProperties.GetName(c)==name);
                        void Select(bool next)
                        {
                            Field<ComboBox>("翻译服务").SelectedIndex=next ? 1 : 0;
                            view.UpdateLayout();
                        }
                        Select(custom);
                        string key=custom ? "翻译 API Key" : "有道应用密钥";
                        string id=custom ? "翻译接口完整地址" : "有道 App ID";
                        string value=custom ? TranslationTestKey : YoudaoTestKey;
                        if (!restart) Field<TextBox>(key).Text="old-secret";
                        Field<TextBox>(id).Text=custom ? TranslationTestAddress : TranslationTestApp;
                        if (!string.IsNullOrEmpty(Field<TextBox>(key).Text) || Field<TextBox>(key).PasswordChar!='●')
                            throw new IOException("Changing provider identity must clear and mask its key");
                        if (custom) Field<TextBox>("翻译模型名").Text="test-translator";
                        Field<TextBox>(key).Text=value;
                        if (!restart)
                        {
                            Select(!custom);
                            Select(custom);
                            var probe=Field<Button>(custom ? "验证翻译连接" : "验证有道连接");
                            Evidence.Check(Field<TextBox>(key).Text==value && editor.TranslationDraftPrivate(chat) &&
                                LanguageService.Vision==chat && handler.Custom+handler.Youdao==0 && store.Count==0,
                                "F08-05 "+route+" independent masked draft, switching keeps fields, exports omit keys");
                            handler.Fail=true;
                            TranslationClick(probe);
                            await InkUndoCase.Until(()=>probe.IsEnabled && probe.Content as string=="重新验证","translation HTTP failure",token);
                            if (view.Feedback.Text?.Contains("403")!=true) throw new IOException("Missing service status");
                            handler.Fail=false;
                            TranslationClick(probe);
                            await InkUndoCase.Until(()=>probe.IsEnabled && probe.Content as string=="验证通过","retry translation probe",token);
                            Evidence.Check(handler.Custom==(custom ? 2 : 0) && handler.Youdao==(custom ? 0 : 2) &&
                                !LanguageService.Current.Ready && editor.TranslationDraftPrivate(chat),
                                "F08-05 "+route+" built-in sample only, refused then successful retry, chat unchanged");
                        }
                        else
                        {
                            var remember=view.Rows.GetVisualDescendants().OfType<CheckBox>()
                                .Single(c=>c.Content as string=="在本机记住当前翻译连接");
                            remember.IsChecked=true;
                            TranslationClick(remember);
                            if (!custom)
                            {
                                deny=true;
                                TranslationClick(view.ApplyButton);
                                await InkUndoCase.Until(()=>view.Feedback.Text=="模拟拒绝保存翻译连接" && view.ApplyButton.IsEffectivelyEnabled,
                                    "vault refusal feedback",token);
                                deny=false;
                                Evidence.Check(!LanguageService.Current.Ready && store.Count==0 && !Directory.EnumerateFiles(Portable.Data).Any(),
                                    "F08-05 denied credential write rolls back reference, draft remains retryable");
                            }
                        }
                        TranslationClick(view.ApplyButton);
                        if (!await modal.WaitAsync(token)) throw new IOException("Translation settings were not applied");
                        Evidence.Check(LanguageService.Current.Ready && LanguageService.Current.Custom==custom &&
                            LanguageService.Vision==chat && store.Count==(restart ? (custom ? 2 : 1) : 0) &&
                            Directory.EnumerateFiles(Portable.Data).All(p=>NoTranslationSecrets(File.ReadAllText(p))),
                            $"F08-05 {route} custom={custom} protected records={store.Count}, no plaintext in profile");
                    }
                    finally { if (view.IsVisible) view.Close(false); }
                }
                if (restart) await RestartTranslationProfiles(folder,desktop,store,token);
            }
        }
        finally
        {
            LanguageService.Current=new();
            LanguageService.Vision=null;
            QuestionVault.TranslationStoreForTest=null;
            Portable.Data=home;
        }
    }

    private static async Task ReadTranslationProfiles(Dictionary<string,byte[]> store,CancellationToken token)
    {
        var handler=new TranslationTestHandler();
        using var transport=new HttpClient(handler);
        foreach (bool custom in new[] { true,false })
        {
            LanguageService.Current=LanguageService.Current with {Custom=custom,Transport=transport};
            var window=new LanguageWindow("",LanguageService.Sample,null,initialMode:LanguageTask.Overlay);
            try
            {
                window.Show();
                await InkUndoCase.Until(()=>window.Bounds.Width>200,"translation reader window",token);
                var send=window.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="sendTranslation");
                var result=window.GetVisualDescendants().OfType<TextBox>().Single(b=>b.Name=="translationResult");
                if (LanguageService.Current.Ready || handler.Custom+handler.Youdao!=(custom ? 0 : 1))
                    throw new IOException("Opening the window must not translate");
                TranslationClick(send);
                await InkUndoCase.Until(()=>result.Text=="fixture result" && send.Content as string=="开始翻译",
                    "explicit translation restores saved connection",token);
                Evidence.Check(LanguageService.Current.Ready && LanguageService.Current.Custom==custom &&
                    LanguageService.Vision==null && handler.Custom==1 && handler.Youdao==(custom ? 0 : 1) && store.Count==2,
                    "F08-05 explicit request restored provider custom="+custom+" without a question connection");
            }
            finally { window.Close(); }
        }
    }

    private static async Task RestartTranslationProfiles(string folder,string desktop,Dictionary<string,byte[]> store,CancellationToken token)
    {
        string output=Path.Combine(folder,Guid.NewGuid().ToString("N"));
        var start=new ProcessStartInfo(Environment.ProcessPath!) {
            WorkingDirectory=folder,UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(Evidence).Assembly.Location);
        start.ArgumentList.Add(output);
        start.Environment["FLYPIN_CHECK_INCREMENT"]="translate-profiles";
        start.Environment["FLYPIN_TRANSLATE_PROFILES"]="reader";
        using var child=Process.Start(start) ?? throw new IOException("No independent provider reader");
        try
        {
            await child.StandardInput.WriteLineAsync(desktop);
            await child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(store));
            child.StandardInput.Close();
            await child.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(13),token);
            var error=Path.Combine(output,"error.txt");
            if (child.ExitCode!=0) throw new IOException(File.Exists(error) ? File.ReadAllText(error) : "Reader exit "+child.ExitCode);
            Evidence.Check(child.Id!=Environment.ProcessId && File.ReadAllLines(Path.Combine(output,"checks.txt")) is [_,_,_,"PASS"],
                "F08-05 cold provider restoration via isolated memory vault, evidence "+Path.GetFileName(output)+"/checks.txt");
        }
        finally { if (!child.HasExited) { child.Kill(); await child.WaitForExitAsync(); } }
    }
}
#endif
