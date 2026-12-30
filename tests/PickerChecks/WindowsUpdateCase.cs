#if CLASSIC_NATIVE
using System.Net;
using System.Runtime.InteropServices;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Evidence = FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private const string UpdateTestUrl = "https://fixture.invalid/versions/";
    private sealed class UpdateReadPause(byte[] payload) : MemoryStream(payload)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (Position >= 262144) await Task.Delay(Timeout.Infinite, token);
            return await base.ReadAsync(buffer, token);
        }
    }

    // Only the network transport and the signing authority are local fixtures.
    // Keep each expected request explicit: no retries without a button click.
    private sealed class UpdateServer(string route, RSA signer) : HttpMessageHandler
    {
        internal byte[] Bytes { get; } = new byte[900000];
        internal int Checks, Transfers;
        internal string Rid => OperatingSystem.IsWindows() ? "win-x64" : RuntimeInformation.RuntimeIdentifier;
        internal string Format => OperatingSystem.IsMacOS() ? "dmg" : OperatingSystem.IsLinux() ? "tar.gz" :
            route == "installed" ? "nsis" : "zip";
        internal string Asset => OperatingSystem.IsWindows() ? "FlyPin-Desktop-99.2.1-Windows-x64-" +
            (route == "installed" ? "installer.exe" : "portable.zip") : $"FlyPin-99.2.1-{Rid}.{Format}";
        internal byte[] Manifest = [];

        private byte[] Catalog()
        {
            bool wrong = route == "transfer" && Checks == 2;
            var other = Rid == "osx-arm64" ? "osx-x64" : "osx-arm64";
            string hash = Convert.ToHexStringLower(SHA256.HashData(Bytes));
            var payload = JsonSerializer.SerializeToUtf8Bytes(new {
                schema = 2, product = "FlyPin", channel = "stable", version = "99.2.1",
                minimumVersion = route == "installed" ? "90.0.0" : "0.0.0",
                notes = "隔离下载演练\n保留设置、历史记录和贴图。",
                packages = new[] { new {
                    rid = wrong ? other : Rid, format = wrong ? "zip" : Format,
                    asset = wrong ? $"FlyPin-99.2.1-{other}.zip" : Asset, length = Bytes.Length,
                    sha256 = hash, expandedBytes = Bytes.Length, treeSha256 = hash
                } }
            });
            var signature = signer.SignData(payload,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
            if (route == "transfer" && Checks == 1) signature[0] ^= 1;
            return JsonSerializer.SerializeToUtf8Bytes(new { payload, signature });
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var uri = request.RequestUri!.AbsoluteUri;
            if (uri == UpdateTestUrl+"catalog.json")
            {
                Checks++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    { Content = new ByteArrayContent(Manifest = Catalog()) });
            }
            if (uri != UpdateTestUrl+Asset) throw new InvalidOperationException("Unexpected URL");
            long offset = request.Headers.Range?.Ranges.Single().From ?? 0L;
            int step = route == "transfer" ? ++Transfers : 4;
            if (route != "transfer") Transfers++;
            if (offset != (step switch { 2 => 262144, 3 => 524288, _ => 0 }) ||
                (offset > 0 && request.Headers.IfRange?.EntityTag?.Tag != "\"one\""))
                throw new InvalidOperationException($"Unexpected resume offset {offset} at {step}");
            byte[] block = Bytes[(int)offset..];
            if (step == 3) block[^1] ^= 1;
            HttpContent content = step switch
            {
                1 => new StreamContent(new MemoryStream(block,0,262144)),
                2 => new StreamContent(new UpdateReadPause(block)),
                _ => new ByteArrayContent(block)
            };
            content.Headers.ContentLength = block.Length;
            if (offset != 0) content.Headers.ContentRange = new ContentRangeHeaderValue(offset,Bytes.Length-1,Bytes.Length);
            var reply = new HttpResponseMessage(offset == 0 ? HttpStatusCode.OK : HttpStatusCode.PartialContent)
                { Content = content };
            reply.Headers.ETag = new EntityTagHeaderValue("\"one\"");
            return Task.FromResult(reply);
        }
    }

    internal async Task CheckWindowsUpdate(IClassicDesktopStyleApplicationLifetime app)
    {
        bool windows = OperatingSystem.IsWindows();
        if (!windows) ProfileTestDesktop.RequireProfileDesktop();
        if (app.MainWindow!=this || !workbench || IsVisible || tray!=null ||
            registered.Count!=0 || Portable.Data!=Path.Combine(Evidence.Root,"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("An isolated update workbench is required.");
        string[] all = windows ? ["transfer","migration","installed"] : ["transfer","installed"];
        var routes = Environment.GetEnvironmentVariable("FLYPIN_WINDOWS_UPDATE")?.Split(',') ?? all;
        if (routes.Except(all).Any() || routes.Distinct().Count()!=routes.Length)
            throw new ArgumentException("Unknown or repeated update route.");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(29));
        using var signer = RSA.Create(2048);
        using var trust = RSA.Create();
        trust.ImportParameters(signer.ExportParameters(false));
        foreach (var route in routes)
        {
            using var server = new UpdateServer(route,signer);
            bool transfer = route == "transfer";
            bool stage = windows && transfer;
            string format = server.Format;
            string root;
            if (windows)
            {
                var local = new RepairSample(route, route == "migration" ? RepairSample.Encoder : "");
                root = local.Root;
                if (route == "installed") File.WriteAllText(local.PathOf(".flypin-desktop-install"),"test");
            }
            else
            {
                root = Path.Combine(Evidence.Root, route, OperatingSystem.IsMacOS() ? "FlyPin.app/Contents/MacOS" : "flypin");
                Directory.CreateDirectory(Path.Combine(root, "env/data"));
                File.Copy(typeof(SaveWindow).Assembly.Location, Path.Combine(root,"FlyPin.Save.dll"));
                File.WriteAllText(Path.Combine(root,"env/data/sentinel.txt"),"untouched");
            }
            string original = ProfileFingerprint(root);
            var install = ComponentInstallation.Detect(root);
            string parent = Directory.CreateDirectory(Path.Combine(Evidence.Root,route,stage ? "incoming" : "本地 下载")).FullName;
            string saved = stage ? parent : Path.Combine(parent,$"FlyPin-99.2.1-{server.Rid}-{format}");
            bool Intact() => ProfileFingerprint(root)==original && File.ReadAllText(Path.Combine(root,"env/data/sentinel.txt"))=="untouched";
            async Task<UpdatePreview?> Read(string address,string kind,CancellationToken token)
            {
                if (kind!=format || address!=UpdateTestUrl+"catalog.json") throw new IOException("Wrong platform/format");
                var online = await LinkedPackage.CheckAsync(address,server.Rid,kind,new Version(1,0,1),trust,server,token);
                return FlyPin.Desktop.UpdatePreview.Create(online.Catalog,online.Item,root,online.DownloadAsync);
            }

            var failures = new List<string>();
            int folders = 0;
            var dialog = new ClassicUpdateWindow(install,stage ? parent : null,false,"",
                (url,kind,token)=>url.Length==0 ? Task.FromResult<UpdatePreview?>(null) : Read(url,kind,token),
                _=>throw new InvalidOperationException(),failures.Add,_=>throw new InvalidOperationException())
                { PickDownloadFolder = _=>{ folders++; return Task.FromResult<string?>(parent); } };
            IEnumerable<T> Controls<T>() where T:Control => dialog.GetVisualDescendants().OfType<T>();
            Button? Find(string name) => Controls<Button>().SingleOrDefault(b=>b.Content as string==name &&
                b.IsEffectivelyVisible && b.IsEffectivelyEnabled);
            void Click(string name) => (Find(name) ?? throw new IOException("Missing "+name))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            bool Shows(string text) => Controls<TextBlock>().Any(t=>t.IsEffectivelyVisible && t.Text?.Contains(text)==true);
            Task Wait(Func<bool> ready,string step) => InkUndoCase.Until(ready,step,deadline.Token);
            bool Unpublished() => !Directory.EnumerateFiles(parent).Any() && (stage || !Path.Exists(saved));
            async Task Failed(string expected,int checks,int count)
            {
                await Wait(()=>failures.Count>0 && Find("关闭")!=null,expected);
                Evidence.Check(failures.Count==1 && failures[0].Contains(expected) && Shows(expected) &&
                    server.Checks==checks && server.Transfers==count && Intact() && Unpublished() && folders==(stage ? 0 : Math.Min(count, 2)),
                    "F12-10 "+expected+" preserves application, profile and inbox ("+string.Join(',',failures)+")");
                failures.Clear();
            }

            var shown = ShowSettingsDialog(dialog,this);
            try
            {
                await Wait(()=>dialog.IsVisible && Find("关闭")!=null,"dialog");
                var link = Controls<TextBox>().Single(t=>!t.IsReadOnly && t.PlaceholderText?.Contains("https")==true);
                link.Text = UpdateTestUrl+"catalog.json";
                await Wait(()=>Find("检查版本")!=null,"manual check");
                Evidence.Check(server.Checks==0 && server.Transfers==0 && install.UpdateFormats.SequenceEqual(OperatingSystem.IsMacOS() ? ["dmg","zip"] : new[] {format}),
                    "F12-11 "+route+" "+install.Label+" opt-in only, format "+format);
                Click("检查版本");
                if (transfer)
                {
                    await Failed("更新签名校验失败",1,0);
                    Click("重新检查");
                    await Failed("没有匹配当前架构",2,0);
                    Click("重新检查");
                }
                string download = transfer ? "下载更新" : "下载完整包…";
                await Wait(()=>Find(download)!=null,"review "+route);
                string instructions = route == "installed" ? "完整安装包" : "完整便携 ZIP";
                Evidence.Check(server.Transfers==0 && folders==0 && !link.IsEffectivelyVisible &&
                    Controls<TextBox>().Any(t=>t.IsReadOnly && t.Text?.Contains(server.Asset)==true &&
                    (transfer || t.Text.Contains(instructions))) &&
                    (transfer || Shows(route=="installed" ? "至少 90.0.0" : "更新运行组件")),
                    "F12-11 review only "+server.Asset+" "+(transfer ? "complete runtime" : instructions));
                if (!transfer) await Evidence.Snap(dialog,route+"-offer");
                Click(download);
                if (transfer)
                {
                    await Failed("下载中断",3,1);
                    Click("重试下载");
                    await Wait(()=>Find("取消下载")!=null && Controls<ProgressBar>().Any(p=>p.Value==524288),
                        "resume and progress at 512 KiB");
                    Click("取消下载");
                    await Wait(()=>Find("重试下载")!=null && Shows("已取消下载"),"cancel");
                    Evidence.Check(Intact() && Unpublished() && failures.Count==0 && folders==(stage ? 0 : 2) &&
                        server.Transfers==2 && server.Checks==3, "F12-10 cancel after resume keeps previous files");
                    Click("重试下载");
                    await Failed("摘要不符",3,3);
                    Click("重试下载");
                }
                await Wait(()=>Find(stage ? "安装并重启" : "打开文件夹")!=null,"complete "+route);
                Evidence.Check(dialog.AcceptedVersion==null && dialog.ImportedVersion==(stage ? "99.2.1" : null) &&
                    Controls<ProgressBar>().Any(p=>p.IsEffectivelyVisible && p.Value==p.Maximum && p.Value==server.Bytes.Length) &&
                    // Download errors ask for a destination again. An explicit cancel keeps the choice.
                    folders==(stage ? 0 : transfer ? 3 : 1) && server.Transfers==(transfer ? 4 : 1) && server.Checks==(transfer ? 3 : 1) &&
                    !failures.Any() && Intact() &&
                    File.ReadAllBytes(Path.Combine(saved,"catalog.json")).SequenceEqual(server.Manifest) &&
                    File.ReadAllBytes(Path.Combine(saved,server.Asset)).SequenceEqual(server.Bytes),
                    (transfer ? "F12-10 retry from byte 0 after digest failure" : "F12-11 "+route+" full package only")+
                    ", 100%, original files unchanged and nothing executed"+$" (folder picks={folders}, transfers={server.Transfers})");
                if (transfer) await Evidence.Snap(dialog,"transfer");
                Click("关闭");
                Evidence.Check(!await shown && dialog.AcceptedVersion==null,"No install/restart on close");
            }
            catch
            {
                File.WriteAllLines(Path.Combine(Evidence.Root,"diagnostics.txt"),failures.Concat(
                    Controls<TextBlock>().Where(t=>t.IsEffectivelyVisible).Select(t=>t.Text ?? "")));
                throw;
            }
            finally { if (dialog.IsVisible) dialog.Close(false); }
        }
    }
}
#endif
