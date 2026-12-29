using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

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

public partial class SaveWindow
{
    internal void ObserveSaveInput()
    {
        bool target = CurrentFolder == Environment.GetEnvironmentVariable("FLYPIN_INPUT_EXPORT");
        RegionPicker.InputLog($"save {OriginalWidth}x{OriginalHeight} isolated={target}");
        if (Owner is Window { Opacity: 0, ShowActivated: false, ShowInTaskbar: false,
            WindowDecorations: WindowDecorations.None, Width: 1, Height: 1 } owner)
            RegionPicker.InputLog($"transparent {owner.TryGetPlatformHandle()?.Handle}");
        Closed += (_, _) => RegionPicker.InputLog($"closed exported={exportedPath != null}");
    }
}
