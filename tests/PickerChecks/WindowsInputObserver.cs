using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using System.Runtime.InteropServices;

namespace FlyPin.Desktop;

// Test-only observer. The ordinary application entry point, input handlers,
// renderer, global shortcuts, capture and clipboard all remain in service.
internal sealed partial class RegionPicker
{
    static RegionPicker()
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("FLYPIN_INPUT_OBSERVE") != "1")
            return;
        Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            TopmostObservation.Attach(window);
            if (window.Title=="FlyPin 滚动截图" && Environment.GetEnvironmentVariable("FLYPIN_WATCH_LONG")=="1")
                ObserveLong(window);
            if (window is SaveWindow editor && editor.Title == "保存图片")
            {
                editor.ObserveSaveInput();
                return;
            }
            var picker = window.Content as RegionPicker ??
                (window.Content as Grid)?.Children.OfType<RegionPicker>().FirstOrDefault();
            if (picker == null) return;
            picker.ObserveInput(window);
        }, RoutingStrategies.Direct | RoutingStrategies.Bubble);
    }

    internal static void InputLog(string line) =>
        File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "input-events.txt"), line + "\n");

    private static void ObserveLong(Window bar)
    {
        string? previous=null;
        void Read(object? sender,EventArgs args)
        {
            if (!bar.IsVisible) return;
            var controls=bar.GetVisualDescendants().OfType<Control>().ToArray();
            if (controls.OfType<TextBlock>().FirstOrDefault(b=>b.Name=="dimensions") is not { Bounds.Width:>0 } size ||
                controls.OfType<Button>().FirstOrDefault(b=>b.Name=="copyLong") is not { Bounds.Width:>0 } copy) return;
            static PixelPoint Center(Control b)=>b.PointToScreen(new Point(b.Bounds.Width/2,b.Bounds.Height/2));
            var label=Center(size);
            var button=Center(copy);
            var state=$"long {size.Text?.Replace(" ","")} {label.X},{label.Y} {button.X},{button.Y} ready={copy.IsEffectivelyEnabled}";
            if (previous!=state) InputLog(previous=state);
        }
        bar.LayoutUpdated+=Read;
        bar.PositionChanged+=Read;
        bar.Closed+=(_,_)=>InputLog("long closed");
        Read(null,EventArgs.Empty);
    }

    private void ObserveInput(Window host)
    {
        string State() => $"anchor={anchor.HasValue} selected={recalled?.Width}x{recalled?.Height} " +
            $"enabled={CanChooseAction} bar={Child is { IsVisible: true, Bounds.Width: > 0, Bounds.Height: > 0 }}";
        bool ready = false;
        void Layout(object? sender, EventArgs e)
        {
            if (ready || !host.IsActive || Bounds.Width <= 0 || Bounds.Height <= 0) return;
            ready = true;
            InputLog($"ready passive={passive} toolbarOnRelease={toolbarOnRelease}");
        }
        host.Activated += Layout;
        LayoutUpdated += Layout;
        Layout(null, EventArgs.Empty);
        nint ObserveNative(nint hwnd, uint message, nint wParam, nint lParam, ref bool handled)
        {
            if (message is 0x201 or 0x202 or 0x203)
                InputLog($"mouse {message:X} point={lParam & 65535},{(lParam >> 16) & 65535} handled={handled}");
            return 0;
        }
        Win32Properties.AddWndProcHookCallback(host, ObserveNative);
        host.Closed += (_, _) => Win32Properties.RemoveWndProcHookCallback(host, ObserveNative);
        host.AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || anchor != null) return;
            var here = this.PointToScreen(e.GetPosition(this));
            if (here != lastHover)
            {
                lastHover = here;
                InputLog($"hover {here.X},{here.Y}");
            }
        }, RoutingStrategies.Tunnel, true);
        host.AddHandler(PointerPressedEvent, (_, _) =>
            InputLog("pressed " + State()), RoutingStrategies.Bubble, true);
        LayoutUpdated += (_, _) =>
        {
            if (recalled is not { } box || !CanChooseAction ||
                Child is not { IsVisible: true, Bounds.Width: > 0, Bounds.Height: > 0 }) return;
            if (reportedSelection == box) return;
            reportedSelection = box;
            InputLog($"toolbar {box.X},{box.Y},{box.Width},{box.Height}");
        };
        host.AddHandler(PointerPressedEvent, (_, _) => InputLog("down " + State()), RoutingStrategies.Tunnel, true);
        host.AddHandler(PointerReleasedEvent, (_, _) => InputLog("up " + State()), RoutingStrategies.Tunnel, true);
        PointerCaptureLost += (_, _) => InputLog("capture-lost " + State());
        host.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key is Key.LeftCtrl or Key.S or Key.C or Key.Enter)
                InputLog($"key {e.Key} mods={e.KeyModifiers} handled={e.Handled} " + State());
        }, RoutingStrategies.Tunnel, true);
        host.Deactivated += (_, _) => InputLog("deactivated " + State());
        host.Closing += (_, _) => InputLog("closing " + State());
    }

    private PixelRect? reportedSelection;
    private PixelPoint? lastHover;
}

// Read-only snapshots on the FlyPin UI thread. An active picker at Closing
// is a necessary condition for restoring focus, not proof of a restore call.
internal static class TopmostObservation
{
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint GetActiveWindow();
    [DllImport("user32.dll")] private static extern nint GetFocus();
    [DllImport("user32.dll")] private static extern nint GetShellWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);

    internal static void Attach(Window window)
    {
        if (!nint.TryParse(Environment.GetEnvironmentVariable("FLYPIN_TEST_TOPMOST"), out var source)
            || source == 0) return;
        var label = window.Title switch
        {
            "选择截图区域" => "picker",
            "自定义截图" => "delay",
            "FlyPin" => "notice",
            _ => null
        };
        var handle = window.TryGetPlatformHandle()?.Handle ?? 0;
        if (label == null || handle == 0) return;

        static uint ProcessOf(nint hwnd)
        {
            GetWindowThreadProcessId(hwnd, out var pid);
            return pid;
        }
        string Role(nint hwnd) => hwnd == 0 ? "none" : hwnd == handle ? "self" : hwnd == source ? "source" :
            ProcessOf(hwnd) == Environment.ProcessId ? "FlyPin" :
            ProcessOf(hwnd) == ProcessOf(GetShellWindow()) ? "Explorer" : "external";
        void Observe(string phase)
        {
            var foreground = GetForegroundWindow();
            var active = GetActiveWindow();
            var focus = GetFocus();
            string detail = phase == "opened"
                ? FormattableString.Invariant($" dpi={GetDpiForWindow(handle)} scale={window.RenderScaling:0.00}")
                : phase == "closing" ? $" ownsClose={foreground == handle && active == handle}" : "";
            RegionPicker.InputLog($"x72 {label} {phase} fg={Role(foreground)} active={Role(active)} focus={Role(focus)}{detail}");
        }
        Observe("opened");
        window.Closing += (_, e) => Observe(e.Cancel ? "cancelled" : "closing");
        window.Closed += (_, _) =>
        {
            Observe("closed");
            Avalonia.Threading.Dispatcher.UIThread.Post(() => Observe("posted"),
                Avalonia.Threading.DispatcherPriority.Background);
        };
    }
}

public partial class SaveWindow
{
    internal void ObserveSaveInput()
    {
        bool target = CurrentFolder == Environment.GetEnvironmentVariable("FLYPIN_INPUT_EXPORT");
        RegionPicker.InputLog($"save {OriginalWidth}x{OriginalHeight} isolated={target}");
        RegionPicker.InputLog($"save owner={Owner != null}");
        Closed += (_, _) => RegionPicker.InputLog($"closed exported={exportedPath != null}");
    }
}
