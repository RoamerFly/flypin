#if CLASSIC_NATIVE
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using Evidence = FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // A tiny, non-executable installation under the isolated case directory.
    // Only the picker is replaced. The dialog, ScanDesktop and Repair are real.
    private sealed class RepairSample
    {
        internal const string Model = "env/ocr/models/eng.traineddata";
        internal const string Encoder = "env/bin/ffmpeg.exe";
        internal const string Worker = "env/recorder/FlyPin.Recording.exe";
        private const string Manifest = "env/runtime-manifest.json";
        private const string Dependencies = "env/recorder/FlyPin.Recording.deps.json";
        internal readonly string Root;
        private readonly Dictionary<string,string> files = new();
        internal string PathOf(string name) => Path.Combine(Root,name);
        private static object Entry(string name,string value)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(value);
            return new { path=name, bytes=bytes.Length, sha256=Convert.ToHexStringLower(SHA256.HashData(bytes)) };
        }
        private static string Deps(string app,string version)
        {
            const string target = ".NETCoreApp,Version=v10.0/win-x64";
            return JsonSerializer.Serialize(new { runtimeTarget=new { name=target },
                targets=new Dictionary<string,object> { [target]=new Dictionary<string,object> { [app+"/"+version]=new { } } } });
        }
        private static string ListFiles(Dictionary<string,string> source,string rid) =>
            JsonSerializer.Serialize(new { version=1, rid, files=source.Select(x => Entry(x.Key,x.Value)) });

        internal RepairSample(string name,string missing)
        {
            Root = Path.Combine(Evidence.Root,"独立修复 "+name);
            if (Directory.Exists(Root)) throw new IOException("Fixture already exists");
            void Write(string path,string value)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(PathOf(path))!);
                File.WriteAllText(PathOf(path),value);
            }
            const string rid = "win-x64";
            string version = typeof(SaveWindow).Assembly.GetName().Version!.ToString(3);
            string[] runtime = ["System.Private.CoreLib.dll","coreclr.dll","hostfxr.dll","hostpolicy.dll"];
            string[] libs = [..runtime,"Avalonia.Base.dll","SkiaSharp.dll","zxing.dll"];
            foreach (string file in libs.Concat(["FlyPin.exe","FlyPin.Save.dll","FlyPin.Core.dll","FlyPin.Save.runtimeconfig.json"]))
                Write(file,file);
            Write("FlyPin.Save.deps.json",Deps("FlyPin.Save",version));
            Write("env/notices/inventory.json",JsonSerializer.Serialize(new { rid, packages=new[] {
                new { files=libs.Select(file => Entry(file,file)) } } }));
            foreach (string part in new[] { Model,Encoder,Worker,"env/bin/node.exe","env/ocr/ocr.cjs",
                "env/ocr/tesseract-core-lstm.js","env/ocr/tesseract-core-lstm.wasm","env/ocr/models/chi_sim.traineddata" })
                files.Add(part,part);
            foreach (string file in runtime.Concat(["FlyPin.Recording.dll","FlyPin.Recording.runtimeconfig.json",
                "NAudio.Core.dll","NAudio.Wasapi.dll","clrjit.dll","System.Runtime.dll","System.Diagnostics.Process.dll"]))
                files.Add("env/recorder/"+file,file);
            files.Add(Dependencies,Deps("FlyPin.Recording",version));
            Write(Manifest,ListFiles(files,rid));
            Write("env/data/sentinel.txt","untouched");
            foreach (var (file,value) in files) if (file != missing) Write(file,value);
        }

        internal string Package(string kind)
        {
            var entries = new Dictionary<string,string>(files);
            if (kind == "version") entries[Dependencies]=Deps("FlyPin.Recording","90.0.1");
            entries.Add(Manifest,ListFiles(entries,kind == "arch" ? "win-arm64" : "win-x64"));
            // Omit an intact file sorted after the missing model. Nothing
            // staged earlier may be committed when validation fails late.
            if (kind == "partial") entries.Remove("env/recorder/System.Runtime.dll");
            string path = PathOf(kind+".zip");
            using var zip = ZipFile.Open(path,ZipArchiveMode.Create);
            foreach (var (name,text) in entries)
            {
                using var target = zip.CreateEntry(name).Open();
                target.Write(Encoding.UTF8.GetBytes(text));
            }
            return path;
        }

        internal bool Matches(string? missing = null) => files.All(x => x.Key == missing ?
            !File.Exists(PathOf(x.Key)) : File.ReadAllText(PathOf(x.Key)) == x.Value) &&
            File.ReadAllText(PathOf("env/data/sentinel.txt")) == "untouched" &&
            File.ReadAllText(PathOf(Manifest)) == ListFiles(files,"win-x64") &&
            !Directory.EnumerateDirectories(PathOf("env"),".repair-*").Any();
    }

    internal async Task CheckRepairReturn(IClassicDesktopStyleApplicationLifetime app)
    {
        if (OperatingSystem.IsLinux()) ProfileTestDesktop.RequireProfileDesktop();
        if (!(OperatingSystem.IsWindows() || OperatingSystem.IsLinux()) ||
            RuntimeInformation.ProcessArchitecture != Architecture.X64 ||
            app.MainWindow != this || !workbench || IsVisible || canReactivate || tray != null || registered.Count != 0 ||
            source != null || capturing || TestRecordDialog || testCaptureSource != null || testMediaSelection != null ||
            OcrWindow.pinReadFixture != null || repairFixtureRoot != null || PortableLaunch.Managed ||
            Portable.Data != Path.Combine(Path.GetFullPath(Evidence.Root),"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Fresh isolated Windows or Linux desktop required");
        string[] all = ["reject","ocr","record","close"];
        var routes = Environment.GetEnvironmentVariable("FLYPIN_REPAIR_RETURN")?.Split(',') ?? all;
        if (routes.Except(all).Any() || routes.Distinct().Count() != routes.Length)
            throw new ArgumentException("Unknown or repeated repair route");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(26));
        var stop = timeout.Token;
        Task Wait(Func<bool> ready,string step) => InkUndoCase.Until(ready,step,stop);
        Window? Repair() => app.Windows.SingleOrDefault(w => w.IsVisible && w.Title == "FlyPin 组件检查与修复");
        RecordingOptions? Options() => app.Windows.OfType<RecordingOptions>().SingleOrDefault(w => w.IsVisible);
        static Button? Find(Window? win,string label) => win?.GetVisualDescendants().OfType<Button>()
            .SingleOrDefault(b => b.Content as string == label && b.IsEffectivelyVisible && b.IsEffectivelyEnabled);
        static void Click(Window win,string label) => (Find(win,label) ?? throw new IOException("Unavailable "+label))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static bool Has(Window win,string text) => win.GetVisualDescendants().OfType<TextBlock>()
            .Any(b => b.IsEffectivelyVisible && b.Text?.Contains(text,StringComparison.Ordinal) == true);
        const string zipButton = "选择离线 ZIP 修复";
        const string resume = "继续设置录屏";
        var otherText = new TextBox { Text = "保留这份校对" };
        var other = new Window { Title="独立校对",Width=300,Height=125,Content=otherText };
        other.Show();
        TestRecordDialog = true;
        testCaptureSource = (_,_) => throw new IOException("No desktop capture in repair checks");
        try
        {
            foreach (string route in routes)
            {
                string missing = route switch { "record" => DesktopRepairSample.Encoder, "close" => DesktopRepairSample.Worker,
                    _ => DesktopRepairSample.Model };
                var fixture = new DesktopRepairSample(route,missing);
                repairFixtureRoot = fixture.Root;
                string? next = null;
                int selected = 0;
                repairZipPicker = options =>
                {
                    if (options.Title != "选择 "+ComponentInstallation.Detect(fixture.Root).RepairZip ||
                        options.FileTypeFilter?.Single().Patterns?.Single() != "*.zip" || next == null)
                        throw new IOException("Unexpected offline picker");
                    selected++;
                    return next;
                };
                async Task<Window> Damage()
                {
                    await Wait(() => Repair() is { } w && Find(w,zipButton) != null &&
                        w.GetVisualDescendants().OfType<TextBox>().Any(t => t.IsReadOnly && t.Bounds.Width > 0),
                        route+" repair scan and details layout");
                    var window = Repair()!;
                    Evidence.Check(window.GetVisualDescendants().OfType<TextBox>().Any(t =>
                        t.IsReadOnly && t.IsEffectivelyVisible && t.Text?.Contains("缺失或不可读  "+missing) == true) &&
                        Has(window,"选择同版文件") && Find(window,resume) == null && Find(window,"原方向重试") == null,
                        $"F11-08 {route} names {missing} and matching offline archive before retry");
                    return window;
                }
                async Task Restore(Window window,string action)
                {
                    next = fixture.Package("matched");
                    Click(window,zipButton);
                    await Wait(() => Find(window,action) != null,route+" explicit resume");
                    Evidence.Check(Has(window,"已修复 1 个组件。") && selected == 1 && fixture.Matches() &&
                        Find(window,zipButton) == null && Options() == null,
                        $"F11-06 {route} matched ZIP restores only the missing component and waits for confirmation");
                }
                if (route == "reject")
                {
                    var inspection = ShowRuntimeRepair(this);
                    var dialog = await Damage();
                    foreach (var (kind,error) in new[] { ("arch","组件清单版本或架构不匹配。"),
                        ("version","离线包组件版本与本机不一致。"),("partial","离线包组件缺失或大小不符。") })
                    {
                        next = fixture.Package(kind);
                        Click(dialog,zipButton);
                        await Wait(() => Has(dialog,error) && Find(dialog,zipButton) != null,kind+" refusal");
                        Evidence.Check(fixture.Matches(missing) && dialog.IsVisible && Find(dialog,resume) == null,
                            $"F11-06 {kind} rejected in repair window, staged files rolled back and profile intact");
                    }
                    Click(dialog,"关闭");
                    await inspection.WaitAsync(stop);
                }
                else if (route == "ocr")
                {
                    using var frame = new SKBitmap(93,57);
                    frame.Erase(SKColors.CadetBlue);
                    var original = SKImage.FromBitmap(frame);
                    int reads = 0;
                    OcrWindow.pinReadFixture = (input,turns,cancel) =>
                    {
                        cancel.ThrowIfCancellationRequested();
                        if (original != input || turns != 3) throw new IOException("OCR original changed");
                        reads++;
                        if (!File.Exists(fixture.PathOf(missing))) throw new IOException("缺少文字识别组件 "+missing);
                        return Task.FromResult("离线修复后校对");
                    };
                    var ocr = new OcrWindow(original,3,workbenchReview:true);
                    try
                    {
                        ocr.Show();
                        await Wait(() => Find(ocr,"检查与修复组件") != null && ocr.Notice.Contains(missing),"OCR failure");
                        Click(ocr,"检查与修复组件");
                        var dialog = await Damage();
                        await Restore(dialog,"原方向重试");
                        Evidence.Check(ocr.IsVisible && dialog.Owner == ocr && reads == 1,"F11-08 OCR original retained until explicit retry");
                        Click(dialog,"原方向重试");
                        await Wait(() => ocr.Reading.IsCompleted && ocr.Result == "离线修复后校对","OCR resumed");
                        Evidence.Check(reads == 2 && ocr.IsVisible && Find(ocr,"检查与修复组件") == null &&
                            ocr.GetVisualDescendants().OfType<TextBox>().Any(t => t.Name == "ocrText" && !t.IsReadOnly),
                            "F11-08 same image, three quarter turns and editable result, injected OCR processor");
                    }
                    finally { ocr.Close(); OcrWindow.pinReadFixture = null; }
                }
                else if (route == "record")
                {
                    var displays = DesktopCapture.Displays(Screens,false).Areas;
                    var area = displays.First();
                    var box = new PixelRect(128,82,318,164);
                    using var frame = new SKBitmap(1000,720);
                    frame.Erase(SKColors.SeaGreen);
                    var folder = Directory.CreateDirectory(fixture.PathOf("录制输出")).FullName;
                    Folder.Text = folder;
                    int handoffs = 0;
                    testRepairSelection = (input,screen,region) =>
                    {
                        if (input != frame || screen != area || region != box) throw new IOException("Recording selection changed");
                        handoffs++;
                    };
                    var recording = CaptureMediaSelection(RegionAction.Record,frame,area,box,area,displays,null,stop);
                    var dialog = await Damage();
                    await Restore(dialog,resume);
                    Evidence.Check(handoffs == 0 && !recording.IsCompleted,"F11-08 repaired FFmpeg does not start recording");
                    Click(dialog,resume);
                    await Wait(() => Find(Options(),"取消") != null || recording.IsCompleted,"recording options");
                    if (recording.IsCompleted) await recording;
                    var options = Options() ?? throw new IOException("Recording options not reached");
                    Evidence.Check(handoffs == 1 && Find(options,"开始录制") != null && CurrentFolder == folder &&
                        !Directory.EnumerateFileSystemEntries(folder).Any(),
                        $"F11-08 same frame and {box} enter recording options with retained folder, no worker");
                    Click(options,"取消");
                    await recording.WaitAsync(stop);
                    testRepairSelection = null;
                }
                else
                {
                    Show();
                    var item = BuildMediaMenu().Items.OfType<MenuItem>().Single(m => m.Header as string == "录制 MP4 / GIF / WebP");
                    item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    var dialog = await Damage();
                    await Restore(dialog,resume);
                    Click(dialog,"关闭");
                    await Wait(() => Message.Text == "已取消录屏。" && !dialog.IsVisible,"workbench repair decline");
                    Evidence.Check(!capturing && IsVisible && Options() == null && selected == 1,
                        "F11-08 repaired worker, close leaves workbench visible without a new capture or options");
                    Hide();
                }
                Evidence.Check(other.IsVisible && otherText.Text == "保留这份校对" && Repair() == null &&
                    Options() == null && !capturing && registered.Count == 0,
                    $"F11-08 {route} unrelated window and draft intact");
            }
        }
        finally
        {
            Options()?.Close(false);
            Repair()?.Close(false);
            other.Close();
            if (IsVisible) Hide();
            OcrWindow.pinReadFixture = null;
            testCaptureSource = null;
            testRepairSelection = null;
            TestRecordDialog = false;
            repairZipPicker = null;
            repairFixtureRoot = null;
        }
    }
}
#endif
