using Avalonia;
using Avalonia.Controls;
using Tmds.DBus.Protocol;

namespace FlyPin.Desktop;

// A GNOME monitor grant includes logical coordinates. Foreign window grants,
// unknown layouts, fractional surfaces and duplicate outputs use the preview.
// Only two app-owned window IDs and the requested rectangle cross this bridge.
internal sealed class GnomeRecordingLayer
{
    internal PixelRect Area { get; }
    private readonly string id = Guid.NewGuid().ToString("N");
    private readonly PixelRect screen;
    private readonly int outputs;
    internal bool MultipleOutputs => outputs > 1;
    private readonly CancellationToken revoked;

    private GnomeRecordingLayer(PixelRect area, PixelRect screen, int outputs, CancellationToken revoked) =>
        (Area,this.screen,this.outputs,this.revoked) = (area,screen,outputs,revoked);

    internal static async Task<GnomeRecordingLayer?> TryCreate(SaveWindow owner,IRecordingCast? source,
        PixelSize frame,PixelRect crop)
    {
        if (source is not WindowCast { HideRecordingControls:true,Monitor:{ } monitor } ||
            !PinInput.IsGnomeWayland(owner) || !ScrollMask.Supported(owner,monitor.Logical) ||
            monitor.Match(owner.Screens.All.Select(s=>(s.Bounds,s.Scaling))) is not { } match ||
            match.Area!=monitor.Logical || frame!=match.Area.Size ||
            owner.Screens.All.FirstOrDefault(s=>s.Bounds==match.Area) is not { } output ||
            CastMonitor.Map(output.Bounds,frame,crop) is not { } mapped ||
            !output.WorkingArea.Contains(mapped) || mapped.Width<2 || mapped.Height<2 ||
            ScrollToolbar.Placement(output.WorkingArea,mapped,1,446,192)==null) return null;
        var layer = new GnomeRecordingLayer(mapped,output.Bounds,owner.Screens.All.Count,source.Revoked);
        return await layer.Call(false) ? layer : null;
    }

    internal void Identify(Window window,bool controller) =>
        WaylandProperties.SetAppId(window,(controller ? "org.flypin.controls.i" : "org.flypin.ink.i")+id);

    internal bool Matches(Window window) => !revoked.IsCancellationRequested &&
        window.Screens.All.Count==outputs && ScrollMask.Supported(window,screen) &&
        window.Screens.All.Any(output=>output.Bounds==screen && output.WorkingArea.Contains(Area));

    private MessageBuffer Request(DBusConnection connection,bool place,bool controlsOnly)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader("org.gnome.Shell","/org/flypin/Recording","org.flypin.Recording",
            !place ? "Available" : controlsOnly ? "PlaceControl" : outputs>1 ? "PlaceMonitor" : "Place",
            !place ? "" : outputs>1 ? "siiiiiiii" : "siiii");
        if (place)
        {
            writer.WriteString(id);
            if (outputs>1)
            {
                writer.WriteInt32(screen.X);
                writer.WriteInt32(screen.Y);
                writer.WriteInt32(screen.Width);
                writer.WriteInt32(screen.Height);
            }
            writer.WriteInt32(Area.X);
            writer.WriteInt32(Area.Y);
            writer.WriteInt32(Area.Width);
            writer.WriteInt32(Area.Height);
        }
        return writer.CreateMessage();
    }

    internal async Task PositionControls(Window bar)
    {
        // The first pause has no ink surface yet. Wait for Mutter to map the bar.
        if (outputs < 2) return;
        for (int attempt=0; attempt<5; attempt++)
        {
            await Task.Delay(65);
            if (!bar.IsVisible || !Matches(bar) || await Call(true,controlsOnly:true)) return;
        }
    }

    internal async Task<bool> Call(bool place,bool controlsOnly=false,int remainingMs=2000)
    {
        if (revoked.IsCancellationRequested || DBusAddress.Session is not { } address) return false;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(revoked);
            // On a secondary output Mutter can still be configuring the
            // remapped surface when Shell resolves our D-Bus sender PID.
            // Keep the sender alive through that round trip. Revocation
            // still cancels immediately, and availability probes stay short.
            timeout.CancelAfter(place && !controlsOnly && MultipleOutputs ? Math.Min(2000,remainingMs) : 700);
            using var bus = new DBusConnection(address);
            await bus.ConnectAsync().AsTask().WaitAsync(timeout.Token);
            return await bus.CallMethodAsync(Request(bus,place,controlsOnly),static (reply,_)=>reply.GetBodyReader().ReadBool())
                .WaitAsync(timeout.Token);
        }
        catch (Exception) { return false; } // Old, disabled or unresponsive extension.
    }
}

internal sealed partial class RecordingInkBoard
{
    private GnomeRecordingLayer? monitorLayer;
    private int mapping;
    private bool? mappedInput;
    private bool placementFailed;

    internal void BindMonitor(GnomeRecordingLayer layer)
    {
        monitorLayer = layer;
        layer.Identify(this,false);
        // GTK may get focus again when we change the input region. Mutter
        // can remap the surface, so reconfirm its actual frame on both edges.
        Closed += (_,_) => mapping++;
        var screens = Screens;
        screens.Changed += ScreenChanged;
        Closed += (_,_) => screens.Changed -= ScreenChanged;

        void ScreenChanged(object? sender, EventArgs e)
        {
            if (IsVisible && !layer.Matches(this)) PlacementUnavailable();
        }
    }

    private async void PlaceOnMonitor(Window controller, GnomeRecordingLayer layer)
    {
        int request = ++mapping;
        board.IsHitTestVisible = false;
        bool Current() => request==mapping && IsVisible && controller.IsVisible;
        // A successful move during the initial map can be overwritten by
        // Mutter's pending configure. Confirm once more before exposing ink.
        bool confirmMap = layer.MultipleOutputs && board.Opacity == 0;
        long deadline = Environment.TickCount64 + 4000;
        int failures = 0;
        while (failures < 5)
        {
            await Task.Delay(65);
            if (!Current()) return;
            int remaining = (int)(deadline - Environment.TickCount64);
            if (remaining <= 0 || !layer.Matches(this)) break;
            if (await layer.Call(true,remainingMs:remaining))
            {
                if (Current() && layer.Matches(this))
                {
                    if (confirmMap)
                    {
                        // Changing the input region can remap the surface.
                        // A successful move does not consume a retry.
                        try { if (drawing) SetOverlayInput(controller); }
                        catch (Exception) { PlacementUnavailable(); return; }
                        confirmMap = false;
                        continue;
                    }
                    board.Opacity = 1;
                    board.IsHitTestVisible = drawing;
                }
                else if (Current()) PlacementUnavailable();
                return;
            }
            failures++;
        }
        if (!Current()) return;
        PlacementUnavailable();
    }

    private void PlacementUnavailable()
    {
        mapping++;
        placementFailed=true;
        drawing=false;
        Hide();
        ReturnToDesktop?.Invoke();
        Error?.Invoke("无法定位原位标注，请用标注面板。");
    }
}
