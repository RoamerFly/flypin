using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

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
            if (Environment.GetEnvironmentVariable("FLYPIN_WAYLAND_RECORD") == "1")
                ObserveRecording(window,picker);
            if (picker == null && ObserveRelease)
                Log($"other-window {window.GetType().Name}");
            if (window is PinWindow pin && Environment.GetEnvironmentVariable("FLYPIN_WAYLAND_PIN_HINT")=="1")
                ObservePinHint(pin);
            picker?.ObserveWayland(window);
        }, RoutingStrategies.Direct | RoutingStrategies.Bubble);
    }

    private static void ObservePinHint(PinWindow pin)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            throw new IOException("Expected the private desktop application");
        var timer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(35) };
        string? last=null;
        pin.Deactivated+=(_,_)=>Log("pin deactivated");
        pin.Closed+=(_,_)=>{ timer.Stop(); Log("pin closed"); };
        pin.AddHandler(InputElement.KeyDownEvent,(_,e)=>Log($"pin key {e.Key} active={pin.IsActive}"),
            RoutingStrategies.Tunnel,true);
        timer.Tick+=(_,_)=>{
            bool hint=pin.GetVisualDescendants().OfType<TextBlock>().Any(t=>
                t.Text=="无法微调，请拖动贴图" && t.IsEffectivelyVisible && t.Bounds.Width>0 && t.Bounds.Height>0);
            bool save=desktop.Windows.OfType<SaveWindow>().Any(w=>w.IsVisible);
            var state=$"pin state active={pin.IsActive} visible={pin.IsVisible} save={save} hint={hint}";
            if (state!=last) Log(state);
            last=state;
        };
        timer.Start();
    }

    private static bool ObserveRelease =>
        Environment.GetEnvironmentVariable("FLYPIN_WAYLAND_RELEASE") == "1";

    private static void Log(string message) => File.AppendAllText(
        Path.Combine(AppContext.BaseDirectory, "wayland-input.txt"), message + "\n");

    private void ObserveWayland(Window host)
    {
        bool refresh = Environment.GetEnvironmentVariable("FLYPIN_WAYLAND_REFRESH") == "1";
        bool nested = Environment.GetEnvironmentVariable("FLYPIN_WAYLAND_NESTED") == "1";
        if (nested)
        {
            Log($"nested cursor={guides.NestedCaptureCursor}");
            PointerExited += (_,_) => Log("pointer left picker");
            host.PropertyChanged += (_,e) => {
                if (e.Property == Window.TitleProperty) Log($"title {host.Title}");
            };
            host.AddHandler(PointerMovedEvent, (_,e) => {
                var at=e.GetPosition(this);
                if (Child is { IsPointerOver:true } bar && bar.Bounds.Contains(at))
                    Log($"hover {Math.Round(at.X)} {Math.Round(at.Y)} {bar.Cursor}");
            }, RoutingStrategies.Tunnel,true);
        }
        if (refresh)
            host.PropertyChanged += (_,e) => {
                if (e.Property == Window.WindowStateProperty || e.Property == TopLevel.ClientSizeProperty)
                    Log($"state {host.WindowState} {host.ClientSize}");
                if (e.Property == OpacityProperty)
                {
                    Log($"surface {host.ActualTransparencyLevel} {host.WindowState} {host.ClientSize}");
                    Log($"opacity {host.Opacity}");
                    if (refresh && host.Opacity==1 && layerWarning!=null) Log("warning "+layerWarning);
                }
            };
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
            if (refresh || nested)
                foreach (var kind in new[] { RegionAction.Arrow,nested ? RegionAction.Save : RegionAction.Refresh })
                    if (toolButtons.TryGetValue(kind,out var button) && button.IsEnabled &&
                        button.TranslatePoint(new Point(button.Bounds.Width/2,button.Bounds.Height/2),this) is { } point)
                        Log($"button {kind} {Math.Round(point.X)} {Math.Round(point.Y)}");
            if (ObserveRelease)
                Log($"profile release={toolbarOnRelease} text={toolbar.TextButtons} " +
                    $"first={toolbar.Items[0].Action} items={toolbar.Items.Length} " +
                    $"ask={toolButtons.ContainsKey(RegionAction.Ask)} " +
                    $"edit={toolButtons.ContainsKey(RegionAction.Edit)} save={toolButtons.ContainsKey(RegionAction.Save)}");
        };
    }
}
