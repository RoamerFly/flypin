#if CLASSIC_NATIVE
#error The full-screen picker must use its production Carbon listener.
#endif
using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkiaSharp;

namespace FlyPin.Desktop;

// F01-36. Opt-in, single-display hosted Mac only. No permission requests,
// desktop reads, accessibility queries, clipboard reads or focus repairs.
internal sealed class MacFullscreenInput : Application
{
    private static string root = "", name = "", peer = "";
    [DllImport("libSystem.dylib")] private static extern uint geteuid();

    [STAThread]
    public static int Main(string[] args)
    {
        var workspace = Environment.GetEnvironmentVariable("GITHUB_WORKSPACE") ?? "";
        var temp = Environment.GetEnvironmentVariable("RUNNER_TEMP") ?? "";
        if (args.Length != 3 || args[0] is not ("fullscreen" or "maximized" or "fullscreen-exit") ||
            !OperatingSystem.IsMacOS() || geteuid() == 0 ||
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
            !Path.IsPathFullyQualified(workspace) || !Path.IsPathFullyQualified(temp)) return 2;
        name = args[0];
        root = Path.GetFullPath(args[1]);
        peer = Path.GetFullPath(args[2]);
        if (root != Path.Combine(workspace,"artifacts","parity",RuntimeInformation.RuntimeIdentifier,"mac-" + name) ||
            Directory.Exists(root) || !File.Exists(peer) || Path.GetFileName(peer) != "peer" ||
            !peer.StartsWith(Path.TrimEndingDirectorySeparator(temp) + "/", StringComparison.Ordinal)) return 2;
        Portable.Data = Directory.CreateDirectory(Path.Combine(root,"env","data")).FullName;
        return AppBuilder.Configure<MacFullscreenInput>().UsePlatformDetect().StartWithClassicDesktopLifetime([]);
    }

    public override void Initialize() => Styles.Add(new FluentTheme());
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime app) throw new InvalidOperationException();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                DesktopTheme.Initialize(this);
                var host = new SaveWindow();
                app.MainWindow = host;
                host.ConfigureWorkbench();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(33));
                MacPointer.RequireMacInput();
                using var proc = Process.Start(new ProcessStartInfo(peer) {
                    WorkingDirectory = root, UseShellExecute = false, ArgumentList = { name }
                }) ?? throw new IOException("No AppKit peer");
                try { await host.TestMacFocus(app, proc, root, name, timeout.Token); }
                finally { File.WriteAllText(Path.Combine(root,"return"),"done"); }
                await proc.WaitForExitAsync(timeout.Token);
                if (proc.ExitCode != 0 || app.Windows.Any(w => w.IsVisible)) throw new IOException("Incomplete cleanup");
                File.AppendAllText(Path.Combine(root,"checks.txt"),"PASS\n");
                app.Shutdown(0);
            }
            catch (Exception error)
            {
                File.WriteAllText(Path.Combine(root,"error.txt"),error.ToString());
                Console.Error.WriteLine(error);
                app.Shutdown(1);
            }
        });
        base.OnFrameworkInitializationCompleted();
    }
}

public partial class SaveWindow
{
    // Same fixture hooks as TrayDeliveryCase. With no active test fail closed.
    private static Func<PixelRect,CancellationToken,Task<SKBitmap?>> testCaptureSource =
        (_,_) => throw new IOException("Unscheduled frame request");
    private Func<byte[],Task>? testCaptureOutput;

    private readonly record struct MacPeer(int Number, int Front, int Lost, int Down, int Up,
        int Wheel, int F6, int Esc, int Enter, int F1, PixelRect Safe)
    {
        internal string Counts => $"front={Front} lost={Lost} clicks={Down}/{Up} wheel={Wheel} F6={F6} Esc={Esc} Enter={Enter} F1={F1}";
    }

    internal async Task TestMacFocus(IClassicDesktopStyleApplicationLifetime app, Process peer,
        string root, string name, CancellationToken stop)
    {
        bool full = name != "maximized", leave = name == "fullscreen-exit", left = false;
        if (!workbench || canReactivate || IsVisible || capturing || source != null || tray != null ||
            registered.Count != 0 || Directory.EnumerateFileSystemEntries(Portable.Data).Any() ||
            MacPointer.ActiveDisplays() is not [var screen] || screen.Position != default ||
            screen.Width > 8192 || screen.Height > 8192)
            throw new IOException("Fresh workbench and a single supported screen required");
        new CaptureGuideSettings(CaptureDetectElements:false).Store(Portable.Data);
        var stateFile = Path.Combine(root,"state");
        void Note(string text)
        {
            Console.WriteLine($"::notice title=Mac F01-36 {name}::{text}");
            File.AppendAllText(Path.Combine(root,"checks.txt"), text + "\n");
        }
        MacPeer State()
        {
            if (peer.HasExited) throw new IOException($"AppKit source exited {peer.ExitCode}");
            if (File.ReadAllText(stateFile).Split(' ').Select(int.Parse).ToArray() is not
                [var id,var front,var lost,var down,var up,var wheel,var f6,var esc,var enter,var f1,var x,var y,var r,var b])
                throw new IOException("Incomplete AppKit state");
            return new(id,front,lost,down,up,wheel,f6,esc,enter,f1,new PixelRect(x,y,r-x,b-y));
        }
        async Task Wait(Func<bool> ready,string stage)
        {
            var timer = Stopwatch.StartNew();
            while (!ready())
            {
                if (peer.HasExited) throw new IOException($"AppKit source exited {peer.ExitCode} at {stage}");
                if (timer.Elapsed.TotalSeconds > 5) throw new IOException("Timeout at " + stage);
                await Task.Delay(35,stop);
            }
        }
        Window? Selector() => app.Windows.SingleOrDefault(w => w.IsVisible && w.Title == "选择截图区域");
        await Wait(() => File.Exists(stateFile),"AppKit startup");
        await Task.Delay(250,stop);
        var baseline = State();
        var safe = baseline.Safe;
        if (baseline != new MacPeer(baseline.Number,1,0,0,0,0,0,0,0,0,safe) ||
            baseline.Number <= 0 || !screen.Contains(safe) || safe.Width < 800 || safe.Height < 460)
            throw new IOException("Unstable source or insufficient content area");
        var box = new PixelRect(safe.X + 104,safe.Y + 60,520,240);
        var center = new PixelPoint(box.X + 260,box.Y + 120);
        Window? pickerWindow = null;
        int f1 = 0, direct = 0, frames = 0, copies = 0, round = 0;
        int down = 0, up = 0, wheel = 0, f6 = 0, esc = 0, enter = 0;
        string stage = "calibration";
        void Guard(PixelPoint point)
        {
            stop.ThrowIfCancellationRequested();
            var state = State();
            bool sourceFront = full || pickerWindow == null;
            if (state.Number != baseline.Number || state.Safe != safe || !safe.Contains(point) ||
                state.Front != (sourceFront ? 1 : 0) || full && state.Lost != 0 ||
                Selector() != pickerWindow || !MacPointer.SafeMacTarget(peer.Id,baseline.Number,full,pickerWindow,point,left))
                throw new IOException($"Unsafe input target at {stage}, stopped before posting");
        }
        void Key(ushort code) => MacPointer.MacFocusKey(code,() => Guard(center));
        async Task WheelAndF6()
        {
            MacPointer.MacFocusMouse(5,center,() => Guard(center));
            await Task.Delay(125,stop);
            MacPointer.MacFocusWheel(center,() => Guard(center));
            await Task.Delay(140,stop);
            Key(97);
            await Task.Delay(220,stop);
        }
        async Task Drag(PixelPoint start,PixelPoint end)
        {
            void Mouse(uint type,PixelPoint point) => MacPointer.MacFocusMouse(type,point,() => Guard(point));
            Mouse(5,start);
            await Task.Delay(130,stop);
            Mouse(1,start);
            try
            {
                await Task.Delay(90,stop);
                if (end != start)
                {
                    Mouse(6,center);
                    await Task.Delay(90,stop);
                    Mouse(6,end);
                    await Task.Delay(100,stop);
                }
            }
            finally { Mouse(2,end); }
            await Task.Delay(220,stop);
        }
        var before = MacPointer.FocusGeneration();
        try
        {
            await Drag(center,center);
            await WheelAndF6();
            baseline = baseline with { Down=1, Up=1, Wheel=1, F6=1 };
            await Wait(() => State() == baseline,"independent click, wheel, F6");
            Note($"CGEvent calibration received by independent AppKit source, screen={screen} safe={safe} {baseline.Counts}");
            if (full)
            {
                foreach (var (code,label) in new[] { (53,"esc"), (36,"enter") })
                {
                    stage = "foreground " + label + " control";
                    await Task.Delay(130,stop);
                    Key((ushort)code);
                    string marker = Path.Combine(root,label+"-calibration");
                    await Wait(() => File.Exists(marker),stage);
                    string receiver = File.ReadAllText(marker);
                    Note($"independent {label} recipient={receiver} {MacPointer.CommandFlags}, control unregistered");
                    if (receiver != "Carbon" || State() != baseline)
                        throw new IOException($"Independent unmodified {label} control failed, {MacPointer.CommandFlags}");
                }
            }
            stage = "foreground F1 control";
            Key(122);
            var recipient = Path.Combine(root,"f1-calibration");
            await Wait(() => File.Exists(recipient),"foreground Carbon control or raw F1");
            string control = File.ReadAllText(recipient);
            if (control == "window") baseline = baseline with { F1=1 };
            if (control is not ("Carbon" or "window") || State() != baseline)
                throw new IOException("Inconsistent F1 calibration");
            Note($"independent foreground F1 recipient={control}, native flags=0x{MacPointer.F1Flags:X}, control unregistered");
            testCaptureSource = (area,token) =>
            {
                token.ThrowIfCancellationRequested();
                Guard(center);
                if (++frames != round || area != screen) throw new IOException("Unexpected frame request");
                var frame = new SKBitmap(area.Width,area.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
                frame.Erase(SKColors.Teal);
                return Task.FromResult<SKBitmap?>(frame);
            };
            testCaptureOutput = async png =>
            {
                using var image = SKBitmap.Decode(png);
                if (++copies != 1 || !full || round != 2 || image is not { Width:520, Height:240 } ||
                    image.GetPixel(260,120) != SKColors.Teal) throw new IOException("Unexpected clipboard output");
                await PinWindow.PublishBitmap(this,png);
            };
            using var shortcut = GlobalShortcut.Register(this, () =>
            {
                if (++f1 + direct == round && !capturing && !peer.HasExited &&
                    MacPointer.SafeMacTarget(peer.Id,baseline.Number,full,null,center))
                    ActivateDesktop(DesktopAction.Capture);
            });
            await Task.Delay(450,stop);
            for (round = 1; round <= 2; round++)
            {
                stage = "F1";
                Key(122);
                await Wait(() => f1 + direct == round || State().F1 > baseline.F1,"FlyPin Carbon or independent raw F1");
                if (State().F1 > baseline.F1)
                {
                    // A raw F1 arriving at the verified source is a failure.
                    // Still measure picker focus separately, never certify F1.
                    await Task.Delay(950,stop);
                    Guard(center);
                    var raw = baseline with { F1=baseline.F1+1 };
                    if (State() != raw || f1 + direct != round - 1 || frames != round - 1 ||
                        capturing || app.Windows.Any(w => w.IsVisible) || MacPointer.FocusGeneration() != before)
                        throw new IOException("Unexpected or late F1 event, refused direct activation");
                    baseline = raw;
                    direct++;
                    Note($"round={round} F1 FAILED raw source delivery, FlyPin callback absent, direct ActivateDesktop for focus only");
                    ActivateDesktop(DesktopAction.Capture);
                }
                await Wait(() => f1 + direct == round && frames == round && Selector() is { } window &&
                    window.GetVisualDescendants().OfType<RegionPicker>().Any(p => p.Bounds.Width >= 900),
                    "synthetic frame and picker");
                pickerWindow = Selector()!;
                var picker = pickerWindow.GetVisualDescendants().OfType<RegionPicker>().Single();
                down = up = wheel = f6 = esc = enter = 0;
                pickerWindow.AddHandler(PointerPressedEvent,(_, _) => down++,RoutingStrategies.Tunnel,true);
                pickerWindow.AddHandler(PointerReleasedEvent,(_, _) => up++,RoutingStrategies.Tunnel,true);
                pickerWindow.AddHandler(PointerWheelChangedEvent,(_, e) => { if (e.Delta.Y != 0) wheel++; },
                    RoutingStrategies.Tunnel,true);
                pickerWindow.AddHandler(KeyDownEvent,(_, e) =>
                {
                    if (e.Key == Avalonia.Input.Key.F6) f6++;
                    if (e.Key == Avalonia.Input.Key.Escape) esc++;
                    if (e.Key == Avalonia.Input.Key.Enter) enter++;
                },RoutingStrategies.Tunnel,true);
                await Task.Delay(320,stop);
                stage = "picker opening";
                bool returned = false;
                if (full)
                {
                    var tracked = pickerWindow;
                    bool held = MacPointer.PickerInputWindow(tracked,true) != 0;
                    Note($"round={round} nonactivating NSPanel holds actual picker view={held} " +
                        MacPointer.PickerHierarchy(tracked));
                    if (!held) throw new IOException("Missing nonactivating picker panel");
                    tracked.Closing += (_,e) =>
                    {
                        if (!e.Cancel) returned = MacPointer.PickerViewReturned(tracked);
                    };
                }
                if (picker.MacPassive != full || pickerWindow.ShowActivated == full)
                    throw new IOException("Unexpected picker activation policy");
                if (!full)
                    await Wait(() => pickerWindow.IsActive && State().Front == 0 &&
                        MacPointer.SafeMacTarget(peer.Id,baseline.Number,false,pickerWindow,center),
                        "active picker and AppKit key window");
                Guard(center);
                stage = "drag";
                await Drag(box.Position,new PixelPoint(box.Right,box.Bottom));
                pickerWindow.UpdateLayout();
                if (down != 1 || up != 1 || !picker.MacRetained(box,full))
                    throw new IOException("Drag did not retain exact selection and toolbar");
                if (leave)
                {
                    stage = "source leaves fullscreen with retained selection";
                    Guard(center);
                    if (direct != 0 || f1 != 1 || frames != 1 || State() != baseline)
                        throw new IOException("Expected one real F1 and undisturbed source before resizing");
                    File.WriteAllText(Path.Combine(root,"leave-fullscreen"),"resize");
                    await Wait(() => File.Exists(Path.Combine(root,"left-fullscreen")) &&
                        !picker.MacPassive && pickerWindow.ShowActivated && picker.MacRetained(box,false) &&
                        State() == baseline && MacPointer.SafeMacTarget(peer.Id,baseline.Number,true,pickerWindow,center,true),
                        "return to original nonactivated picker after source resize");
                    left = true;
                    Guard(center);
                    Note($"real F1, retained drag={box}, same source now windowed, original picker restored " +
                        $"without activation, source {State().Counts}");
                }
                stage = "picker wheel and F6";
                MacPointer.BeginPickerF6(pickerWindow,full && !left);
                int nativeDown, nativeUp, wrong;
                try { await WheelAndF6(); }
                finally { MacPointer.endPickerF6(out nativeDown,out nativeUp,out wrong); }
                Guard(center);
                var expected = full ? baseline with { F6=baseline.F6+1 } :
                    baseline with { Front=0, Lost=baseline.Lost+1 };
                Note($"round={round} F1={f1} direct={direct} frame={frames} passive={picker.MacPassive} drag={box} toolbar visible, " +
                    $"picker wheel={wheel} AppKit F6={nativeDown}/{nativeUp} wrong={wrong} " +
                    $"Avalonia F6={f6} active={pickerWindow.IsActive}, source {State().Counts}");
                // F01-36 measures the actual keyboard owner. A framework can
                // consume F6 before routing KeyDown to the window.
                if (State() != expected || wheel != 1 || nativeDown != (full ? 0 : 1) || nativeUp != nativeDown ||
                    wrong != 0 || f6 > nativeDown || !picker.MacRetained(box,full && !left) || MacPointer.FocusGeneration() != before)
                    throw new IOException("Unexpected wheel or F6 owner");
                if (left)
                {
                    stage = "released commands with picker still visible";
                    Key(53);
                    expected = expected with { Esc=expected.Esc+1 };
                    await Wait(() => State() == expected,"windowed source receives Esc");
                    Key(36);
                    expected = expected with { Enter=expected.Enter+1 };
                    await Wait(() => State() == expected,"windowed source receives Enter");
                    Guard(center);
                    if (!capturing || !picker.MacRetained(box,false) || copies != 0 || esc != 0 || enter != 0 ||
                        MacPointer.FocusGeneration() != before) throw new IOException("Resized picker consumed a source command");
                    Note($"original picker still visible, no clipboard change, source received F6, Esc and Enter, {expected.Counts}");
                    pickerWindow.Close();
                    await Wait(() => !capturing && !pickerWindow.IsVisible,"closing restored picker");
                    if (!returned || State() != expected || copies != 0 || MacPointer.FocusGeneration() != before)
                        throw new IOException("Restored picker cleanup changed the source or clipboard");
                    return;
                }
                bool copy = full && round == 2;
                stage = copy ? "Enter" : "Esc";
                Key(copy ? (ushort)36 : (ushort)53);
                await Wait(() => !capturing && !pickerWindow.IsVisible && !app.Windows.Any(w => w.IsVisible),
                    stage + " closing picker");
                if (full && !returned) throw new IOException("Picker view did not return to its original window");
                pickerWindow = null;
                if (esc != (copy ? 0 : 1) || enter != (copy ? 1 : 0) || f1 + direct != round || frames != round ||
                    copies != (copy ? 1 : 0) || (MacPointer.FocusGeneration() != before) != copy)
                    throw new IOException("Picker command delivery or clipboard mismatch");
                before = MacPointer.FocusGeneration();
                stage += " restoring source";
                baseline = expected with { Front=1 };
                await Wait(() => State() == baseline,"return to original key window");
                await WheelAndF6();
                baseline = baseline with { Wheel=baseline.Wheel+1, F6=baseline.F6+1 };
                if (full)
                {
                    Key(53);
                    await Task.Delay(110,stop);
                    Key(36);
                    baseline = baseline with { Esc=baseline.Esc+1, Enter=baseline.Enter+1 };
                }
                await Wait(() => State() == baseline,"released input to source");
                Guard(center);
                if (capturing || MacPointer.FocusGeneration() != before) throw new IOException("Unexpected follow-up action");
                Note($"round={round} {(copy ? "Enter 520x240 PNG" : "Esc unchanged clipboard")}, " +
                    (full ? "NSPanel view returned, " : "") + $"source {baseline.Counts}");
            }
            if (direct != 0)
                throw new IOException($"PARTIAL focus only, F1 reached source in {direct} round(s), foreground control={control}");
        }
        finally
        {
            if (full) Note($"temporary commands {MacPointer.PickerCommandsLog()} {MacPointer.CommandFlags}");
            string owner = peer.HasExited ? "exited" : State().Counts + " " + MacPointer.MacFocusOwner(peer.Id);
            Note($"round={Math.Min(round,2)} stage={stage} source {owner}, F1={f1} direct={direct} frames={frames} copies={copies} " +
                $"picker active={pickerWindow?.IsActive} down/up={down}/{up} wheel={wheel} F6={f6} Esc={esc} Enter={enter}");
            pendingSelection?.Cancel();
            Selector()?.Close();
        }
    }
}

internal sealed partial class RegionPicker
{
    internal bool MacPassive => passive;
    internal bool MacRetained(PixelRect area,bool full) =>
        recalled == area && passive == full && Child is { IsVisible:true } && toolButtons.ContainsKey(RegionAction.Copy);
}

internal static partial class MacPointer
{
    [DllImport(Obj, EntryPoint="objc_msgSend")]
    private static extern byte CanKey(nint instance,nint selector);
    private static readonly List<string> panelSteps = [];
    static partial void ObservePickerPanel(string step) => panelSteps.Add(step);
    internal static string PickerCommandsLog() => string.Join("/", panelSteps.Where(step => step.Contains('(')));
    internal static string PickerHierarchy(Window picker)
    {
        var steps = "steps=" + string.Join("/",panelSteps);
        if (picker.TryGetPlatformHandle() is not IMacOSTopLevelPlatformHandle handle)
            return steps + " no Mac platform handle";
        string Type(nint item) => item == 0 ? "-" : Marshal.PtrToStringUTF8(
            Send(Send(item,sel_registerName("className")),sel_registerName("UTF8String"))) ?? "?";
        var view = handle.NSView;
        var original = handle.NSWindow;
        var actual = Send(view,sel_registerName("window"));
        var parent = Send(view,sel_registerName("superview"));
        var content = Send(actual,sel_registerName("contentView"));
        var app = Send(objc_getClass("NSApplication"),sel_registerName("sharedApplication"));
        return $"{steps} view={Type(view)} parent={Type(parent)} content={Type(content)} direct={parent==content} " +
            $"window={Type(actual)} original={Type(original)} same={actual==original} " +
            $"visible={CanKey(actual,sel_registerName("isVisible"))}/{CanKey(original,sel_registerName("isVisible"))} " +
            $"needsKey={CanKey(view,sel_registerName("needsPanelToBecomeKey"))} " +
            $"canKey={CanKey(actual,sel_registerName("canBecomeKeyWindow"))} canMain={CanKey(actual,sel_registerName("canBecomeMainWindow"))} " +
            $"key={CanKey(actual,sel_registerName("isKeyWindow"))} mask={Send(actual,sel_registerName("styleMask"))} " +
            $"own={WithObject(app,sel_registerName("windowWithWindowNumber:"),Send(actual,sel_registerName("windowNumber"))) == actual}";
    }
    internal static nint PickerInputWindow(Window picker,bool full)
    {
        if (!full) return NativeWindow(picker);
        if (picker.TryGetPlatformHandle() is not IMacOSTopLevelPlatformHandle handle) return 0;
        var view = handle.NSView;
        var original = handle.NSWindow;
        var actual = Send(view,sel_registerName("window"));
        var content = Send(actual,sel_registerName("contentView"));
        // Accept only this exact Avalonia view in this application's visible,
        // passive panel. A separate covering window cannot satisfy the guard.
        if (actual == 0 || original == 0 || original == actual || content == 0 ||
            Send(view,sel_registerName("superview")) != content ||
            Responds(actual,sel_registerName("isKindOfClass:"),objc_getClass("NSPanel")) == 0 ||
            (Send(actual,sel_registerName("styleMask")) & (1 << 7)) == 0 ||
            CanKey(actual,sel_registerName("isVisible")) == 0 || CanKey(original,sel_registerName("isVisible")) != 0 ||
            CanKey(actual,sel_registerName("canBecomeKeyWindow")) != 0 || CanKey(actual,sel_registerName("canBecomeMainWindow")) != 0 ||
            CanKey(actual,sel_registerName("isKeyWindow")) != 0 || CanKey(actual,sel_registerName("becomesKeyOnlyIfNeeded")) == 0)
            return 0;
        var app = Send(objc_getClass("NSApplication"),sel_registerName("sharedApplication"));
        return WithObject(app,sel_registerName("windowWithWindowNumber:"),Send(actual,sel_registerName("windowNumber"))) == actual
            ? actual : 0;
    }
    internal static bool PickerViewReturned(Window picker) =>
        picker.TryGetPlatformHandle() is IMacOSTopLevelPlatformHandle handle && handle.NSWindow != 0 &&
        Send(handle.NSView,sel_registerName("window")) == handle.NSWindow &&
        Responds(handle.NSView,sel_registerName("isDescendantOf:"),Send(handle.NSWindow,sel_registerName("contentView"))) != 0;

    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    [DllImport("libMacPickerInput.dylib")] private static extern int beginPickerF6(nint window);
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    [DllImport("libMacPickerInput.dylib")] internal static extern void endPickerF6(out int down,out int up,out int wrong);
    internal static void BeginPickerF6(Window picker,bool full)
    {
        if (beginPickerF6(PickerInputWindow(picker,full)) != 1) throw new IOException("Cannot observe local picker F6 delivery");
    }

    [DllImport(CG)] private static extern nint CGEventCreateKeyboardEvent(nint source, ushort key, byte down);
    [DllImport(CG)] private static extern nint CGEventCreateMouseEvent(nint source, uint type, Pair point, uint button);
    [DllImport(CG)] private static extern void CGEventSetIntegerValueField(nint evt, uint field, long value);
    [DllImport(CG)] private static extern ulong CGEventGetFlags(nint evt);
    [DllImport(CG)] private static extern uint CGEventGetType(nint evt);
    [DllImport(CG)] private static extern void CGEventPost(uint tap, nint evt);

    internal static void RequireMacInput()
    {
        int screen = CGPreflightScreenCaptureAccess(), post = CGPreflightPostEventAccess();
        bool access = CanReadControls();
        if (screen == 0 || post == 0 || !access)
            throw new IOException($"Blocked by preflight screen={screen} post={post} accessibility={access}");
    }

    internal static nint FocusGeneration() => Send(Send(objc_getClass("NSPasteboard"),
        sel_registerName("generalPasteboard")),sel_registerName("changeCount"));

    internal static string MacFocusOwner(int source)
    {
        int pid = GetInteger(Send(Send(objc_getClass("NSWorkspace"),sel_registerName("sharedWorkspace")),
            sel_registerName("frontmostApplication")),sel_registerName("processIdentifier"));
        return pid <= 0 ? "none" : pid == source ? "source" : pid == Environment.ProcessId ? "picker-app" : "other";
    }

    internal static bool SafeMacTarget(int source,int number,bool full,Window? picker,PixelPoint point,bool left=false,
        bool nested=false)
    {
        RequireMacInput();
        bool sourceFront = picker == null || full;
        if (source <= 0 || number <= 0 || !VisibleWindows().TryGetValue((uint)number,out var owner) ||
            owner.Pid != source || ActiveDisplays() is not [var area] || !area.Contains(point) ||
            MacFocusOwner(source) != (sourceFront ? "source" : "picker-app")) return false;
        var app = Send(objc_getClass("NSApplication"),sel_registerName("sharedApplication"));
        var window = picker == null ? 0 : PickerInputWindow(picker,full && !left);
        if (left && (!full || picker == null || window == 0 || !PickerViewReturned(picker) ||
            picker.IsActive || CanKey(window,sel_registerName("isVisible")) == 0 ||
            CanKey(window,sel_registerName("isKeyWindow")) != 0 || CanKey(window,sel_registerName("canBecomeKeyWindow")) == 0))
            return false;
        // A mouse press can set Avalonia IsActive on a passive window. The
        // source confirms NSApp.isActive and keyWindow on each state update.
        // Retain the independent NSWorkspace, window owner and hit tests here.
        if (nested && (picker == null || full || left)) return false;
        if (Send(app,sel_registerName("modalWindow")) != 0 || picker != null &&
            (!picker.IsVisible || window == 0 || picker.Title != (nested ? "选择截图区域 · 第 1 层" : "选择截图区域")))
            return false;
        if (sourceFront)
        {
            FullscreenSource? expected = full && !left ? new FullscreenSource(source,number) : null;
            if (FullscreenTarget() != expected) return false;
        }
        else if (picker?.IsActive != true || Send(app,sel_registerName("keyWindow")) != window) return false;
        nint expectedWindow = picker == null ? number : Send(window,sel_registerName("windowNumber"));
        var target = AtPoint(objc_getClass("NSWindow"),
            sel_registerName("windowNumberAtPoint:belowWindowWithWindowNumber:"),
            new Pair { X = point.X, Y = area.Height - point.Y },0);
        return expectedWindow > 0 && target == expectedWindow;
    }

    internal static ulong F1Flags { get; private set; }
    internal static string CommandFlags { get; private set; } = "";

    private static void PostChecked(nint evt, Action guard, ushort key = 0)
    {
        if (evt == 0) throw new IOException("CGEvent creation failed");
        try
        {
            if (key == 0) CGEventSetFlags(evt,0);
            else
            {
                // Same unmodified CGEventCreateKeyboardEvent as ShortcutChecks.TestKey.
                var flags = CGEventGetFlags(evt);
                if ((flags & 0x1F0000) != 0) throw new IOException("Unexpected keyboard modifiers");
                if (key == 122) F1Flags = flags;
                if (key is 53 or 36)
                {
                    // A preceding function key can leave secondaryFn on a new
                    // CGEvent. The temporary bindings are plain Esc and Return.
                    const ulong secondaryFn = 1UL << 23;
                    CGEventSetFlags(evt,flags & ~secondaryFn);
                    var sent = CGEventGetFlags(evt);
                    if (sent != (flags & ~secondaryFn)) throw new IOException("Unexpected command modifiers");
                    if (CGEventGetType(evt) == 10) CommandFlags = $"key={key} raw=0x{flags:X} posted=0x{sent:X}";
                }
            }
            guard();
            CGEventPost(0,evt);
        }
        finally { CFRelease(evt); }
    }

    internal static void MacFocusKey(ushort code,Action guard)
    {
        if (code is not (122 or 97 or 53 or 36)) throw new IOException("Unsupported key");
        PostChecked(CGEventCreateKeyboardEvent(0,code,1),guard,code);
        PostChecked(CGEventCreateKeyboardEvent(0,code,0),guard,code);
    }

    internal static void MacFocusMouse(uint type,PixelPoint point,Action guard)
    {
        if (type is not (5 or 1 or 6 or 2)) throw new IOException("Unsupported mouse action");
        var evt = CGEventCreateMouseEvent(0,type,new Pair { X=point.X,Y=point.Y },0);
        if (evt != 0 && type != 5) CGEventSetIntegerValueField(evt,1,1);
        PostChecked(evt,guard);
    }

    internal static void MacFocusWheel(PixelPoint point,Action guard)
    {
        var sample = CGEventCreate(0);
        if (sample == 0) throw new IOException("Cannot determine wheel target");
        var actual = CGEventGetLocation(sample);
        CFRelease(sample);
        if (actual.X != point.X || actual.Y != point.Y) throw new IOException("Pointer did not reach test window");
        var evt = CGEventCreateScrollWheelEvent2(0,1,1,-1,0,0);
        if (evt != 0) CGEventSetLocation(evt,actual);
        PostChecked(evt,guard);
    }
}
