using Avalonia;
using Avalonia.Controls;
using Tmds.DBus.Protocol;

namespace FlyPin.Desktop;

// A single drawing surface keeps the native pointer grab through output
// boundaries. Shell independently checks the same layout and stage scale.
internal sealed class GnomeDesktopPicker(PortalPinOrigin grant,PixelSize size,PixelRect[] areas)
{
    internal PixelRect[] Areas => areas;
    private readonly string id=Guid.NewGuid().ToString("N");

    internal static async Task<GnomeDesktopPicker?> Prepare(Window host,PortalPinOrigin grant,CancellationToken token)
    {
        var size=new PixelSize(grant.Outputs.Max(s=>s.Right),grant.Outputs.Max(s=>s.Bottom));
        if (size.Width<=0 || size.Height<=0) return null;
        double scale=(double)grant.Frame.Width/size.Width;
        if (scale is not (1 or 1.25 or 1.5 or 1.75 or 2) ||
            !grant.Matches(PortalPinOrigin.Layout(host.Screens),scale)) return null;
        int Edge(int p)=>(int)Math.Round(p*scale);
        var areas=grant.Outputs.Select(r=>new PixelRect(Edge(r.X),Edge(r.Y),
            Edge(r.Right)-Edge(r.X),Edge(r.Bottom)-Edge(r.Y))).ToArray();
        var span=new GnomeDesktopPicker(grant,size,areas);
        if (!await span.Confirm("",token)) return null;
        WaylandProperties.SetAppId(host,"org.flypin.selector.i"+span.id);
        host.WindowState=WindowState.Normal;
        host.Width=host.MinWidth=size.Width;
        host.Height=host.MinHeight=size.Height;
        return span;
    }

    internal async Task<bool> Place(Window host,CancellationToken token)
    {
        bool Stable()=>grant.Outputs.SequenceEqual(PortalPinOrigin.Layout(host.Screens));
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(1600);
        for (int attempt=0;attempt<10;attempt++)
        {
            await Task.Delay(70,token);
            if (!host.IsVisible || !Stable() || limit.IsCancellationRequested) return false;
            if (!await Confirm(id,limit.Token)) continue;
            if (!host.IsVisible || !Stable()) return false;
            if (host.ClientSize!=new Size(size.Width,size.Height)) continue;
            void Changed(object? sender,EventArgs args)
            {
                if (host.IsVisible && !Stable()) host.Close();
            }
            var screens=host.Screens;
            screens.Changed+=Changed;
            host.Closed+=(_,_)=>screens.Changed-=Changed;
            return true;
        }
        token.ThrowIfCancellationRequested();
        return false;
    }

    internal void RestorePreview(Window host)
    {
        host.MinWidth=host.MinHeight=0;
        host.Width=host.Height=double.NaN;
        host.WindowState=WindowState.FullScreen;
    }

    private MessageBuffer Request(DBusConnection bus,string target)
    {
        using var writer=bus.GetMessageWriter();
        writer.WriteMethodCallHeader("org.gnome.Shell","/org/flypin/Scroll","org.flypin.Scroll","PlaceDesktop","siiiis");
        writer.WriteString(target);
        writer.WriteInt32(0);
        writer.WriteInt32(0);
        writer.WriteInt32(size.Width);
        writer.WriteInt32(size.Height);
        writer.WriteString(string.Join(";",grant.Outputs.Select(r=>$"{r.X},{r.Y},{r.Width},{r.Height}"))+
            $"|{grant.Frame.Width},{grant.Frame.Height}");
        return writer.CreateMessage();
    }

    private async Task<bool> Confirm(string target,CancellationToken token)
    {
        if (DBusAddress.Session is not { } address) return false;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(700);
        try
        {
            using var bus=new DBusConnection(address);
            await bus.ConnectAsync().AsTask().WaitAsync(limit.Token);
            return await bus.CallMethodAsync(Request(bus,target),static (reply,_)=>reply.GetBodyReader().ReadBool())
                .WaitAsync(limit.Token);
        }
        catch (Exception) when (target.Length!=0 || !token.IsCancellationRequested) { return false; }
    }
}
