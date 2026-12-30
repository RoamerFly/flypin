#if CLASSIC_NATIVE
using System.Diagnostics;
using System.Net;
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
    private sealed class StartupCatalog(string route,RSA signer) : HttpMessageHandler
    {
        internal const string Address = "https://catalog.fixture.invalid/ordinary/catalog.json";
        internal string Version = "98.2.1";
        internal int Reads, Unexpected;
        internal bool Cancelled;
        internal TaskCompletionSource? Pause;
        private static string Rid => System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier;
        internal bool Installed => OperatingSystem.IsWindows() && route is ("manual" or "manual-timeout");
        private string Format => OperatingSystem.IsMacOS() ? "dmg" : OperatingSystem.IsLinux() ? "tar.gz" :
            Installed ? "nsis" : "zip";
        internal string Asset => OperatingSystem.IsWindows()
            ? $"FlyPin-Desktop-{Version}-Windows-x64-" + (Installed ? "installer.exe" : "portable.zip")
            : $"FlyPin-{Version}-{Rid}.{Format}";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            if (request.Method != HttpMethod.Get || request.RequestUri?.AbsoluteUri != Address)
            {
                Unexpected++;
                throw new IOException("Only the in-memory catalog may be requested");
            }
            Reads++;
            if (route == "not-found") return new HttpResponseMessage(HttpStatusCode.NotFound);
            if (route == "timeout" || route == "manual-timeout" && Reads == 1)
            {
                try { await Task.Delay(Timeout.InfiniteTimeSpan,token); }
                finally { Cancelled = token.IsCancellationRequested; }
            }
            if (Pause != null) await Pause.Task.WaitAsync(token);
            string digest = Convert.ToHexStringLower(SHA256.HashData(new byte[2048]));
            var payload = JsonSerializer.SerializeToUtf8Bytes(new
            {
                schema = 2, product = "FlyPin", channel = "stable", version = Version,
                minimumVersion = "0.0.0", notes = "隔离清单 "+Version,
                packages = new[] { new {
                    rid = Rid, format = Format,
                    asset = Asset, length = 2048, sha256 = digest, expandedBytes = 2048, treeSha256 = digest
                } }
            });
            var signature = signer.SignData(payload,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
            return new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(new { payload,signature })) };
        }
    }

    internal async Task CheckStartupSourceWin(IClassicDesktopStyleApplicationLifetime app)
    {
        bool windows = OperatingSystem.IsWindows();
        if (windows) ProfileTestDesktop.Require();
        else if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
                 Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
                 Environment.GetEnvironmentVariable("GITHUB_WORKSPACE") is not { Length: > 0 } workspace ||
                 !Evidence.Root.StartsWith(Path.Combine(workspace,"artifacts","parity")+Path.DirectorySeparatorChar,
                     StringComparison.Ordinal))
            throw new IOException("Startup catalog fixtures require a hosted parity directory");
        string[] prior = ["not-found","timeout","versions","manual"];
        string[] all = [..prior,"entry","manual-timeout"];
        var groups = Environment.GetEnvironmentVariable("FLYPIN_STARTUP_SOURCE_WIN")?.Split(',') ?? prior;
        if (groups.Except(all).Any() || groups.Distinct().Count() != groups.Length ||
            app.MainWindow != this || !workbench || IsVisible || tray != null ||
            closed || capturing || source != null || canReactivate || registered.Count != 0 || PortableLaunch.Managed ||
            updateCheck || updateSourceFixture != null || ordinaryTestTransport != null || ordinaryTestRoot != null ||
            Portable.Data != Path.Combine(Evidence.Root,"env","data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("F12-08 requires a private workbench and clean ordinary profile");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(31));
        using var signer = RSA.Create(2048);
        string original = Portable.Data;
        string current = typeof(SaveWindow).Assembly.GetName().Version!.ToString(3);
        Task Wait(Func<bool> ready,string step) => InkUndoCase.Until(ready,"F12-08 "+step,deadline.Token);
        async Task WaitTimed(Func<bool> ready, Stopwatch timer, int seconds, string step)
        {
            while (!ready())
            {
                if (timer.Elapsed > TimeSpan.FromSeconds(seconds)) throw new TimeoutException("F12-08 "+step);
                await Task.Delay(20,deadline.Token);
            }
        }
        ClassicUpdateWindow? Visible() => app.Windows.OfType<ClassicUpdateWindow>().SingleOrDefault(w => w.IsVisible);
        static Button? Find(Window w,string name) => w.GetVisualDescendants().OfType<Button>().SingleOrDefault(b =>
            b.IsEffectivelyEnabled && b.IsEffectivelyVisible && Equals(b.Content,name));
        static bool Shows(Window w,string message) => w.GetVisualDescendants().OfType<TextBlock>().Any(t =>
            t.IsEffectivelyVisible && t.Text == message);
        static void Press(Window w,string name) =>
            (Find(w,name) ?? throw new IOException("Missing "+name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        foreach (var group in groups)
        {
            if (windows) ProfileTestDesktop.Require();
            var sample = windows ? new RepairSample("startup-"+group,"") : null;
            using var catalog = new StartupCatalog(group,signer);
            if (catalog.Installed) File.WriteAllText(sample!.PathOf(".flypin-desktop-install"),"test");
            Portable.Data = Directory.CreateDirectory(Path.Combine(Evidence.Root,group,"env","data")).FullName;
            ordinaryTestRoot = sample?.Root ?? Directory.CreateDirectory(Path.Combine(Evidence.Root,group,"application")).FullName;
            ordinaryTestKey = signer.ExportParameters(false);
            ordinaryTestTransport = catalog;
            try
            {
                async Task Startup(bool configured = true)
                {
                    // Start a new scheduler cycle. Persisted skips must still
                    // work independently of the prior dialog's in-memory flag.
                    reviewedUpdate = false;
                    int ticks = 0;
                    Task Tick(TimeSpan delay)
                    {
                        if (++ticks != 1 || delay != TimeSpan.FromSeconds(5))
                            throw new IOException("Unexpected startup tick");
                        return Task.CompletedTask;
                    }
                    if (configured) await ScheduleOrdinaryOffer(Tick,StartupCatalog.Address).WaitAsync(deadline.Token);
                    else await ScheduleOrdinaryOffer(Tick).WaitAsync(deadline.Token);
                    if (ticks != 1) throw new IOException("Wrong number of startup ticks");
                }
                bool Silent() => !reviewedUpdate && !updateCheck && !UpdateNotice.IsVisible &&
                    Visible() == null && lastUpdateFailure.Length == 0;
                async Task<ClassicUpdateWindow> Review(bool startup)
                {
                    await Wait(() => Visible() is { } w && Find(w,"跳过此版本") != null,group+" linked preview");
                    var dialog = Visible()!;
                    var details = dialog.GetVisualDescendants().OfType<TextBox>().Single(t => t.IsReadOnly && t.IsEffectivelyVisible);
                    Evidence.Check(Shows(dialog,$"当前版本 {current}    ·    可更新至 {catalog.Version}") &&
                        details.Text?.Contains("隔离清单 "+catalog.Version) == true && details.Text.Contains(catalog.Asset) &&
                        !details.Text.Contains("完整包已校验") && Find(dialog,"下载更新") != null &&
                        Find(dialog,"确认安装…") == null && UpdateNotice.IsVisible == startup &&
                        (!startup || UpdateLabel.Text == "发现新版本 "+catalog.Version),
                        $"F12-08 {group} signed linked preview {catalog.Asset}, no local package or restart claim");
                    return dialog;
                }
                async Task Return(ClassicUpdateWindow dialog,bool skip)
                {
                    Press(dialog,skip ? "跳过此版本" : "关闭");
                    await Wait(() => !updateCheck && !dialog.IsVisible,"return from catalog");
                    if (dialog.ImportedVersion != null || dialog.AcceptedVersion != null ||
                        (skip && (dialog.SkippedVersion != catalog.Version || UpdateNotice.IsVisible ||
                            PortableLaunch.ReadSkipped(Portable.Data,"") != catalog.Version)))
                        throw new IOException("F12-08 catalog return altered package or wrong skip state");
                }
                if (group == "entry")
                {
                    if (StartupCatalogAddress != StartupCatalog.Address)
                        throw new IOException("The isolated test assembly needs FlyPinStartupCatalog="+StartupCatalog.Address);
                    var timer = Stopwatch.StartNew();
                    CheckLocalOffer();
                    await WaitTimed(() => catalog.Reads > 0,timer,9,"no request through CheckLocalOffer");
                    Evidence.Check(catalog.Reads == 1 && timer.Elapsed >= TimeSpan.FromMilliseconds(4900),
                        $"F12-08 ordinary startup metadata, first in-memory catalog after {timer.ElapsedMilliseconds} ms");
                    var first = await Review(true);
                    var preview = linkedNotice;
                    await Return(first,false);
                    Evidence.Check(!IsVisible && preview?.Version == catalog.Version && !File.Exists(Path.Combine(Portable.Data,"update-skip.txt")),
                        "F12-08 closing startup preview kept the signed offer without exposing the workbench or skipping it");
                    Show();
                    await Wait(() => Find(this,"查看更新") is { Bounds.Width: > 0, Bounds.Height: > 0 } &&
                        UpdateNotice.IsEffectivelyVisible,"visible workbench notification");
                    Press(this,"查看更新");
                    var again = await Review(true);
                    Evidence.Check(!ReferenceEquals(first,again) && ReferenceEquals(preview,linkedNotice) &&
                        catalog.Reads == 1 && !Shows(again,"暂未发现可用的本地更新。"),
                        "F12-08 visible workbench action reopened the same signed offer with no local fallback or second request");
                    await Return(again,true);
                    Evidence.Check(linkedNotice == null && Find(this,"查看更新") == null && catalog.Reads == 1,
                        "F12-08 skip cleared the banner and its in-memory preview");
                    Hide();
                }
                else if (group == "manual-timeout")
                {
                    CheckClassicUpdate();
                    await Wait(() => Visible() is { } w && Shows(w,"暂未发现可用的本地更新。"),"manual local preview");
                    var dialog = Visible()!;
                    var link = dialog.GetVisualDescendants().OfType<TextBox>().Single(t => !t.IsReadOnly &&
                        t.PlaceholderText?.Contains("https") == true);
                    link.Text = StartupCatalog.Address;
                    await Wait(() => Find(dialog,"检查版本") != null,"manual link");
                    if (catalog.Reads != 0) throw new IOException("F12-08 request before manual confirmation");
                    var timer = Stopwatch.StartNew();
                    Press(dialog,"检查版本");
                    await Wait(() => catalog.Reads == 1 && Find(dialog,"取消检查") != null,"manual request started");
                    await WaitTimed(() => Shows(dialog,"检查超时，请重试。"),timer,22,"manual request did not time out");
                    Evidence.Check(catalog.Cancelled && timer.Elapsed >= TimeSpan.FromMilliseconds(17500) &&
                        Find(dialog,"重新检查") != null && link.Text == StartupCatalog.Address && linkedNotice == null,
                        $"F12-08 manual deadline cancelled the request at {timer.ElapsedMilliseconds} ms and preserved the dialog link");
                    Press(dialog,"重新检查");
                    var retry = await Review(false);
                    Evidence.Check(ReferenceEquals(retry,dialog) && catalog.Reads == 2 && linkedNotice == null,
                        "F12-08 manual retry in the same dialog received a signed package offer without replacing startup state");
                    await Return(retry,false);
                }
                else if (group is "not-found" or "timeout")
                {
                    var watch = Stopwatch.StartNew();
                    await Startup();
                    Evidence.Check(catalog.Reads == 1 && Silent() && !Directory.EnumerateFileSystemEntries(Portable.Data).Any() &&
                        (group == "not-found" || catalog.Cancelled && watch.Elapsed >= TimeSpan.FromSeconds(17.5)),
                        $"F12-08 {group} one request, silent return after {watch.ElapsedMilliseconds}ms, cancellation={catalog.Cancelled}");
                }
                else if (group == "versions")
                {
                    await Startup();
                    await Return(await Review(true),true);
                    await Startup();
                    Evidence.Check(catalog.Reads == 2 && Silent(),"F12-08 second signed check suppresses only the skipped version");
                    string skipped = catalog.Version;
                    catalog.Version = "98.2.2";
                    await Startup();
                    await Return(await Review(true),false);
                    Evidence.Check(catalog.Reads == 3 && PortableLaunch.ReadSkipped(Portable.Data,"") == skipped,
                        "F12-08 newer signed release prompts once, closing retains the preceding skip");
                }
                else
                {
                    async Task<ClassicUpdateWindow> Manual(int before)
                    {
                        CheckClassicUpdate();
                        await Wait(() => Visible() is { } w && Shows(w,"暂未发现可用的本地更新。"),"ordinary manual source");
                        var dialog = Visible()!;
                        var link = dialog.GetVisualDescendants().OfType<TextBox>().Single(t => !t.IsReadOnly &&
                            t.PlaceholderText?.Contains("https") == true);
                        link.Text = StartupCatalog.Address;
                        await Wait(() => Find(dialog,"检查版本") != null,"manual address");
                        if (catalog.Reads != before) throw new IOException("Catalog request before explicit check");
                        catalog.Pause = new(TaskCreationOptions.RunContinuationsAsynchronously);
                        Press(dialog,"检查版本");
                        await Wait(() => catalog.Reads == before+1 && Shows(dialog,"正在检查更新…") &&
                            Find(dialog,"取消检查") != null,"checking linked catalog");
                        catalog.Pause.SetResult();
                        return await Review(false);
                    }
                    await Return(await Manual(0),true);
                    await Startup(false);
                    Evidence.Check(Silent() && catalog.Reads == 1,"F12-08 manual link never becomes the next startup source");
                    await Return(await Manual(1),false);
                    Evidence.Check(catalog.Reads == 2 && PortableLaunch.ReadSkipped(Portable.Data,"") == catalog.Version,
                        "F12-08 ordinary manual recheck can review a skipped linked version without losing the skip");
                }
                bool unchanged = sample != null ? sample.Matches() && !Directory.Exists(sample.PathOf("incoming")) :
                    !Directory.EnumerateFileSystemEntries(ordinaryTestRoot).Any();
                Evidence.Check(catalog.Unexpected == 0 && unchanged &&
                    Directory.EnumerateFileSystemEntries(Portable.Data).All(p => Path.GetFileName(p) == "update-skip.txt"),
                    "F12-08 "+group+" isolated catalog only, no transfer, staging or source persistence");
            }
            finally
            {
                catalog.Pause?.TrySetCanceled();
                Visible()?.Close(false);
                if (group == "entry" && IsVisible) Hide();
                linkedNotice = null;
                lastUpdateFailure = "";
                ordinaryTestRoot = null;
                ordinaryTestKey = null;
                ordinaryTestTransport = null;
                UpdateNotice.IsVisible = false;
                reviewedUpdate = false;
                Portable.Data = original;
            }
        }
    }
}
#endif
