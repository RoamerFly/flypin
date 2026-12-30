using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace FlyPin.Desktop;

// Test build only. Observe routed events without handling them, focusing a
// window, supplying commands or changing any of the application's inputs.
internal sealed partial class RegionPicker
{
    static RegionPicker()
    {
        if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("FLYPIN_WAYLAND_OBSERVE") != "1")
            return;
        Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            var picker = window.Content as RegionPicker ??
                (window.Content as Grid)?.Children.OfType<RegionPicker>().FirstOrDefault();
            picker?.ObserveWayland(window);
        }, RoutingStrategies.Direct | RoutingStrategies.Bubble);
    }

    private void ObserveWayland(Window host)
    {
        void Log(string message) => File.AppendAllText(
            Path.Combine(AppContext.BaseDirectory, "wayland-input.txt"), message + "\n");
        var backend = host.PlatformImpl?.GetType().Assembly.GetName().Name;
        Log($"open {backend} passive={passive}");
        host.Activated += (_, _) => Log("active");
        host.Deactivated += (_, _) => Log("inactive");
        host.Closed += (_, _) => Log("closed");
        host.AddHandler(PointerPressedEvent, (_, _) => Log("press"), RoutingStrategies.Tunnel, true);
        host.AddHandler(PointerReleasedEvent, (_, _) => Log("release"), RoutingStrategies.Tunnel, true);
        host.AddHandler(PointerWheelChangedEvent, (_, e) => {
            if (e.Delta.Y != 0) Log($"wheel {Math.Sign(e.Delta.Y)}");
        }, RoutingStrategies.Tunnel, true);
        host.AddHandler(KeyDownEvent, (_, e) => Log($"key {e.Key}"), RoutingStrategies.Tunnel, true);
        host.AddHandler(KeyDownEvent, (_, e) => Log($"down {e.PhysicalKey}"), RoutingStrategies.Tunnel, true);
        host.AddHandler(KeyUpEvent, (_, e) => Log($"up {e.PhysicalKey}"), RoutingStrategies.Tunnel, true);
        PixelRect? reported = null;
        LayoutUpdated += (_, _) => {
            if (recalled is not { } box || reported == box || !CanChooseAction ||
                Child is not { IsVisible: true, Bounds.Width: > 0, Bounds.Height: > 0 }) return;
            reported = box;
            Log($"toolbar {box.X},{box.Y},{box.Width},{box.Height}");
        };
    }
}
