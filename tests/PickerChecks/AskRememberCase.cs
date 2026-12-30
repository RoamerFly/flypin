#if CLASSIC_NATIVE
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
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

// Accept only the one synthetic question record created in this hosted
// test's new data folder. No account or profile comes from command arguments.
internal static partial class QuestionVault
{
    internal static byte[]? HostedQuestion(string name,byte[]? value,bool remove)
    {
        if (OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            name!=Scope(Portable.Data) || !Path.GetFullPath(Portable.Data).StartsWith(
                Path.Combine(Environment.GetEnvironmentVariable("GITHUB_WORKSPACE")!,"artifacts","parity")+Path.DirectorySeparatorChar,
                StringComparison.Ordinal) || !HasApproval(Portable.Data))
            throw new IOException("Isolated question fixture required");
        return Access(name,value,remove);
    }
}

public partial class SaveWindow
{
    private sealed partial class PreferenceEditor
    {
        internal bool RememberedExportRedacted(ChatConnection fixture,params string[] references)
        {
            draft=new PreferenceDraft { VisionAddress=fixture.Address.AbsoluteUri,Model=fixture.Model,VisionKey=fixture.Token,
                Quick=QuickOptions.Defaults with { Folder=Evidence.Root } };
            string xml=Encoding.UTF8.GetString(ExportDraft());
            return !xml.Contains(fixture.Token) && !xml.Contains("question-remembered.ref") &&
                !xml.Contains("translation-custom.ref") && !xml.Contains("translation-youdao.ref") &&
                !references.Any(value=>xml.Contains(value,StringComparison.Ordinal));
        }
    }

    internal async Task CheckAskRemember(IClassicDesktopStyleApplicationLifetime app)
    {
        string desktop=ProfileTestDesktop.RequireProfileDesktop(),home=Path.Combine(Evidence.Root,"env","data");
        if (Portable.Data!=home || app.MainWindow!=this || tray!=null || registered.Count!=0 || !workbench ||
            IsVisible || canReactivate || LanguageService.Vision!=null || questions!=null || source!=null ||
            QuestionVault.QuestionStoreForTest!=null || Directory.EnumerateFileSystemEntries(home).Any())
            throw new IOException("Expected a private question fixture");
        string[] all=["session","restart","denied","compat"];
        string[] selected=Environment.GetEnvironmentVariable("FLYPIN_ASK_REMEMBER")?.Split(',') ?? all;
        bool reader=selected is ["reader"];
        bool native=!OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("FLYPIN_FIXTURE_STORE")=="hosted" &&
            (reader || selected is ["restart"]);
        if (!reader && (selected.Except(all).Any() || selected.Distinct().Count()!=selected.Length))
            throw new ArgumentException("Unknown or repeated remember question branch");
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token=deadline.Token;
        var sample=ChatConnection.Create("https://remember-question.invalid/v1/chat/completions","remember-fixture","synthetic-question-secret");
        var vault=new Dictionary<string,byte[]>();
        int reads=0,writes=0,deletes=0;
        bool denied=false;
        QuestionVault.QuestionStoreForTest=(name,data,remove)=>
        {
            if (!name.StartsWith("FlyPin/Question/",StringComparison.Ordinal)) throw new IOException("Unexpected credential scope");
            if (native)
            {
                if (remove) deletes++;
                else if (data==null) reads++;
                else writes++;
                return QuestionVault.HostedQuestion(name,data,remove);
            }
            if (remove) { deletes++; vault.Remove(name); return null; }
            if (data==null) { reads++; return vault.GetValueOrDefault(name)?.ToArray(); }
            writes++;
            if (denied) throw new IOException("模拟拒绝保存连接");
            vault[name]=data.ToArray();
            return null;
        };
        try
        {
            if (reader)
            {
                var parent=Directory.GetParent(Evidence.Root)!;
                if (!Console.IsInputRedirected || parent.Name is not ("session" or "restart") ||
                    !Guid.TryParseExact(Path.GetFileName(Evidence.Root),"N",out _) || await Console.In.ReadLineAsync(token)!=desktop)
                    throw new IOException("Unexpected question fixture reader");
                vault=JsonSerializer.Deserialize<Dictionary<string,byte[]>>(await Console.In.ReadLineAsync(token) ?? "")!;
                Portable.Data=Path.Combine(parent.FullName,"env","data");
                DesktopTheme.Initialize(Application.Current!);
                var view=new ClassicPreferences();
                try
                {
                    var settings=new PreferenceEditor(this,view);
                    settings.OpenVisionFixture();
                    Evidence.Check(settings.RememberedExportRedacted(sample) && reads==0 && writes==0 &&
                        LanguageService.Vision==null && QuestionWindow.ReadModel()=="",
                        "F08-20 startup and settings omit secrets and do not open the credential store");
                }
                finally { view.Close(); }
                bool saved=parent.Name=="restart";
                await QuestionWindow.CheckRememberedQuestion(app,this,sample,saved,token);
                Evidence.Check(vault.Count==0 && !QuestionVault.HasApproval(Portable.Data) && writes==0 &&
                    reads==(saved ? 1 : 0) && deletes==(saved ? 1 : 0),
                    "F08-20 "+parent.Name+" cold read count="+reads+", removals="+deletes);
                return;
            }
            foreach (string route in selected)
            {
                string path=Directory.CreateDirectory(Path.Combine(Evidence.Root,route)).FullName;
                Portable.Data=Directory.CreateDirectory(Path.Combine(path,"env","data")).FullName;
                vault.Clear();
                reads=writes=deletes=0;
                denied=route=="denied";
                if (route=="compat")
                {
                    string data=Portable.Data;
                    string legacy="FlyPin/Question/"+Convert.ToHexString(SHA256.HashData(
                        Encoding.UTF8.GetBytes(OperatingSystem.IsWindows() ? Path.TrimEndingDirectorySeparator(data).ToUpperInvariant() : Path.TrimEndingDirectorySeparator(data))));
                    vault[legacy]=JsonSerializer.SerializeToUtf8Bytes(new {
                        address=sample.Address.AbsoluteUri,model=sample.Model,token=sample.Token });
                    Evidence.Check(QuestionVault.Restore(data)==null && reads==0 && QuestionVault.Load(data)==sample,
                        "F08-20 legacy manually saved record loads only on request");
                    QuestionVault.Remember(data,sample);
                    string pathRef=Path.Combine(data,"question-remembered.ref");
                    string original=File.ReadAllText(pathRef);
                    byte[] prior=vault[legacy].ToArray();
                    denied=true;
                    bool refused=false;
                    try { QuestionVault.Remember(data,sample with { Model="replacement" }); }
                    catch (IOException) { refused=true; }
                    finally { denied=false; }
                    Evidence.Check(refused && File.ReadAllText(pathRef)==original && vault[legacy].SequenceEqual(prior) &&
                        QuestionVault.Restore(data)==sample,"F08-20 refused replacement restores original reference and usable connection");
                    File.WriteAllText(pathRef,Guid.NewGuid().ToString("N"));
                    bool mismatch=false;
                    try { _=QuestionVault.Restore(data); }
                    catch (IOException) { mismatch=true; }
                    finally { File.WriteAllText(pathRef,original); }
                    Evidence.Check(mismatch,"F08-20 unrelated authorization cannot activate the saved connection");
                    var references=new[]{original,Guid.NewGuid().ToString("N"),Guid.NewGuid().ToString("N")};
                    File.WriteAllText(Path.Combine(data,QuestionVault.TranslationRef(false)),references[1]);
                    File.WriteAllText(Path.Combine(data,QuestionVault.TranslationRef(true)),references[2]);
                    File.WriteAllText(Path.Combine(data,"settings.xml"),
                        "<Preferences><Theme>Dark</Theme><ProtectedVisionKey>old-protected-placeholder</ProtectedVisionKey>"+
                        "<ProtectedTranslationKey>old-protected-placeholder</ProtectedTranslationKey></Preferences>");
                    string before=ProfileFingerprint(data);
                    int initialReads=reads;
                    var page=new ClassicPreferences();
                    try
                    {
                        var editor=new PreferenceEditor(this,page);
                        Evidence.Check(editor.RememberedExportRedacted(sample,references),
                            "F08-20 explicit XML export omits question and translation authorization references");
                    }
                    finally { page.Close(); }
                    string destination=Directory.CreateDirectory(Path.Combine(path,"target","env","data")).FullName;
                    using var draft=new ProfileTransfer(destination).Begin();
                    var preview=await StageProfile(draft,data,destination,true,false,false,token);
                    var entries=Directory.EnumerateFiles(draft.Staging,"*",SearchOption.AllDirectories).ToArray();
                    var copy=preview+string.Join("",entries.Select(File.ReadAllText));
                    Evidence.Check(entries.Any(item=>Path.GetFileName(item)=="theme.txt") &&
                        !entries.Any(item=>item.EndsWith(".ref",StringComparison.OrdinalIgnoreCase)) &&
                        !references.Any(id=>copy.Contains(id,StringComparison.Ordinal)) && !copy.Contains(sample.Token) &&
                        !copy.Contains("old-protected-placeholder") && !QuestionVault.HasApproval(destination) &&
                        reads==initialReads && before==ProfileFingerprint(data),
                        "F08-20 migration keeps ordinary preferences, skips local approvals and legacy keys without vault lookup");
                    continue;
                }
                var chat=new QuestionWindow(this);
                try { await chat.ApplyRememberedQuestion(app,sample,route,token); }
                finally { chat.Close(); }
                bool saved=route=="restart";
                Evidence.Check(vault.Count==(saved && !native ? 1 : 0) && reads==0 && writes==(route=="session" ? 0 : 1) &&
                    deletes==0 && QuestionVault.HasApproval(Portable.Data)==saved &&
                    Directory.EnumerateFiles(Portable.Data).All(file=>
                    {
                        string text=File.ReadAllText(file);
                        return !text.Contains(sample.Address.Host) && !text.Contains(sample.Token) && !text.Contains(sample.Model);
                    }),"F08-20 "+route+" profile contains no connection or token, protected writes="+writes);
                if (denied) continue;
                var output=Path.Combine(path,Guid.NewGuid().ToString("N"));
                var start=new ProcessStartInfo(Environment.ProcessPath!) {
                    WorkingDirectory=path,UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true };
                if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
                    start.ArgumentList.Add(typeof(Evidence).Assembly.Location);
                start.ArgumentList.Add(output);
                start.Environment["FLYPIN_CHECK_INCREMENT"]="ask-remember";
                start.Environment["FLYPIN_ASK_REMEMBER"]="reader";
                using var child=Process.Start(start) ?? throw new IOException("Could not start question reader");
                try
                {
                    await child.StandardInput.WriteLineAsync(desktop);
                    await child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(vault));
                    child.StandardInput.Close();
                    await child.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(11),token);
                    string error=Path.Combine(output,"error.txt");
                    if (child.ExitCode!=0) throw new IOException(File.Exists(error) ? File.ReadAllText(error) : "Question reader failed");
                    if (native)
                    {
                        var report=File.ReadAllLines(Path.Combine(output,"checks.txt"));
                        Evidence.Check(!QuestionVault.HasApproval(Portable.Data) &&
                            report.Contains("F08-20 restart cold read count=1, removals=1") &&
                            report.Contains("F08-20 no credentials reused after deletion"),
                            "F08-20 "+desktop+" system store: applied one synthetic connection, restored and deleted in a child, reopened empty");
                    }
                    Evidence.Check(child.Id!=Environment.ProcessId && File.ReadAllLines(Path.Combine(output,"checks.txt")).Last()=="PASS",
                        "F08-20 "+route+" verified by private process, evidence "+Path.GetFileName(output)+"/checks.txt");
                }
                finally { if (!child.HasExited) { child.Kill(); await child.WaitForExitAsync(); } }
            }
        }
        finally
        {
            try
            {
                if (native && !reader && QuestionVault.HasApproval(Portable.Data)) QuestionVault.Remember(Portable.Data,null);
            }
            finally { QuestionVault.QuestionStoreForTest=null; Portable.Data=home; }
        }
    }
}

public partial class QuestionWindow
{
    private static Button RememberButton(Window view,string caption) =>
        view.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string==caption);
    private static void RememberPress(Button action)
    {
        if (!action.IsEffectivelyEnabled || !action.IsEffectivelyVisible) throw new IOException("Unavailable question command");
        action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    private async Task<Window> OpenRememberDialog(IClassicDesktopStyleApplicationLifetime app,CancellationToken token)
    {
        Window? Dialog()=>app.Windows.SingleOrDefault(w=>w.Owner==this && w.Title=="问答模型连接" && w.IsVisible);
        RememberPress(Connect);
        await InkUndoCase.Until(()=>Dialog()?.Bounds.Width>0,"question connection form",token);
        return Dialog()!;
    }
    internal async Task ApplyRememberedQuestion(IClassicDesktopStyleApplicationLifetime app,ChatConnection sample,string route,CancellationToken token)
    {
        using var transport=new HttpClient(new RememberReply(sample));
        captureTestTransport=transport;
        if (route=="denied") RememberModel("prior-choice");
        Show();
        await InkUndoCase.Until(()=>IsVisible && Connect.Bounds.Width>0,"question ready",token);
        var form=await OpenRememberDialog(app,token);
        try
        {
            T Field<T>(string name) where T:Control => form.GetVisualDescendants().OfType<T>().Single(c=>AutomationProperties.GetName(c)==name);
            Field<ComboBox>("模型服务").SelectedIndex=QuestionModel.Presets.Length-1;
            var key=Field<TextBox>("API Key");
            key.Text="discarded-key";
            Field<TextBox>("完整接口地址").Text=sample.Address.AbsoluteUri;
            if (!string.IsNullOrEmpty(key.Text) || key.PasswordChar=='\0') throw new IOException("Endpoint kept an old or visible key");
            Field<TextBox>("视觉模型").Text=sample.Model;
            key.Text=sample.Token;
            var store=form.GetVisualDescendants().OfType<CheckBox>().Single(c=>c.Content as string=="保存连接到系统凭据库");
            if (route!="session") store.IsChecked=true;
            RememberPress(RememberButton(form,"使用此连接"));
            if (route=="denied")
            {
                var status=form.GetVisualDescendants().OfType<TextBlock>().Single(t=>t.Name=="visionStatus");
                await InkUndoCase.Until(()=>status.Text=="模拟拒绝保存连接" && store.IsEffectivelyEnabled,"vault failure feedback",token);
                Evidence.Check(form.IsVisible && ReadModel()=="prior-choice" && connection==null && key.Text==sample.Token,
                    "F08-20 denied store preserves prior model and editable draft without connecting");
                RememberPress(RememberButton(form,"取消"));
            }
            await InkUndoCase.Until(()=>!configuring && !form.IsVisible,"question dialog completed",token);
            if (route!="denied") Evidence.Check(connection==sample && ReadModel()=="" && queue.Count==0 && running==null,
                "F08-20 "+route+" connection in current window only, no request on Apply");
        }
        finally { if (form.IsVisible) form.Close(false); }
    }

    private sealed class RememberReply(ChatConnection expected):HttpMessageHandler
    {
        internal int Requests;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            using var body=JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(token));
            if (request.RequestUri!=expected.Address || request.Headers.Authorization?.Parameter!=expected.Token ||
                body.RootElement.GetProperty("model").GetString()!=expected.Model || ++Requests!=1)
                throw new IOException("Wrong private question connection");
            return new HttpResponseMessage(HttpStatusCode.OK) {
                Content=new StringContent("""{"choices":[{"message":{"content":"本地响应"},"finish_reason":"stop"}]}""",Encoding.UTF8,"application/json") };
        }
    }

    internal static async Task CheckRememberedQuestion(IClassicDesktopStyleApplicationLifetime app,SaveWindow owner,
        ChatConnection sample,bool saved,CancellationToken token)
    {
        var reply=new RememberReply(sample);
        using var transport=new HttpClient(reply);
        using var frame=new SKBitmap(93,51,SKColorType.Bgra8888,SKAlphaType.Premul);
        frame.Erase(SKColors.Blue);
        var chat=new QuestionWindow(owner,saved ? frame : null) {captureTestTransport=transport};
        try
        {
            if (chat.connection!=null || reply.Requests!=0) throw new IOException("Premature question authorization");
            chat.Show();
            await InkUndoCase.Until(()=>chat.IsVisible && !chat.configuring && chat.running==null &&
                (!saved || chat.history.Count==1),"restore question after explicit open",token);
            Evidence.Check(saved ? chat.connection==sample && reply.Requests==1 && chat.queue.Count==0 :
                chat.connection==null && reply.Requests==0,"F08-20 restored on explicit question="+saved+", deliveries="+reply.Requests);
            if (!saved) return;
            var form=await chat.OpenRememberDialog(app,token);
            try
            {
                var secret=form.GetVisualDescendants().OfType<TextBox>().Single(t=>t.Name=="key");
                if (secret.PasswordChar=='\0' || secret.Text!=sample.Token) throw new IOException("Unprotected connection field");
                RememberPress(RememberButton(form,"删除本机副本"));
                Window? Confirming()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Owner==form && w.Title=="删除本机副本");
                await InkUndoCase.Until(()=>Confirming()!=null,"confirm removing saved connection",token);
                RememberPress(RememberButton(Confirming()!,"删除"));
                await InkUndoCase.Until(()=>form.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.Text=="已删除本机凭据库中的连接。"),
                    "saved connection removed",token);
                RememberPress(RememberButton(form,"取消"));
                await InkUndoCase.Until(()=>!chat.configuring,"return after credential removal",token);
                Evidence.Check(chat.connection==sample && reply.Requests==1,"F08-20 deleting remembered copy retains only current session");
            }
            finally { if (form.IsVisible) form.Close(false); }
        }
        finally { chat.Close(); }
        var next=new QuestionWindow(owner) {captureTestTransport=transport};
        try
        {
            next.Show();
            await InkUndoCase.Until(()=>next.IsVisible && !next.configuring,"reopen after removal",token);
            Evidence.Check(next.connection==null && reply.Requests==1,"F08-20 no credentials reused after deletion");
        }
        finally { next.Close(); }
    }
}
#endif
