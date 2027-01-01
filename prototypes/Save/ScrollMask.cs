using Avalonia;
using Avalonia.Controls;
using SkiaSharp;
using Tmds.DBus.Protocol;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private async Task<bool> UseScrollMask(CancellationToken token)
    {
        if (!allowScrollMask || !DesktopCapture.UsesPortal) return false;
        if (!PinInput.IsGnomeWayland(this) || !ScrollMask.Supported(this) ||
            !await ScrollMask.Available(token))
            throw new IOException("长图遮罩需要 FlyPin 的 GNOME 扩展，共享屏需为 100% 缩放，各屏布局不能重叠。其他屏使用不同缩放时需第 19 版或更高的扩展。可在设置 → 截图中关闭遮罩。");
        return true;
    }

    private PixelRect SharedScrollArea(WindowCast? cast, PixelSize size)
    {
        if (cast is { HideRecordingControls:true, Monitor:{ } output } && ScrollMask.Supported(this,output.Logical) &&
            output.Match(Screens.All.Select(s => (s.Bounds,s.Scaling))) is { } screen &&
            screen.Area==output.Logical && screen.Area.Size==size)
            return screen.Area;
        throw new IOException("无法核实所共享显示器的位置、尺寸或缩放，请选择 100% 缩放的显示器。");
    }
}

// Only for an explicitly selected monitor. No window stream, application
// identity, screen pixels or PipeWire handle are sent to the extension.
internal sealed class ScrollMask : IDisposable
{
    private readonly string id = Guid.NewGuid().ToString("N");
    private readonly DBusConnection bus = new(DBusAddress.Session!);
    private readonly Window bar;
    private readonly PixelRect screen, region;
    private uint version;
    private bool closed;
    private const string Failure = "无法确认长图遮罩位置。请检查 GNOME 扩展与屏幕布局，并留出工具栏的位置。";

    internal ScrollMask(Window bar,PixelRect screen,PixelRect region)
    {
        this.bar=bar;
        this.screen=screen;
        this.region=region;
        WaylandProperties.SetAppId(bar,"org.flypin.scroll.i"+id);
    }

    internal static bool Supported(Window window,PixelRect? target=null)
    {
        // Before consent, look for an eligible output. After consent, only
        // the exact shared screen can satisfy the 1:1 mapping requirement.
        var screens=window.Screens.All;
        bool found=false;
        for (int i=0; i<screens.Count; i++)
        {
            double scale=screens[i].Scaling;
            if (!double.IsFinite(scale) || scale<=0) return false;
            if (scale==1 && (target==null || screens[i].Bounds==target.Value)) found=true;
            for (int j=0; j<i; j++)
                if (screens[i].Bounds.Intersects(screens[j].Bounds)) return false;
        }
        return found;
    }

    private static MessageBuffer Request(DBusConnection bus,string method,ScrollMask? mask=null)
    {
        using var writer = bus.GetMessageWriter();
        writer.WriteMethodCallHeader("org.gnome.Shell","/org/flypin/Scroll","org.flypin.Scroll",
            method,mask==null ? "" : method=="AttachMonitor" ? "siiiiiiii" : "siiii");
        if (mask!=null)
        {
            writer.WriteString(mask.id);
            if (method=="AttachMonitor")
            {
                writer.WriteInt32(mask.screen.X);
                writer.WriteInt32(mask.screen.Y);
                writer.WriteInt32(mask.screen.Width);
                writer.WriteInt32(mask.screen.Height);
            }
            writer.WriteInt32(mask.region.X);
            writer.WriteInt32(mask.region.Y);
            writer.WriteInt32(mask.region.Width);
            writer.WriteInt32(mask.region.Height);
        }
        return writer.CreateMessage();
    }

    private static MessageBuffer Placement(DBusConnection bus,string id,PixelRect output)
    {
        using var writer=bus.GetMessageWriter();
        writer.WriteMethodCallHeader("org.gnome.Shell","/org/flypin/Scroll","org.flypin.Scroll","PlaceSelector","siiii");
        writer.WriteString(id);
        writer.WriteInt32(output.X);
        writer.WriteInt32(output.Y);
        writer.WriteInt32(output.Width);
        writer.WriteInt32(output.Height);
        return writer.CreateMessage();
    }

    internal static async Task PlaceSelector(Window host,string id,PixelRect output,CancellationToken token)
    {
        const string failure="无法在共享显示器上打开选区，请检查屏幕布局及 FlyPin 的 GNOME 扩展版本（需要第 12 版或更高）。";
        try
        {
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(2200);
            using var connection=new DBusConnection(DBusAddress.Session!);
            await connection.ConnectAsync().AsTask().WaitAsync(limit.Token);
            while (host.IsVisible)
            {
                await Task.Delay(60,limit.Token);
                if (!Supported(host,output)) throw new IOException(failure);
                bool placed=await connection.CallMethodAsync(Placement(connection,id,output),
                    static (reply,_)=>reply.GetBodyReader().ReadBool()).WaitAsync(limit.Token);
                if (placed && host.ClientSize==new Size(output.Width,output.Height)) return;
            }
        }
        catch (Exception error) when (!token.IsCancellationRequested) { throw new IOException(failure,error); }
    }

    internal static async Task<bool> Available(CancellationToken token)
    {
        if (DBusAddress.Session is not { } address) return false;
        try
        {
            using var connection=new DBusConnection(address);
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(900);
            await connection.ConnectAsync().AsTask().WaitAsync(limit.Token);
            return await connection.CallMethodAsync(Request(connection,"Available"),
                static (reply,_)=>reply.GetBodyReader().ReadBool()).WaitAsync(limit.Token);
        }
        catch (Exception) when (!token.IsCancellationRequested) { return false; }
    }

    private async Task<uint> Check(CancellationToken token,bool start=false)
    {
        if (!bar.IsVisible || !Supported(bar,screen))
            throw new IOException(Failure);
        try
        {
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(1000);
            if (start) await bus.ConnectAsync().AsTask().WaitAsync(limit.Token);
            uint stamp=await bus.CallMethodAsync(start ? Request(bus,bar.Screens.All.Count==1 && screen.Position==default ? "Attach" : "AttachMonitor",this) : Request(bus,"Check"),
                static (reply,_)=>reply.GetBodyReader().ReadUInt32()).WaitAsync(limit.Token);
            return stamp!=0 ? stamp : throw new IOException(Failure);
        }
        catch (Exception e) when (!token.IsCancellationRequested) { throw new IOException(Failure,e); }
    }

    internal async Task Start(CancellationToken token)
    {
        await Check(token,start:true);
        await Task.Delay(240,token);
    }

    // A move, preview expansion or compositor resize can briefly cover
    // the capture. Discard any sample spanning that change and drain the
    // old pipe buffer before resuming, including after initial placement.
    internal async Task<SKBitmap?> Guard(Func<CancellationToken,Task<SKBitmap?>> read,CancellationToken token)
    {
        uint before=await Check(token);
        var frame=await read(token);
        try
        {
            var after=await Check(token);
            var discard=version!=before || before!=after;
            version=after;
            if (discard) return null;
            var result=frame;
            frame=null;
            return result;
        }
        finally { frame?.Dispose(); }
    }

    public void Dispose()
    {
        if (closed) return;
        closed=true;
        bus.Dispose();
    }
}
