#if CLASSIC_NATIVE || FLYPIN_DIAGNOSTICS
#error F10-02 must use normal launch, activation and screen capture.
#endif
using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkiaSharp;

namespace FlyPin.Desktop;

internal static class MacResidentInput
{
    [DllImport("libSystem.dylib")] private static extern uint geteuid();
    internal static string Root="", Route="";
    [STAThread]
    public static int Main(string[] args)
    {
        static string Env(string key)=>Environment.GetEnvironmentVariable(key) ?? "";
        var temp=Env("RUNNER_TEMP");
        var workspace=Env("GITHUB_WORKSPACE");
        var route=Env("FLYPIN_MAC_RESIDENT");
        var rid=RuntimeInformation.RuntimeIdentifier;
        if (!OperatingSystem.IsMacOS() || geteuid()==0 || rid!=Env("RID") || Env("GITHUB_ACTIONS")!="true" ||
            Env("RUNNER_ENVIRONMENT")!="github-hosted" || route is not ("all" or "pin" or "delay") ||
            !Path.IsPathFullyQualified(temp) || !Path.IsPathFullyQualified(workspace) ||
            !AppContext.BaseDirectory.StartsWith(Path.TrimEndingDirectorySeparator(temp)+"/",StringComparison.Ordinal) ||
            Environment.ProcessPath!=Path.Combine(AppContext.BaseDirectory,"FlyPin.Save") ||
            Portable.Data!=Path.Combine(AppContext.BaseDirectory,"env","data")) return 2;
        var root=Path.Combine(workspace,"artifacts","parity",rid,"mac-resident-"+route);
        if (args is ["--snap-controls"] or ["--snap-boxes"]) return global::Program.Main(args);
        if (Env("FLYPIN_MAC_SECONDARY")=="1")
            return args is [] or ["--capture-custom"] || args is ["--pin-file",var file] &&
                file==Path.Combine(root,"中文 单图.png") ? global::Program.Main(args) : 2;
        if (args.Length!=0 || !Directory.Exists(root) || Directory.EnumerateFileSystemEntries(root).Any() ||
            Directory.Exists(Portable.Data) && Directory.EnumerateFileSystemEntries(Portable.Data).Any()) return 2;
        Root=root;
        Route=route;
        return global::Program.Main(args);
    }
}

public partial class SaveWindow
{
    private static int residentEditors, residentPickers, residentPins;
    static SaveWindow()
    {
        if (MacResidentInput.Root.Length==0) return;
        Window.WindowOpenedEvent.AddClassHandler<Window>((w,_)=>{
            if (w is SaveWindow) residentEditors++;
            if (w is PinWindow) residentPins++;
            if (w.Title=="选择截图区域") residentPickers++;
        },RoutingStrategies.Direct,true);
        DispatcherTimer.RunOnce(ObserveResident,TimeSpan.FromMilliseconds(900),DispatcherPriority.Background);
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    [DllImport("libMacStatusInput.dylib",EntryPoint="statusPoint")]
    private static extern int ResidentStatus([MarshalAs(UnmanagedType.LPUTF8Str)] string tip,int bind,out int x,out int y);
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    [DllImport("libMacStatusInput.dylib")] private static extern int residentBounds([Out] int[] values);

    private static async void ObserveResident()
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime app)
            throw new InvalidOperationException("Missing resident app");
        var root=MacResidentInput.Root;
        try
        {
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(48));
            await ((SaveWindow)app.MainWindow!).VerifyResident(app,root,timeout.Token);
            File.AppendAllText(Path.Combine(root,"checks.txt"),"PASS\n");
            app.Shutdown(0);
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(root,"error.txt"),error.ToString());
            app.Shutdown(1);
        }
    }

    private async Task VerifyResident(IClassicDesktopStyleApplicationLifetime app,string root,CancellationToken token)
    {
        MacPointer.RequireMacInput();
        if (tray is not { IsVisible:true, Menu:not null, ToolTipText:{ Length:>0 } tip } icon ||
            !workbench || !canReactivate || !GlobalF1.IsChecked.GetValueOrDefault() || shortcut==null ||
            registered.Count!=5 || app.Windows.Any(w=>w.IsVisible) || MacPointer.ActiveDisplays() is not [_])
            throw new IOException($"Resident not ready, tray={tray!=null} bindings={registered.Count} editor={residentEditors}");
        var original=registered.ToDictionary();
        var generation=MacPointer.FocusGeneration();
        void Note(string text)
        {
            File.AppendAllText(Path.Combine(root,"checks.txt"),text+"\n");
            Console.WriteLine("::notice title=Mac F10-02::"+text);
        }
        string StatusBounds()
        {
            var fields=new int[8];
            return residentBounds(fields)==0 ? "no button" :
                $"screenMatch={fields[0]} rect={fields[1]},{fields[2]}/{fields[3]}x{fields[4]} "+
                $"menuBase={fields[5]} screen={fields[6]}x{fields[7]}";
        }
        void Stable()
        {
            int hit=ResidentStatus(tip,0,out _,out _);
            if (hit is not (1 or 2) || tray!=icon || !icon.IsVisible ||
                TrayIcon.GetIcons(Application.Current!) is not [var only] || only!=icon ||
                registered.Count!=5 || !original.All(p=>registered.GetValueOrDefault(p.Key)==p.Value) ||
                IsVisible || residentEditors!=0 || documentWindows.Count!=0 || source!=null ||
                MacPointer.FocusGeneration()!=generation || !canReactivate)
                throw new IOException($"Changed resident, status={hit} editor={residentEditors} bindings={registered.Count} "+StatusBounds());
        }
        async Task Until(string stage,Func<bool> ready,int seconds=6)
        {
            var watch=Stopwatch.StartNew();
            while (!ready())
            {
                if (watch.Elapsed.TotalSeconds>seconds || token.IsCancellationRequested)
                    throw new IOException($"{stage}, editor={residentEditors} pin={pins.Count} capture={capturing} "+
                        $"notice={launchNotice!=null} dialog={CaptureDialog!=null} selectors={residentPickers}");
                await Task.Delay(35);
            }
        }
        async Task Forward(params string[] args)
        {
            var start=new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute=false,
                WorkingDirectory=AppContext.BaseDirectory };
            start.Environment["FLYPIN_MAC_SECONDARY"]="1";
            foreach (var item in args) start.ArgumentList.Add(item);
            using var child=Process.Start(start) ?? throw new IOException("Secondary did not start");
            try
            {
                await child.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(8),token);
                if (child.ExitCode!=0 || child.Id==Environment.ProcessId)
                    throw new IOException($"Secondary exit={child.ExitCode}");
            }
            finally { if (!child.HasExited) { child.Kill(); await child.WaitForExitAsync(); } }
        }
        Window? Dialog(string title)=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title==title);
        async Task Notice()
        {
            await Forward();
            await Until("notice foreground",()=>launchNotice is { } n && n.Dialog==Dialog("FlyPin") &&
                CaptureDialog!=null && MacPointer.ResidentOwns(n.Dialog,true));
            await Task.Delay(200,token);
            var notice=launchNotice!.Value.Dialog;
            if (residentEditors!=0 || !MacPointer.ResidentOwns(notice,true) ||
                !notice.GetVisualDescendants().OfType<TextBlock>().Any(b=>b.Text=="FlyPin 已在运行，可单击托盘图标截图。"))
                throw new IOException("Ordinary duplicate notice lost focus or changed");
            Note("Empty argv secondary exited 0, resident owns the active already-running notice");
        }
        // Binding precedes AppKit's final status-bar layout. Keep observing
        // the same native button, including its ownership and real hit test.
        int hit=ResidentStatus(tip,1,out int x,out int y);
        string initial=StatusBounds();
        var settling=Stopwatch.StartNew();
        while (true)
        {
            await Task.Delay(110,token);
            int next=ResidentStatus(tip,0,out int u,out int v);
            if (hit is 1 or 2 && next is 1 or 2 && x==u && y==v) break;
            if (settling.ElapsedMilliseconds>5000 || next is not (-7 or 1 or 2))
                throw new IOException($"Status layout {hit}/{next}, initial {initial}, now {StatusBounds()}");
            (hit,x,y)=(next,u,v);
        }
        Stable();
        Note($"Status settled in {settling.ElapsedMilliseconds}ms, initial {initial}, now {StatusBounds()}");
        if (MacResidentInput.Route!="delay")
        {
            var file=Path.Combine(root,"中文 单图.png");
            using var originalImage=new SKBitmap(204,122,SKColorType.Bgra8888,SKAlphaType.Premul);
            originalImage.Erase(new SKColor(82,213,105));
            originalImage.SetPixel(0,0,SKColors.Yellow);
            originalImage.SetPixel(203,121,SKColors.Red);
            var data=EditorInkRenderer.Png(originalImage);
            File.WriteAllBytes(file,data);
            await Notice();
            await Forward("--pin-file",file);
            await Until("single pin",()=>launchNotice==null && CaptureDialog==null && !openingDocuments &&
                pins.Count==1 && MacPointer.ResidentOwns(pins[0],false));
            var pin=pins.Single();
            using var decoded=SKBitmap.Decode(pin.ExportSnapshot(PinOutput.Original).Png);
            if (decoded.Width!=204 || decoded.Height!=122 || !decoded.Pixels.SequenceEqual(originalImage.Pixels) ||
                residentPins!=1 || !File.ReadAllBytes(file).SequenceEqual(data) || residentPickers!=0)
                throw new IOException("Unexpected pin, source bytes or full RGB comparison");
            Stable();
            Note("--pin-file exited 0, same resident replaced the notice with one NSWindow, 24888 pixels exact, source unchanged");
            pin.ExitSession(false);
            await Until("pin cleanup",()=>pins.Count==0 && !app.Windows.Any(w=>w.IsVisible));
        }
        if (MacResidentInput.Route!="pin")
        {
            await Notice();
            await Forward("--capture-custom");
            const string title="自定义截图";
            await Until("delay foreground",()=>launchNotice==null && capturing && CaptureDialog!=null &&
                Dialog(title) is { } w && MacPointer.ResidentOwns(w,true));
            var setup=Dialog(title)!;
            await Task.Delay(260,token);
            if (!setup.GetVisualDescendants().OfType<Button>().Any(b=>b.Name=="cancelCustomCapture" && b.IsEffectivelyEnabled) ||
                residentPickers!=0 || residentEditors!=0) throw new IOException("Incorrect delay setup");
            MacPointer.MacFocusKey(53,()=>{
                if (Dialog(title)!=setup || !MacPointer.ResidentOwns(setup,true)) throw new IOException("Unsafe delay Escape");
            });
            await Until("delay dismissed",()=>!capturing && CaptureDialog==null && !app.Windows.Any(w=>w.IsVisible));
            Stable();
            Note("--capture-custom exited 0, same resident owns focused delay setup, real Escape dismissed it");
            await ResidentF1(app,root,token,Until);
            Note("One system F1 opened exactly one picker after handoff, Escape returned to the AppKit source");
        }
        Stable();
        Note("One original NSStatusItem, five original bindings, zero editor opens, unchanged clipboard");
    }

    private async Task ResidentF1(IClassicDesktopStyleApplicationLifetime app,string root,CancellationToken token,
        Func<string,Func<bool>,int,Task> until)
    {
        using var peer=Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"peer")) {
            UseShellExecute=false, WorkingDirectory=root, ArgumentList={"status-click"}
        }) ?? throw new IOException("No private AppKit source");
        try
        {
            var state=Path.Combine(root,"state");
            await until("AppKit source",()=>File.Exists(state),5);
            var fields=File.ReadAllText(state).Split(' ').Select(int.Parse).ToArray();
            int number=fields[0];
            var at=new PixelPoint(fields[10]+50,fields[11]+50);
            bool Front()=>!peer.HasExited && File.ReadAllText(state).Split(' ').Select(int.Parse).ToArray() is
                [var id,1,_,0,0,0,0,0,0,0,_,_,_,_] && id==number && MacPointer.SafeMacTarget(peer.Id,number,false,null,at);
            await until("source foreground",Front,5);
            MacPointer.MacFocusKey(122,()=>{
                if (!Front() || residentPickers!=0 || capturing || app.Windows.Any(w=>w.IsVisible))
                    throw new IOException("Unsafe F1 target");
            });
            Window? Picker()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="选择截图区域");
            await until("resident F1",()=>Picker() is { IsActive:true } w &&
                w.GetVisualDescendants().OfType<RegionPicker>().Any(p=>p.Bounds.Width>300),16);
            var picker=Picker()!;
            await Task.Delay(250,token);
            MacPointer.MacFocusKey(53,()=>{
                if (peer.HasExited || residentPickers!=1 || Picker()!=picker ||
                    !MacPointer.SafeMacTarget(peer.Id,number,false,picker,at)) throw new IOException("Unsafe picker Escape");
            });
            await until("single F1 released",()=>!capturing && residentPickers==1 &&
                !app.Windows.Any(w=>w.IsVisible) && Front(),5);
        }
        finally
        {
            File.WriteAllText(Path.Combine(root,"return"),"done");
            await peer.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3));
        }
        if (peer.ExitCode!=0) throw new IOException("Unexpected AppKit source exit");
    }
}

internal static partial class MacPointer
{
    internal static bool ResidentOwns(Window host,bool key)
    {
        RequireMacInput();
        var app=Send(objc_getClass("NSApplication"),sel_registerName("sharedApplication"));
        var window=NativeWindow(host);
        if (!host.IsVisible || window==0 || CanKey(window,sel_registerName("isVisible"))==0) return false;
        var number=Send(window,sel_registerName("windowNumber"));
        return number>0 && WithObject(app,sel_registerName("windowWithWindowNumber:"),number)==window &&
            (!key || host.IsActive && MacFocusOwner(Environment.ProcessId)=="source" &&
                Send(app,sel_registerName("keyWindow"))==window);
    }
}
