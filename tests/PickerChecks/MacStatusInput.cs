#if CLASSIC_NATIVE || FLYPIN_DIAGNOSTICS
#error Status input requires the resident application, real capture and ordinary startup.
#endif
using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace FlyPin.Desktop;

// F10-05 clicks the real status button. F10-01 starts from an active peer
// and presses F1 only. Neither path dispatches an action or replaces capture.
internal static class MacStatusInput
{
    internal static string Root = "", Peer = "";
    internal static string Case = Environment.GetEnvironmentVariable("FLYPIN_CI_STATUS_CASE") ?? "";
    internal static bool Conflict => Case == "status-conflict";
    internal static bool Copy => Case == "status-copy";
    internal static bool Through => Case == "status-through";
    internal static bool Refresh => Case is "status-refresh" or "status-refresh-button";
    internal static bool Nested => Case == "status-nested";
    internal static bool Pointer => Case is "status-pointer-key" or "status-pointer-menu";
    internal static bool ScrollLayout => Case=="status-scroll-layout";
    internal static bool Scroll => ScrollLayout || Case is "status-scroll-inside" or "status-scroll-outside";
    internal static bool Question => Case is "status-question-web" or "status-question-chat" or "status-question-full";
    internal static bool Release => Case is "status-release-fresh" or "status-release-legacy" or "status-release-candidate";
    internal static bool Startup => Conflict || Through || Release || Refresh || Nested || Pointer || Scroll || Question || Case is "status-fresh" or "status-legacy";
    private static Process? coldSource;
    internal static string? BeforeStartup;
    private static Process Source() => Process.Start(new ProcessStartInfo(Peer) {
        WorkingDirectory = Root, UseShellExecute = false, ArgumentList = { Conflict || Question ? Case : "status-click" }
    }) ?? throw new IOException("No AppKit source");

    [DllImport("libSystem.dylib")] private static extern uint geteuid();
    [STAThread]
    public static int Main(string[] args)
    {
        var workspace = Environment.GetEnvironmentVariable("GITHUB_WORKSPACE") ?? "";
        var temp = Environment.GetEnvironmentVariable("RUNNER_TEMP") ?? "";
        if (!OperatingSystem.IsMacOS() || geteuid() == 0 ||
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
            !Path.IsPathFullyQualified(workspace) || !Path.IsPathFullyQualified(temp) ||
            !AppContext.BaseDirectory.StartsWith(Path.TrimEndingDirectorySeparator(temp) + "/", StringComparison.Ordinal))
            return 2;
        if (args is ["--snap-controls"]) return global::Program.Main(args);
        // AppKit also receives raw process arguments. A DLL path or a test
        // helper argument can be delivered to the Finder document handler.
        if (!Startup && !Copy && Case is not ("status-click" or "status-right")) return 2;
        var root = Path.Combine(workspace,"artifacts","parity",RuntimeInformation.RuntimeIdentifier,"mac-" + Case);
        var peer = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../peer"));
        if (args.Length != 0 || Environment.GetCommandLineArgs().Length != 1 ||
            Path.GetFileName(Environment.ProcessPath) != "FlyPin.Save" ||
            Directory.Exists(root) || !File.Exists(peer) ||
            !peer.StartsWith(Path.TrimEndingDirectorySeparator(temp) + "/", StringComparison.Ordinal) ||
            Portable.Data != Path.Combine(AppContext.BaseDirectory,"env","data") ||
            typeof(MacStatusInput).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute),false)
                .Cast<System.Reflection.AssemblyMetadataAttribute>().Any(a => a.Key == "FlyPinStartupCatalog")) return 2;
        var files = Directory.Exists(Portable.Data) ? Directory.GetFileSystemEntries(Portable.Data) : [];
        var settings = Case switch {
            "status-legacy" or "status-release-legacy" => "settings.xml",
            "status-release-candidate" => RegionToolbarSettings.FileName,
            _ => null
        };
        if (settings != null ? files.Length != 1 || files[0] != Path.Combine(Portable.Data,settings)
            : files.Length != 0) return 2;
        Root = root;
        Peer = peer;
        Directory.CreateDirectory(root);
        try
        {
            MacPointer.RequireMacInput();
            if (Scroll) new LongCaptureSettings(LongTrimReverse:true).Store(Portable.Data);
            if (Startup)
            {
                // The external foreground app must already own its key window
                // when Program.Main starts. It never reactivates itself.
                coldSource = Source();
                var state = Path.Combine(root,"state");
                var timer = Stopwatch.StartNew();
                while (!File.Exists(state))
                {
                    if (coldSource.HasExited || timer.Elapsed.TotalSeconds > (Question ? 14 : 5))
                        throw new IOException("AppKit source not ready for cold launch");
                    Thread.Sleep(40);
                }
                BeforeStartup = File.ReadAllText(state);
            }
            return global::Program.Main(args);
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(root,"error.txt"),error.ToString());
            return 1;
        }
        finally
        {
            if (coldSource != null) File.WriteAllText(Path.Combine(root,"return"),"done");
        }
    }

    internal static async void Observe(string root)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime app)
            throw new InvalidOperationException();
        try
        {
            if (app.MainWindow is not SaveWindow host || app.ShutdownMode != ShutdownMode.OnExplicitShutdown)
                throw new IOException("Missing resident window");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(Question || Scroll ? 90 : 32));
            using var process = coldSource ?? Source();
            try
            {
                if (Question) await host.TestMacQuestion(app,process,root,timeout.Token);
                else await host.TestStatusClick(app,process,root,timeout.Token);
            }
            finally { File.WriteAllText(Path.Combine(root,"return"),"done"); }
            await process.WaitForExitAsync(timeout.Token);
            if (process.ExitCode != 0 || app.Windows.Any(w => w.IsVisible)) throw new IOException("Incomplete cleanup");
            File.AppendAllText(Path.Combine(root,"checks.txt"),"PASS\n");
            app.Shutdown(0);
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(root,"error.txt"),error.ToString());
            Console.Error.WriteLine(error);
            app.Shutdown(1);
        }
    }
}

public partial class SaveWindow
{
    private static int editorOpens;
    private static string editorOrigin = "none";

    static SaveWindow()
    {
        if (MacStatusInput.Root.Length == 0) return;
        Window.WindowOpenedEvent.AddClassHandler<SaveWindow>((window,_) =>
        {
            editorOpens++;
            var methods = new StackTrace(false).GetFrames().Select(frame => frame.GetMethod())
                .Where(method => method?.DeclaringType != null && (method.Module.Assembly == typeof(SaveWindow).Assembly ||
                    method.DeclaringType.Name is "Window" or "ClassicDesktopStyleApplicationLifetime"))
                .Select(method => method!.DeclaringType!.Name + "." + method.Name).Take(12);
            editorOrigin = string.Join("/",methods);
            Console.WriteLine($"::notice title=Mac F10-01 editor::opened={editorOpens} tray={window.tray != null} origin={editorOrigin}");
        },RoutingStrategies.Direct,true);
        // Observe only after ordinary startup. The source and the observer
        // must not cause AppKit activation or an editor show during setup.
        DispatcherTimer.RunOnce(() => MacStatusInput.Observe(MacStatusInput.Root),
            TimeSpan.FromMilliseconds(800),DispatcherPriority.Background);
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    [DllImport("libMacStatusInput.dylib")] private static extern int statusPoint(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string tip,int bind,out int x,out int y);
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    [DllImport("libMacStatusInput.dylib")] private static extern void observeStatusMenu(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string directory,int sourcePid);
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    [DllImport("libMacStatusInput.dylib")] private static extern void statusMenuCounts(
        out int began,out int ended,out int cancelled,int finish);
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    [DllImport("libMacStatusInput.dylib")] private static extern int statusCopyStage();
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    [DllImport("libMacStatusInput.dylib")] private static extern int statusCopiedPNG(
        nint generation,[Out] byte[] png,int capacity);

    internal async Task TestStatusClick(IClassicDesktopStyleApplicationLifetime app, Process peer, string root,
        CancellationToken stop)
    {
        string stateFile = Path.Combine(root,"state"), stage = "startup";
        void Note(string text)
        {
            var feature = MacStatusInput.ScrollLayout ? "F06-03" : MacStatusInput.Scroll ? "F06-11" :
                MacStatusInput.Through ? "F04-15" : MacStatusInput.Pointer ? "F01-17" : MacStatusInput.Nested ? "F01-33" :
                MacStatusInput.Refresh ? "F01-18" : MacStatusInput.Release ? "F01-04" :
                MacStatusInput.Copy ? "F01-02" : MacStatusInput.Conflict ? "F01-01" :
                MacStatusInput.Startup ? "F10-01" : "F10-05";
            if (MacStatusInput.Scroll ? text.StartsWith("scroll ") || text.StartsWith("stage=")
                : MacStatusInput.Pointer ? text.StartsWith("cursor ") || text.StartsWith("stage=")
                : MacStatusInput.Refresh ? text.StartsWith("F5 ") || text.StartsWith("stage=")
                : !MacStatusInput.Release || text.StartsWith("F1 drag") || text.StartsWith("single Esc"))
                Console.WriteLine($"::notice title=Mac {feature} {MacStatusInput.Case}::{text}");
            File.AppendAllText(Path.Combine(root,"checks.txt"),text + "\n");
        }
        MacPeer State(bool duringMenu=false)
        {
            if (peer.HasExited) throw new IOException($"AppKit source exited {peer.ExitCode}");
            var file = duringMenu ? Path.Combine(root,"menu-state") : stateFile;
            if (!File.Exists(file)) throw new IOException("Missing native source snapshot");
            if (File.ReadAllText(file).Split(' ').Select(int.Parse).ToArray() is not
                [var id,var front,var lost,var down,var up,var wheel,var f6,var esc,var enter,var f1,var x,var y,var r,var b])
                throw new IOException("Incomplete AppKit state");
            return new(id,front,lost,down,up,wheel,f6,esc,enter,f1,new PixelRect(x,y,r-x,b-y));
        }
        async Task Wait(string label, Func<bool> ready, double seconds=6)
        {
            stage = label;
            var timer = Stopwatch.StartNew();
            while (!ready())
            {
                if (peer.HasExited) throw new IOException($"Source exited {peer.ExitCode} at {stage}");
                if (timer.Elapsed.TotalSeconds > seconds) throw new IOException($"Timeout at {stage}");
                await Task.Delay(35,stop);
            }
        }
        (int,int,int) Menu(bool finish=false)
        {
            statusMenuCounts(out int began,out int ended,out int cancelled,finish ? 1 : 0);
            return (began,ended,cancelled);
        }
        await Wait("native source",() => File.Exists(stateFile));
        await Task.Delay(500,stop);
        var icons = TrayIcon.GetIcons(Application.Current!);
        var displays = MacPointer.ActiveDisplays();
        var startup = $"resident={workbench} channel={canReactivate} editor={IsVisible} capture={capturing} " +
            $"document={source != null} tray={tray != null} visible={tray?.IsVisible} menu={tray?.Menu != null} " +
            $"tip={!string.IsNullOrEmpty(tray?.ToolTipText)} registered={icons?.Count} same={icons?.Contains(tray!) == true} " +
            $"monitor={macTrayClick != null} screens={string.Join(" / ",displays)} editor opens={editorOpens} origin={editorOrigin}";
        Note(startup);
        if (tray is not { IsVisible:true, Menu:not null, ToolTipText:{ Length:>0 } tip } icon ||
            icons is not [var only] || only != icon || editorOpens != 0 || IsVisible || app.Windows.Any(w => w.IsVisible) || capturing ||
            displays is not [var screen] || screen.Position != default || screen.Width > 8192 || screen.Height > 8192)
            throw new IOException("Unsafe resident status click. " + startup);
        var document = source;
        var baseline = State();
        var safe = baseline.Safe;
        bool cold = MacStatusInput.Startup;
        bool release = MacStatusInput.Release;
        bool drawing = MacStatusInput.Refresh || MacStatusInput.Nested || MacStatusInput.Pointer || MacStatusInput.Scroll;
        FrozenReference? frozen = null;
        static string[] Files() => Directory.EnumerateFiles(Portable.Data,"*",SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal).Select(file => file + "|" + Convert.ToBase64String(File.ReadAllBytes(file))).ToArray();
        var originalFiles = release ? Files() : [];
        bool needStableSource = MacStatusInput.Through || MacStatusInput.Scroll;
        if (needStableSource)
        {
            // F04-15 and F06-11 require the independent window to be ready.
            // Record any startup focus changes independently. Never activate
            // the peer again, or allow a different receiver or prior input.
            var original = MacStatusInput.BeforeStartup!.Split(' ');
            int id = int.Parse(original[0]);
            var stable = Stopwatch.StartNew();
            await Wait("stable original input receiver",() =>
            {
                var now = State();
                if (now != baseline || now.Front != 1 || MacPointer.MacFocusOwner(peer.Id) != "source")
                    stable.Restart();
                baseline = now;
                return now.Number == id && stable.ElapsedMilliseconds >= 450;
            });
            Note($"startup source lost={original[2]} to {baseline.Lost}, stable foreground {baseline.Counts}");
        }
        else if (cold && (File.ReadAllText(stateFile) != MacStatusInput.BeforeStartup || baseline.Front != 1 || baseline.Lost != 0))
            throw new IOException($"Cold start changed original foreground source, {baseline.Counts} owner={MacPointer.MacFocusOwner(peer.Id)}");
        if (baseline != new MacPeer(baseline.Number,1,needStableSource ? baseline.Lost : 0,0,0,0,0,0,0,0,safe) ||
            baseline.Number <= 0 || !screen.Contains(safe) || safe.Width < 800 || safe.Height < 460)
            throw new IOException("Unstable source or insufficient content area");
        var box = new PixelRect(safe.X + (MacStatusInput.Nested ? 200 : 104),safe.Y + 60,520,240);
        var center = new PixelPoint(box.X + 260,box.Y + 120);
        var before = MacPointer.FocusGeneration();
        int owner = 0, opened = 0, down = 0, up = 0, esc = 0;
        using var windows = Window.WindowOpenedEvent.AddClassHandler<Window>((_,_) => opened++,
            RoutingStrategies.Direct,true);
        Window? Selector() => app.Windows.SingleOrDefault(w => w.IsVisible && w.Title == "选择截图区域");
        string WindowState()
        {
            var details = app.Windows.Select(w =>
            {
                var picker = w.GetVisualDescendants().OfType<RegionPicker>().FirstOrDefault();
                return $"type={w.GetType().Name} pickerTitle={w.Title == "选择截图区域"} visible={w.IsVisible} " +
                    $"active={w.IsActive} showActivated={w.ShowActivated} bounds={picker?.Bounds.Size} passive={picker?.MacPassive}";
            });
            return string.Join(" / ",details);
        }
        PixelPoint PointFor(bool bind=false)
        {
            int hit = statusPoint(icon.ToolTipText!,bind ? 1 : 0,out int x,out int y);
            if (hit is not (1 or 2)) throw new IOException($"Unverified NSStatusBarButton at {stage}, stage code={hit}");
            owner = hit;
            return new(x,y);
        }
        async Task Click(bool right)
        {
            stage = right ? "right click" : "left click";
            var point = PointFor();
            void Guard()
            {
                stop.ThrowIfCancellationRequested();
                if (tray != icon || icon.ToolTipText != tip || !icon.IsVisible || capturing ||
                    app.Windows.Any(w => w.IsVisible) || State() != baseline ||
                    !MacPointer.SafeMacTarget(peer.Id,baseline.Number,false,null,center) || point != PointFor())
                    throw new IOException("Unsafe tray target before " + stage);
            }
            MacPointer.MacFocusMouse(5,point,Guard);
            await Task.Delay(160,stop);
            Note($"resident status button, {stage} at {point}, system hit={(owner == 1 ? "window" : "own AX role")}");
            // Queue the pair together, before AppKit starts a nested menu loop.
            if (right) MacPointer.StatusRightClick(point,Guard);
            else
            {
                MacPointer.MacFocusMouse(1,point,Guard);
                MacPointer.MacFocusMouse(2,point,Guard);
            }
        }
        PixelPoint button = default;
        if (!release && !drawing)
        {
            stage = "binding";
            try
            {
                icon.ToolTipText = "FlyPin-" + Guid.NewGuid().ToString("N");
                PointFor(true);
            }
            finally { icon.ToolTipText = tip; }
            button = PointFor();
        }
        bool ProfileMatches()
        {
            bool legacy = MacStatusInput.Case == "status-legacy";
            return workbench && canReactivate && macTrayClick != null && editorOpens == 0 && !IsVisible &&
                GlobalF1.IsChecked == true && PauseFullscreen.IsChecked == legacy &&
                shortcut != null && bindings.GetValueOrDefault(new ShortcutBinding("F1",0),-1) == 0 &&
                (!legacy || HistorySettings.LegacyValue(Portable.Data,"CaptureTextButtons") == "true") &&
                !File.Exists(Path.Combine(Portable.Data,ShortcutProfile.FileName));
        }
        void SystemF1()
        {
            MacPointer.MacFocusKey(122,() =>
            {
                stop.ThrowIfCancellationRequested();
                if (tray != icon || !icon.IsVisible || editorOpens != 0 || opened != 0 || capturing ||
                    app.Windows.Any(w => w.IsVisible) || State() != baseline ||
                    !MacPointer.SafeMacTarget(peer.Id,baseline.Number,false,null,center))
                    throw new IOException("Unsafe or changed F1 target");
            });
        }
        async Task VerifyConflict()
        {
            stage = "external F1 conflict";
            var key = new ShortcutBinding("F1",0);
            var defaults = ShortcutProfile.Parse(["F1","Ctrl+2","Alt+1","Ctrl+3","Alt+2",""]);
            var retained = registered.ToDictionary();
            var labels = icon.Menu!.Items.OfType<NativeMenuItem>().ToArray();
            var warning = labels.SingleOrDefault(item => item.Header == "F1 已被占用，可从托盘操作");
            var retry = labels.SingleOrDefault(item => item.Header == RetryShortcutLabel);
            if (bindings.Count != defaults.Count || !defaults.All(pair => bindings.GetValueOrDefault(pair.Key,-1) == pair.Value) ||
                registered.Count != 4 || registered.ContainsKey(key) || !registered.Keys.All(defaults.ContainsKey) ||
                GlobalF1.IsChecked != true || warning is not { IsEnabled:false, IsVisible:true } ||
                retry is not { IsEnabled:true, IsVisible:true } || shortcutError != "F1 已被占用，将自动重试。")
                throw new IOException($"Expected only F1 blocked, registered={registered.Count} F1={shortcut != null} " +
                    $"conflict={shortcutError != null} warning={warning?.IsVisible} retry={retry?.IsEnabled}");
            Note("external Carbon F1 reserved, tray conflict visible, retry enabled, Ctrl+2 Alt+1 Ctrl+3 Alt+2 registered");
            SystemF1();
            var receipt = Path.Combine(root,"f1-calibration");
            await Wait("peer F1 receipt and release",() => File.Exists(receipt));
            if (File.ReadAllText(receipt) != "Carbon" || State() != baseline || opened != 0 || capturing ||
                MacPointer.FocusGeneration() != before) throw new IOException("F1 not exclusively delivered to its initial owner");
            await Wait("automatic F1 recovery",() => shortcut != null && shortcutError == null && !warning.IsVisible);
            if (registered.Count != 5 || !retained.All(pair => registered.GetValueOrDefault(pair.Key) == pair.Value) ||
                !retry.IsEnabled || !retry.IsVisible || !ProfileMatches() || State() != baseline || opened != 0 || capturing ||
                MacPointer.FocusGeneration() != before) throw new IOException("Recovery changed other shortcuts or session");
            Note("peer received F1 once, released Carbon binding, automatic retry retained the four original registrations and cleared warning");
        }
        async Task VerifyRight(int expectedWindows)
        {
            await Click(true);
            await Wait("native menu open and cancel",() => Menu() == (1,1,1));
            var during = State(true);
            Note($"tracked FlyPin NSMenu before cancel, source {during.Counts}");
            // AppKit may hand keyboard focus to the status menu. Count one
            // such transition only if observed during actual tracking.
            if (during != baseline && during != (baseline with { Front=0, Lost=baseline.Lost+1 }))
                throw new IOException("Unexpected source input or focus transition while tracking");
            var restored = baseline with { Lost=during.Lost };
            await Wait("menu returning to original source",() => State() == restored &&
                MacPointer.SafeMacTarget(peer.Id,baseline.Number,false,null,center));
            await Task.Delay(300,stop);
            if (opened != expectedWindows || capturing || source != document || State() != restored ||
                Menu() != (1,1,1) || !MacPointer.SafeMacTarget(peer.Id,baseline.Number,false,null,center) ||
                MacPointer.FocusGeneration() != before)
                throw new IOException("Right click affected the session");
            Note($"right click opened FlyPin NSMenu once, cancelTracking and end, no picker or clipboard change, source {restored.Counts}");
        }
        observeStatusMenu(root,peer.Id);
        bool direct = MacStatusInput.Copy;
        int commands = 0;
        var copy = direct ? icon.Menu.Items.OfType<NativeMenuItem>().Single(item => item.Header == "截图并复制") : null;
        void ObserveCopy(object? sender,EventArgs args) => commands++;
        if (copy != null) copy.Click += ObserveCopy;
        try
        {
            if (MacStatusInput.Through)
            {
                stage = "pin mouse pass-through";
                await TestMacThrough(app,peer,root,stop,baseline,() => State(),icon,button,() => PointFor(),Note);
                return;
            }
            if (MacStatusInput.Case == "status-right")
            {
                await VerifyRight(0);
                return;
            }
            if (cold)
            {
                if (MacStatusInput.Conflict) await VerifyConflict();
                stage = "cold F1";
                if (!ProfileMatches()) throw new IOException($"Bad startup state, enabled={GlobalF1.IsChecked}, " +
                    $"pause={PauseFullscreen.IsChecked}, F1 registered={shortcut != null}");
                if (!release && !drawing) Note($"cold startup preserved foreground, native icon={button}, hit={(owner == 1 ? "window" : "own AX role")}, " +
                    $"registered F1, PauseFullscreen={PauseFullscreen.IsChecked}, workbench opens={editorOpens}");
                if (MacStatusInput.Pointer)
                {
                    var hotspot = new PixelPoint(box.X+140,box.Y+120);
                    void SourceGuard()
                    {
                        stop.ThrowIfCancellationRequested();
                        if (opened != 0 || capturing || State() != baseline || !safe.Contains(hotspot) ||
                            app.Windows.Any(w => w.IsVisible) ||
                            !MacPointer.SafeMacTarget(peer.Id,baseline.Number,false,null,hotspot))
                            throw new IOException("Unsafe native cursor source");
                    }
                    MacPointer.MacFocusMouse(5,hotspot,SourceGuard);
                    await Task.Delay(350,stop);
                    SourceGuard();
                    frozen = ReadFrozenReference(hotspot,(int)(Screens.ScreenFromPoint(hotspot)?.Scaling ?? 0));
                    Note($"cursor before F1 at {hotspot}, image origin {frozen.Left},{frozen.Top}, scale={frozen.Scale}");
                }
                SystemF1();
            }
            else if (direct)
            {
                await Click(true);
                await Wait("native copy command",() => Menu().Item2 == 1 && (commands == 1 || Menu().Item3 != 0));
                if (Menu() != (1,1,0) || commands != 1 || statusCopyStage() != 2)
                    throw new IOException($"No native direct-copy click, AX stage={statusCopyStage()}, commands={commands}, menu={Menu()}");
                var during = State(true);
                if (during != baseline && during != (baseline with { Front=0,Lost=1 }))
                    throw new IOException("Unexpected source activity during copy menu");
                Note($"system click on FlyPin AX menu item, command once, tracking source {during.Counts}");
            }
            else await Click(false);
            var startupTimer = Stopwatch.StartNew();
            await Wait("screencapture and picker creation",() => !direct && Menu().Item1 != 0 || Selector() != null ||
                cold && State().F1 != 0,release || drawing ? 16 : 12);
            if (cold && State().F1 != 0) throw new IOException("Raw F1 reached source instead of resident FlyPin");
            if (Menu() != (direct ? (1,1,0) : (0,0,0)) || Selector() is not { } window || !capturing || opened != 1)
                throw new IOException("Expected exactly one picker");
            await Wait("picker layout",() => window.GetVisualDescendants().OfType<RegionPicker>().Any(p => p.Bounds.Width >= 900));
            var picker = window.GetVisualDescendants().OfType<RegionPicker>().Single();
            var expected = picker.StatusPixels(screen,box);
            Note($"real frame matched, elapsed={startupTimer.ElapsedMilliseconds} ms, {WindowState()}");
            await Wait("active picker",() => window.IsActive && State().Front == 0);
            window.AddHandler(PointerPressedEvent,(_,_) => down++,RoutingStrategies.Tunnel,true);
            window.AddHandler(PointerReleasedEvent,(_,_) => up++,RoutingStrategies.Tunnel,true);
            window.AddHandler(KeyDownEvent,(_,e) => { if (e.Key == Key.Escape) esc++; },RoutingStrategies.Tunnel,true);
            await Task.Delay(320,stop);
            var inactive = baseline with { Front=0,Lost=baseline.Lost+1 };
            if (direct && State(true).Lost == 1 && State().Lost == 2) inactive = inactive with { Lost=2 };
            void Guard(PixelPoint point)
            {
                stop.ThrowIfCancellationRequested();
                if (State() != inactive || Selector() != window || !safe.Contains(point) ||
                    !MacPointer.SafeMacTarget(peer.Id,baseline.Number,false,window,point))
                    throw new IOException("Unsafe picker input target at " + stage);
            }
            void Mouse(uint type,PixelPoint point) => MacPointer.MacFocusMouse(type,point,() => Guard(point));
            if (cold)
            {
                Guard(center);
                if (down != 0 || up != 0 || editorOpens != 0 || !capturing || picker.MacPassive ||
                    !picker.StatusFirstLayer || window.GetVisualDescendants().OfType<RegionPicker>().Single() != picker)
                    throw new IOException("F1 picker did not open directly");
                Note($"single system F1 opened one first-layer selector with real source marker, no clicks, source {State().Counts}");
            }
            if (!cold || release || drawing)
            {
                stage = "drag";
                var originalWindow = MacPointer.PickerInputWindow(window,false);
                var origin = window.PointToScreen(default);
                var reference = direct ? picker.DirectPixels(expected) : null;
                bool toolbarSeen = false;
                if (direct) picker.LayoutUpdated += (_,_) => toolbarSeen |= !picker.DirectMode;
                var end = new PixelPoint(box.Right,box.Bottom);
                Mouse(5,box.Position);
                await Task.Delay(130,stop);
                Mouse(1,box.Position);
                try
                {
                    await Task.Delay(90,stop);
                    Mouse(6,center);
                    await Task.Delay(90,stop);
                    Mouse(6,end);
                    await Task.Delay(100,stop);
                }
                finally { Mouse(2,end); }
                if (direct)
                {
                    await Wait("automatic copy on release",() => !capturing && !window.IsVisible &&
                        !app.Windows.Any(w => w.IsVisible) && MacPointer.FocusGeneration() != before);
                    if (down != 1 || up != 1 || esc != 0 || toolbarSeen || commands != 1 || opened != 1 ||
                        editorOpens != 0 || source != document || !Message.Text!.StartsWith("已复制截图。",StringComparison.Ordinal))
                        throw new IOException("Copy did not complete on the first release without a toolbar");
                    var generation = MacPointer.FocusGeneration();
                    var png = new byte[4 * 1024 * 1024];
                    int size = statusCopiedPNG(generation,png,png.Length);
                    if (size <= 0) throw new IOException($"No stable native PNG/TIFF, stage={size}");
                    using var image = SkiaSharp.SKBitmap.Decode(png.AsSpan(0,size));
                    if (image == null || image.Width != expected.Width || image.Height != expected.Height ||
                        !image.Pixels.AsSpan().SequenceEqual(reference))
                        throw new IOException($"Pasteboard pixel mismatch, expected {expected.Size}, actual {image?.Width}x{image?.Height}");
                    Note($"real drag {expected}, no toolbar, NSPasteboard single image and all {reference!.Length} pixels matched, " +
                        $"foreground={MacPointer.MacFocusOwner(peer.Id)} source {State().Counts}");
                    var original = inactive with { Front=1 };
                    await Wait("direct-copy returning to original key window",() => State() == original &&
                        MacPointer.SafeMacTarget(peer.Id,baseline.Number,false,null,center));
                    await Task.Delay(400,stop);
                    if (State() != original || opened != 1 || commands != 1 || Menu() != (1,1,0) ||
                        MacPointer.FocusGeneration() != generation || !MacPointer.SafeMacTarget(peer.Id,baseline.Number,false,null,center))
                        throw new IOException("Duplicate direct-copy delivery or source did not retain focus");
                    Note($"direct copy returned to the same application and key window, no extra input, source {original.Counts}");
                    return;
                }
                await Task.Delay(420,stop);
                Guard(center);
                if (!capturing || down != 1 || up != 1 || !picker.StatusToolbar(expected) ||
                    MacPointer.FocusGeneration() != before) throw new IOException("No exact retained selection and toolbar");
                if (MacStatusInput.Scroll)
                {
                    stage = MacStatusInput.ScrollLayout ? "long layout" : "long pointer";
                    await VerifyMacScrollPointer(app,peer,root,window,picker,box,expected,inactive,() => State(),
                        Guard,before,Note,stop);
                    if (editorOpens != 0 || esc != 0 || capturing || source != document || pinEditor != null)
                        throw new IOException("Unexpected scroll editor or command");
                    return;
                }
                if (MacStatusInput.Pointer)
                {
                    stage = "frozen cursor";
                    await VerifyMacPointer(app,peer,root,window,picker,box,expected,inactive,() => State(),
                        Guard,before,frozen!,Note,stop);
                    if (opened != 1 || editorOpens != 0 || esc != 0 || Menu() != (0,0,0) ||
                        capturing || source != document || pinEditor != null)
                        throw new IOException("Unexpected cursor test window, command or editor");
                    return;
                }
                if (MacStatusInput.Nested)
                {
                    stage = "nested F1";
                    await VerifyMacNested(app,peer,root,window,picker,box,expected,inactive,() => State(),
                        Guard,before,Note,stop);
                    if (down != 4 || up != 4 || opened != 1 || editorOpens != 0 || esc != 0 ||
                        Menu() != (0,0,0) || capturing || source != document || pinEditor != null)
                        throw new IOException("Unexpected nested window, pointer count or command");
                    return;
                }
                if (MacStatusInput.Refresh)
                {
                    stage = "F5";
                    await VerifyMacRefresh(app,peer,root,window,picker,box,expected,inactive,() => State(),
                        Guard,before,Note,stop);
                    if (opened != 1 || editorOpens != 0 || esc != 1 || Menu() != (0,0,0) ||
                        capturing || source != document || pinEditor != null)
                        throw new IOException("Unexpected refresh window, command or editor");
                    return;
                }
                if (release)
                {
                    if (originalWindow == 0 || originalWindow != MacPointer.PickerInputWindow(window,false) ||
                        origin != screen.Position || window.PointToScreen(default) != origin || !window.IsActive ||
                        window.ClientSize.Width != screen.Width || window.ClientSize.Height != screen.Height ||
                        opened != 1 || editorOpens != 0 || source != null || pinEditor != null ||
                        !app.Windows.Where(w => w.IsVisible).SequenceEqual([window]) ||
                        !originalFiles.SequenceEqual(Files()) || !picker.ReleaseToolbar(screen,MacStatusInput.Case))
                        throw new IOException($"Release changed screen, window, files or toolbar. origin={origin} screen={screen} " +
                            $"client={window.ClientSize} filesStable={originalFiles.SequenceEqual(Files())} layout={picker.ReleaseLayout()}");
                    Note($"F1 drag {expected}, original picker on {screen}, toolbar {picker.ReleaseLayout()}, no file, clipboard or editor change");
                }
                else Note($"real screencapture matched source, picker drag {expected}, down/up=1/1, retained toolbar visible, source {State().Counts}");
            }
            stage = "Esc";
            MacPointer.MacFocusKey(53,() => Guard(center));
            baseline = inactive with { Front=1 };
            await Wait("Esc returning to original key window",() => !capturing && !app.Windows.Any(w => w.IsVisible) &&
                State() == baseline && MacPointer.SafeMacTarget(peer.Id,baseline.Number,false,null,center));
            if (esc != 1 || opened != 1 || source != document || Menu() != (0,0,0) || MacPointer.FocusGeneration() != before)
                throw new IOException("Cancel did not leave a clean resident session");
            Note($"single Esc returned to original app and key window, unchanged clipboard, source {State().Counts}");
            await Task.Delay(480,stop);
            if (cold)
            {
                if (tray != icon || !icon.IsVisible || !release && PointFor() != button || !ProfileMatches() ||
                    release && !originalFiles.SequenceEqual(Files()) ||
                    opened != 1 || State() != baseline || MacPointer.FocusGeneration() != before)
                    throw new IOException("Cold session did not settle back in the original state");
                if (!release) Note("unique menu-bar button and F1 retained, profile honored, workbench opens=0");
                return;
            }
            await VerifyRight(1);
        }
        finally
        {
            if (copy != null) copy.Click -= ObserveCopy;
            var counts = Menu(true);
            Note($"stage={stage}, windows={opened}, {WindowState()}, capturing={capturing}, menu={counts}, " +
                (direct ? $"copyStage={statusCopyStage()} command={commands}, " : "") + $"down/up={down}/{up}, Esc={esc}, " +
                $"foreground={MacPointer.MacFocusOwner(peer.Id)}" + (peer.HasExited ? "" : " " + State().Counts));
            pendingSelection?.Cancel();
            Selector()?.Close();
        }
    }
}

internal sealed partial class RegionPicker
{
    internal bool StatusFirstLayer => depth == 0 && !Browsing && recalled == null;
    internal string ReleaseLayout() => $"{toolbar.Items[0].Action} first, text={toolbar.TextButtons}, " +
        $"actions={toolbar.Items.Length}, visible={Child?.IsEffectivelyVisible}, guideWarning={guideWarning}";
    internal bool ReleaseToolbar(PixelRect screen,string name)
    {
        if (anchor != null || depth != 0 || Browsing || guideWarning || !toolbarOnRelease ||
            Child is not { IsEffectivelyVisible:true } child || toolbar.Items.Length != 20 ||
            !toolButtons.TryGetValue(RegionAction.Save,out var save) || !save.IsEffectivelyVisible ||
            !save.IsEffectivelyEnabled || save.Bounds.Width <= 0 || save.Bounds.Height <= 0 ||
            !screen.Contains(child.PointToScreen(new Point(child.Bounds.Width/2,child.Bounds.Height/2))) ||
            !screen.Contains(save.PointToScreen(new Point(save.Bounds.Width/2,save.Bounds.Height/2)))) return false;
        if (name == "status-release-legacy")
            return toolbar.TextButtons && toolbar.Items[0].Action == RegionAction.Pin &&
                toolbar.Items[1].Action == RegionAction.Arrow && !toolButtons.ContainsKey(RegionAction.Ask);
        return !toolbar.TextButtons && toolbar.Items[0].Action == RegionAction.Box &&
            toolButtons.ContainsKey(RegionAction.Edit);
    }
    internal bool DirectMode => !toolbarOnRelease && regionAction == null && Child is not { IsEffectivelyVisible:true };
    internal SkiaSharp.SKColor[] DirectPixels(PixelRect area)
    {
        if (!StatusFirstLayer || !DirectMode || snapPixels == null) throw new IOException("Not a direct-copy picker");
        var pixels = new SkiaSharp.SKColor[area.Width * area.Height];
        int marked = 0;
        for (int y = 0; y < area.Height; y++)
            for (int x = 0; x < area.Width; x++)
            {
                var color = snapPixels.GetPixel(area.X+x,area.Y+y);
                pixels[y*area.Width+x] = color;
                if (color.Red > 180 && color.Green < 100 && color.Blue < 80) marked++;
            }
        if (marked < 1000) throw new IOException("Missing asymmetric source marker");
        return pixels;
    }
    internal PixelRect StatusPixels(PixelRect screen,PixelRect box)
    {
        var scale = selectionSize.Width / screen.Width;
        if (scale is not (1 or 2) || selectionSize.Width != screen.Width*scale ||
            selectionSize.Height != screen.Height*scale || snapPixels == null) throw new IOException("Unexpected picker frame");
        // Sample only the test window's known sRGB color. Never save the frame.
        var color = snapPixels.GetPixel((box.X + box.Width/2)*scale,(box.Y + box.Height/2)*scale);
        if (Math.Abs(color.Red-46) > 32 || Math.Abs(color.Green-184) > 32 || Math.Abs(color.Blue-145) > 32)
            throw new IOException("Source marker absent from real capture");
        return new(box.X*scale,box.Y*scale,box.Width*scale,box.Height*scale);
    }
    internal bool StatusToolbar(PixelRect expected) => MacRetained(expected,false) && toolbarOnRelease &&
        Child is { IsEffectivelyVisible:true, Bounds.Width:>0, Bounds.Height:>0 };
}

internal static partial class MacPointer
{
    internal static void StatusRightClick(PixelPoint point,Action guard)
    {
        foreach (uint type in new uint[] { 3,4 })
        {
            var evt = CGEventCreateMouseEvent(0,type,new Pair { X=point.X,Y=point.Y },1);
            if (evt != 0) CGEventSetIntegerValueField(evt,1,1);
            PostChecked(evt,guard);
        }
    }
}
