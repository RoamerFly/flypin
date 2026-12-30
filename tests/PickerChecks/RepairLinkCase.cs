#if CLASSIC_NATIVE
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FlyPin.Core;
using SkiaSharp;
using Evidence = FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // Shared by link and offline repair. Retain the existing Windows sample.
    // Unix fixtures mimic the platform inventory and permissions only. No
    // test binary is launched and no component is taken from the running app.
    private sealed class DesktopRepairSample
    {
        internal const string Model = RepairSample.Model;
        internal static string Encoder => OperatingSystem.IsWindows() ? RepairSample.Encoder : "env/bin/ffmpeg";
        internal static string Worker => OperatingSystem.IsWindows() ? RepairSample.Worker : "env/recorder/FlyPin.Recording";
        private const string Manifest = "env/runtime-manifest.json";
        private const string Dependencies = "env/recorder/FlyPin.Recording.deps.json";
        private readonly RepairSample? windows;
        private readonly Dictionary<string,string> files = new(), application = new();
        private readonly string rid = RuntimeInformation.RuntimeIdentifier;
        internal readonly string Root;
        internal string PathOf(string path) => Path.Combine(Root,path);

        private static object Entry(string path,string content)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(content);
            return new { path, bytes=bytes.Length, sha256=Convert.ToHexStringLower(SHA256.HashData(bytes)) };
        }

        private string Inventory(Dictionary<string,string> entries,string architecture) =>
            JsonSerializer.Serialize(new { version=1, rid=architecture, files=entries.Select(f=>Entry(f.Key,f.Value)) });

        private string Deps(string name,string version)
        {
            string target = ".NETCoreApp,Version=v10.0/"+rid;
            return JsonSerializer.Serialize(new { runtimeTarget=new { name=target },
                targets=new Dictionary<string,object> { [target]=new Dictionary<string,object> { [name+"/"+version]=new { } } } });
        }

        internal DesktopRepairSample(string name,string missing)
        {
            if (OperatingSystem.IsWindows())
            {
                windows = new RepairSample(name,missing);
                Root = windows.Root;
                return;
            }
            ProfileTestDesktop.RequireProfileDesktop();
            if (rid is not ("linux-x64" or "osx-arm64" or "osx-x64") || Path.GetFileName(name)!=name)
                throw new IOException("Unsupported isolated component fixture");
            bool mac = OperatingSystem.IsMacOS();
            string folder = Path.Combine(Evidence.Root,"独立修复 "+name);
            if (Path.Exists(folder) || new DirectoryInfo(folder).LinkTarget != null)
                throw new IOException("Component fixture already exists");
            Root = Path.Combine(folder,mac ? "FlyPin.app/Contents/MacOS" : "flypin");
            string version = typeof(SaveWindow).Assembly.GetName().Version!.ToString(3);
            string suffix = mac ? ".dylib" : ".so";
            string[] runtime = ["System.Private.CoreLib.dll","libcoreclr"+suffix,"libhostfxr"+suffix,"libhostpolicy"+suffix];
            string[] libs = [..runtime,"Avalonia.Base.dll","SkiaSharp.dll","zxing.dll"];
            foreach (string file in libs.Concat(["FlyPin.Save","FlyPin.Save.dll","FlyPin.Core.dll","FlyPin.Save.runtimeconfig.json"]))
                application[file] = file;
            application["FlyPin.Save.deps.json"] = Deps("FlyPin.Save",version);
            application["env/notices/inventory.json"] = JsonSerializer.Serialize(new { rid, packages=new[] {
                new { files=libs.Select(file=>Entry(file,file)) } } });
            application["env/data/sentinel.txt"] = "untouched";
            string[] tools = mac ? ["env/recorder/FlyPin.Capture","env/recorder/FlyPin.Microphone","env/recorder/FlyPin.Camera"]
                                 : ["env/bin/flypin-capture-guard","env/bin/wl-copy"];
            string[] executables = [..tools,Worker,Encoder,"env/bin/node"];
            if (!mac) files["env/bin/libflypin-portal.so"] = "portal";
            foreach (string item in executables.Concat([Model,"env/ocr/models/chi_sim.traineddata","env/ocr/ocr.cjs",
                "env/ocr/tesseract-core-lstm.js","env/ocr/tesseract-core-lstm.wasm"]))
                files[item] = item;
            foreach (string file in runtime.Concat(["FlyPin.Recording.dll","FlyPin.Recording.runtimeconfig.json",
                "libclrjit"+suffix,"System.Runtime.dll","System.Diagnostics.Process.dll"]))
                files["env/recorder/"+file] = file;
            files[Dependencies] = Deps("FlyPin.Recording",version);
            application[Manifest] = Inventory(files,rid);
            foreach (var (file,value) in application.Concat(files))
            {
                if (file == missing) continue;
                string path = PathOf(file);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path,value);
                if (executables.Contains(file))
                    File.SetUnixFileMode(path,UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            if (!Matches(missing)) throw new IOException("Fixture must report exactly the requested missing component");
        }

        internal string Package(string kind)
        {
            if (windows != null) return windows.Package(kind);
            if (kind is not ("matched" or "version" or "arch" or "partial") || OperatingSystem.IsMacOS())
                throw new IOException("No individual component ZIP for this route");
            var entries = new Dictionary<string,string>(files);
            if (kind == "version") entries[Dependencies] = Deps("FlyPin.Recording","90.0.1");
            entries[Manifest] = Inventory(entries,kind == "arch" ? "osx-arm64" : rid);
            if (kind == "partial") entries.Remove("env/recorder/System.Runtime.dll");
            string path = Path.Combine(Path.GetDirectoryName(Root)!,kind+".zip");
            using var zip = ZipFile.Open(path,ZipArchiveMode.Create);
            foreach (var (file,value) in entries)
            {
                using var output = zip.CreateEntry(file).Open();
                output.Write(Encoding.UTF8.GetBytes(value));
            }
            return path;
        }

        internal bool Matches(string? missing = null)
        {
            if (windows != null) return windows.Matches(missing);
            var scan = RuntimeRepair.ScanDesktop(Root,CancellationToken.None);
            return !scan.RequiresFullPackage &&
                (missing == null ? scan.Damaged.Length == 0 : scan.Damaged is [var file] && file == missing) &&
                application.Concat(files).All(item => item.Key == missing ? !File.Exists(PathOf(item.Key)) :
                    File.ReadAllText(PathOf(item.Key)) == item.Value) &&
                !Directory.EnumerateDirectories(PathOf("env"),".repair-*").Any();
        }
    }

    // Block only after the receiver has written a known prefix. No sleeps,
    // sockets, proxy discovery or credentials are involved.
    private sealed class PausedRepairStream(byte[] data,int start,int length,Action waiting) :
        MemoryStream(data,start,length,false)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken token = default)
        {
            if (Position < Length) return Read(buffer.Span);
            waiting();
            await Task.Delay(Timeout.Infinite,token);
            return 0;
        }
        public override Task<int> ReadAsync(byte[] buffer,int offset,int count,CancellationToken token) =>
            ReadAsync(buffer.AsMemory(offset,count),token).AsTask();
    }

    private sealed class RepairSource(string route,byte[] package,byte[]? bad) : HttpMessageHandler
    {
        internal const string Address = "https://components.example.invalid/payload.zip?fixture=only-in-memory";
        private const string Tag = "\"repair-1\"";
        internal int Part => package.Length / 3;
        internal int Calls, Waiting;
        internal bool Resumed;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            int call = Interlocked.Increment(ref Calls);
            int offset = call == 2 && route != "invalid" ? Part : 0;
            if (call > 2 || request.Method != HttpMethod.Get || request.RequestUri?.AbsoluteUri != Address ||
                request.Headers.Range?.ToString() != (offset == 0 ? null : $"bytes={offset}-") ||
                request.Headers.IfRange?.EntityTag?.Tag != (offset == 0 ? null : Tag))
                throw new IOException("Unexpected repair request or resume offset");
            var bytes = call == 1 && bad != null ? bad : package;
            HttpContent content = route == "cancel"
                ? new StreamContent(new PausedRepairStream(bytes,offset,Part,() => Interlocked.Increment(ref Waiting)))
                : new ByteArrayContent(bytes,offset,route == "resume" && call == 1 ? Part : bytes.Length-offset);
            content.Headers.ContentLength = bytes.Length-offset;
            if (offset != 0)
            {
                Resumed = true;
                content.Headers.ContentRange = new ContentRangeHeaderValue(offset,bytes.Length-1,bytes.Length);
            }
            var response = new HttpResponseMessage(offset == 0 ? HttpStatusCode.OK : HttpStatusCode.PartialContent)
                { Content=content, RequestMessage=request };
            response.Headers.ETag = new EntityTagHeaderValue(Tag);
            return Task.FromResult(response);
        }
    }

    internal async Task CheckRepairLink(IClassicDesktopStyleApplicationLifetime app)
    {
        bool mac = OperatingSystem.IsMacOS();
        if (!OperatingSystem.IsWindows()) ProfileTestDesktop.RequireProfileDesktop();
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64 &&
            !(mac && RuntimeInformation.ProcessArchitecture == Architecture.Arm64) ||
            app.MainWindow != this || !workbench || IsVisible || canReactivate || tray != null || registered.Count != 0 ||
            source != null || capturing || repairLinkTransport != null || repairFixtureRoot != null || PortableLaunch.Managed ||
            Portable.Data != Path.Combine(Path.GetFullPath(Evidence.Root),"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Requires a fresh isolated repair workbench");
        string[] all = mac ? ["bundle"] : ["resume","cancel","invalid"];
        var routes = Environment.GetEnvironmentVariable("FLYPIN_REPAIR_LINK")?.Split(',') ?? all;
        if (routes.Except(all).Any() || routes.Distinct().Count() != routes.Length)
            throw new ArgumentException("Unknown or repeated repair link case");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(24));
        var token = deadline.Token;
        Task Wait(Func<bool> ready,string step) => InkUndoCase.Until(ready,step,token);
        Window? Visible(string title) => app.Windows.SingleOrDefault(w => w.IsVisible && w.Title == title);
        static Button? ButtonAt(Window? w,string label) => w?.GetVisualDescendants().OfType<Button>()
            .SingleOrDefault(b => b.Content as string == label && b.IsEffectivelyVisible);
        static bool Ready(Window? w,string label) => ButtonAt(w,label) is { IsEffectivelyEnabled:true, Bounds.Width:>0 };
        static void Click(Window w,string label)
        {
            if (!Ready(w,label)) throw new IOException("Button unavailable "+label);
            ButtonAt(w,label)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        static bool Has(Window w,string text) => w.GetVisualDescendants().OfType<TextBlock>()
            .Any(t => t.IsEffectivelyVisible && t.Text?.Contains(text,StringComparison.Ordinal) == true);
        const string entry = "从链接修复…", start = "下载并修复", retry = "重试下载并修复";
        Window? Link() => Visible("从链接修复组件");
        Window? Repair() => Visible("FlyPin 组件检查与修复");
        using var raw = new SKBitmap(190,130,SKColorType.Bgra8888,SKAlphaType.Premul);
        raw.Erase(SKColors.IndianRed);
        PinMark[] layers = [new(PinTool.Cover,0xff000000,2,[new(10,10),new(70,80)])];
        using var marked = RegionPicker.RenderSelection(raw,layers);
        LoadSelection(marked,raw,layers,null,null);
        workbenchNote!.Text = "尚未保存的修复样图";
        var image = source;
        var original = uncropped;
        bool Draft() => source == image && uncropped == original && editorMarks == layers && !baselineStored &&
            source!.GetPixel(40,45) == SKColors.Black && uncropped!.GetPixel(40,45) == SKColors.IndianRed &&
            workbenchNote.Text == "尚未保存的修复样图" && IsVisible && !closed;
        Show();
        try
        {
            await pendingPreview.WaitAsync(token);
            foreach (string part in routes)
            {
                using var parent = CancellationTokenSource.CreateLinkedTokenSource(token);
                var fixture = new DesktopRepairSample("link-"+part,DesktopRepairSample.Model);
                string cache = fixture.PathOf("env/temp/ComponentRepair");
                byte[] bytes = mac ? [] : File.ReadAllBytes(fixture.Package("matched"));
                using var handler = new RepairSource(part,bytes,part == "invalid" ?
                    File.ReadAllBytes(fixture.Package("partial")) : null);
                repairLinkTransport = handler;
                repairFixtureRoot = fixture.Root;
                bool Clean() => !Directory.Exists(cache) || !Directory.EnumerateFileSystemEntries(cache).Any();
                bool Partial(int count)
                {
                    var files = Directory.GetFiles(cache);
                    return files.Length == 2 &&
                        File.ReadAllBytes(files.Single(p => p.EndsWith(".part"))).AsSpan().SequenceEqual(bytes.AsSpan(0,count)) &&
                        !File.ReadAllText(files.Single(p => p.EndsWith(".etag"))).Contains("only-in-memory");
                }
                string? before = mac ? ProfileFingerprint(fixture.Root) : null;
                var parentTask = RepairToContinue(this,null,parent.Token);
                if (mac)
                {
                    // Signed app bundles must be replaced as a unit. The same
                    // missing model must not open a network or ZIP repair route.
                    try
                    {
                        await Wait(() => Repair() is { } w && Ready(w,"关闭") &&
                            Has(w,"检测到 1 个组件缺失或校验不符。"),"bundle scan");
                        var window = Repair()!;
                        Evidence.Check(window.Owner == this && ButtonAt(window,entry) == null &&
                            ButtonAt(window,"选择离线 ZIP 修复") == null && Link() == null &&
                            Has(window,"此安装方式需要整体恢复") && Has(window,"签名可信的 FlyPin.app") &&
                            Has(window,RuntimeInformation.RuntimeIdentifier+".dmg") &&
                            window.GetVisualDescendants().OfType<TextBox>().Any(t => t.IsEffectivelyVisible &&
                                t.IsReadOnly && t.Text?.Contains("缺失或不可读  "+DesktopRepairSample.Model) == true) &&
                            handler.Calls == 0 && Clean() && Draft(),
                            "F11-07 macOS names the missing model and full app, no link or ZIP action and zero requests");
                        Click(window,"关闭");
                        Evidence.Check(!await parentTask.WaitAsync(token) && Repair() == null && Link() == null &&
                            handler.Calls == 0 && Clean() && fixture.Matches(DesktopRepairSample.Model) &&
                            ProfileFingerprint(fixture.Root) == before && Draft() && registered.Count == 0,
                            "F11-07 macOS full-bundle recovery guidance leaves files and unsaved draft intact");
                    }
                    finally { parent.Cancel(); repairFixtureRoot = null; repairLinkTransport = null; }
                    continue;
                }
                await Wait(() => Ready(Repair(),entry),part+" repair entry");
                var repair = Repair()!;
                async Task<Window> Open(int calls)
                {
                    Click(repair,entry);
                    await Wait(() => ButtonAt(Link(),start)?.Bounds.Width > 0,part+" link modal layout");
                    var dialog = Link()!;
                    var link = dialog.GetVisualDescendants().OfType<TextBox>()
                        .Single(t => t.IsEffectivelyVisible && t.PlaceholderText == "https://…");
                    var consent = dialog.GetVisualDescendants().OfType<CheckBox>().Single();
                    if (!string.IsNullOrEmpty(link.Text) || consent.IsChecked == true || Ready(dialog,start))
                        throw new IOException("Repair unexpectedly reused a URL or consent");
                    link.Text = RepairSource.Address;
                    await Wait(() => consent.IsEffectivelyEnabled && Has(dialog,"components.example.invalid"),"display host");
                    if (Ready(dialog,start) || handler.Calls != calls) throw new IOException("Unconfirmed request");
                    if (part == "resume" && calls == 0)
                    {
                        consent.IsChecked = true;
                        dialog.GetVisualDescendants().OfType<ComboBox>().Single().SelectedIndex = 1;
                        await Wait(() => consent.IsChecked != true && !Ready(dialog,start),"route change resets consent");
                    }
                    consent.IsChecked = true;
                    await Wait(() => Ready(dialog,start),"explicit consent");
                    Evidence.Check(handler.Calls == calls && Draft() && dialog.Owner == repair,
                        $"F11-07 {part} opening, typing and consent alone make no requests, prior calls={calls}");
                    Click(dialog,start);
                    return dialog;
                }
                try
                {
                    var dialog = await Open(0);
                    if (part == "resume")
                    {
                        await Wait(() => Has(dialog,"下载未完成") && Ready(dialog,retry),"interrupted transfer");
                        Evidence.Check(Has(dialog,"相同链接继续") && handler.Calls == 1 && Partial(handler.Part) &&
                            fixture.Matches(RepairSample.Model) && Draft(),
                            "F11-07 interrupted link keeps only a resumable prefix and existing component files");
                        Click(dialog,"关闭");
                        await Wait(() => Link() == null && Ready(repair,entry),"return after interrupted transfer");
                        dialog = await Open(1);
                    }
                    else if (part == "cancel")
                    {
                        await Wait(() => handler.Waiting == 1 && Ready(dialog,"停止"),"first blocked response");
                        Click(dialog,"停止");
                        await Wait(() => Has(dialog,"下载已停止") && Ready(dialog,retry),"stop transfer");
                        Evidence.Check(handler.Calls == 1 && Partial(handler.Part) && Draft() && fixture.Matches(RepairSample.Model),
                            "F11-07 Stop preserves the draft, original files and resumable prefix without installing a partial ZIP");
                        Click(dialog,retry);
                        await Wait(() => handler.Waiting == 2 && Ready(dialog,"停止"),"resumed blocked response");
                        parent.Cancel();
                        await parentTask.WaitAsync(token);
                        Evidence.Check(handler.Calls == 2 && handler.Resumed && Link() == null && Repair() == null &&
                            Partial(2*handler.Part) && Draft() && fixture.Matches(RepairSample.Model),
                            "F11-07 parent cancellation stops the retry, releases both modals and leaves no ZIP or installed changes");
                        continue;
                    }
                    else
                    {
                        await Wait(() => Has(dialog,"离线包组件缺失或大小不符") && Ready(dialog,retry),"invalid downloaded ZIP");
                        Evidence.Check(handler.Calls == 1 && Clean() && fixture.Matches(RepairSample.Model) && Draft(),
                            "F11-07 complete but invalid ZIP rejected and removed, original workbench and files intact");
                        Click(dialog,retry);
                    }
                    await Wait(() => Has(dialog,"已修复 1 个组件。") && Ready(dialog,"关闭"),part+" download and verification");
                    Evidence.Check(handler.Calls == 2 && handler.Resumed == (part == "resume") && Clean() &&
                        fixture.Matches() && Draft(),$"F11-07 {part} verified ZIP applied only after explicit retry, range={handler.Resumed}");
                    Click(dialog,"关闭");
                    await Wait(() => Link() == null && Has(repair,"组件修复已完成") && Ready(repair,"关闭"),"parent status");
                    Click(repair,"关闭");
                    await parentTask.WaitAsync(token);
                    Evidence.Check(Draft() && Repair() == null && registered.Count == 0,
                        $"F11-07 {part} returns to original unsaved image, editable layers and note");
                }
                finally { parent.Cancel(); repairFixtureRoot = null; repairLinkTransport = null; }
            }
        }
        finally
        {
            Link()?.Close();
            Repair()?.Close(false);
            if (IsVisible) Hide();
        }
    }
}
#endif
