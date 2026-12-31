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
        if (!PinInput.IsGnomeWayland(this) || Screens.All is not [var screen] || screen.Scaling!=1 ||
            !await ScrollMask.Available(token))
            throw new IOException("长图遮罩需要 FlyPin 的 GNOME 扩展和单屏 100% 缩放。可在设置 → 截图中关闭遮罩。");
        return true;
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

    private static MessageBuffer Request(DBusConnection bus,string method,ScrollMask? mask=null)
    {
        using var writer = bus.GetMessageWriter();
        writer.WriteMethodCallHeader("org.gnome.Shell","/org/flypin/Scroll","org.flypin.Scroll",
            method,mask==null ? "" : "siiii");
        if (mask!=null)
        {
            writer.WriteString(mask.id);
            writer.WriteInt32(mask.region.X);
            writer.WriteInt32(mask.region.Y);
            writer.WriteInt32(mask.region.Width);
            writer.WriteInt32(mask.region.Height);
        }
        return writer.CreateMessage();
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
        if (!bar.IsVisible || bar.Screens.All is not [var output] || output.Scaling!=1 || output.Bounds!=screen)
            throw new IOException(Failure);
        try
        {
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(1000);
            if (start) await bus.ConnectAsync().AsTask().WaitAsync(limit.Token);
            uint stamp=await bus.CallMethodAsync(start ? Request(bus,"Attach",this) : Request(bus,"Check"),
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
