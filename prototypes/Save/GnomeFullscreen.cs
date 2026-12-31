using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Tmds.DBus.Protocol;

namespace FlyPin.Desktop;

// Optional GNOME integration. The private connection lives for one window.
// The shell sends only panel state and two paired selector commands.
internal sealed class GnomeFullscreen : IDisposable
{
    private const string Bus = "org.gnome.Shell", Path = "/org/flypin/Fullscreen",
        Interface = "org.flypin.Fullscreen";
    private readonly DBusConnection bus;
    private readonly Window host;
    private IDisposable? subscription;
    private bool disposed, receivedState;
    private readonly Action<bool> changed;
    private readonly bool chat;
    internal bool Passive { get; private set; }

    private GnomeFullscreen(string address, Window window, bool chat, Action<bool> changed)
    {
        host = window;
        bus = new DBusConnection(address);
        this.changed = changed;
        this.chat = chat;
    }

    private MessageBuffer Begin()
    {
        using var writer = bus.GetMessageWriter();
        writer.WriteMethodCallHeader(Bus,Path,Interface,"Begin","b");
        writer.WriteBool(chat);
        return writer.CreateMessage();
    }

    internal static async Task<GnomeFullscreen?> TryOpen(Window host,bool chat,Action<bool> changed)
    {
        if (!PinInput.IsGnomeWayland(host) || host.Screens.All.Count!=1 ||
            DBusAddress.Session is not { } address) return null;
        GnomeFullscreen? layer = null;
        try
        {
            layer = new GnomeFullscreen(address,host,chat,changed);
            using var deadline = new CancellationTokenSource(850);
            await layer.bus.ConnectAsync().AsTask().WaitAsync(deadline.Token);
            var listener=layer;
            layer.subscription = await layer.bus.AddMatchAsync<uint>(new MatchRule {
                Type=MessageType.Signal, Sender=Bus, Path=Path, Interface=Interface, Member="Change"
            },static (m,_)=>m.GetBodyReader().ReadUInt32(),n=>{
                uint code=n.IsCompletion ? 0 : n.Value;
                Dispatcher.UIThread.Post(()=>listener.Receive(code));
            },false);
            bool active = await layer.bus.CallMethodAsync(layer.Begin(),
                static (m,_)=>m.GetBodyReader().ReadBool()).WaitAsync(deadline.Token);
            if (!chat && !active) { layer.Dispose(); return null; }
            host.Closed += layer.Closed;
            if (!chat) WaylandProperties.SetAppId(host,"org.flypin.selector");
            if (!layer.receivedState) layer.Passive=active;
            return layer;
        }
        catch (Exception) { layer?.Dispose(); return null; }
    }

    private void Receive(uint code)
    {
        if (disposed) return;
        if (code<=1)
        {
            receivedState=true;
            bool next=code==1;
            if (Passive==next) return;
            Passive=next;
            changed(next);
            return;
        }
        if (chat || !Passive || !host.IsVisible || code>5) return;
        var key=code<4 ? Key.Escape : Key.Enter;
        host.RaiseEvent(new KeyEventArgs {
            RoutedEvent=code%2==0 ? InputElement.KeyDownEvent : InputElement.KeyUpEvent,
            Key=key, PhysicalKey=key==Key.Escape ? PhysicalKey.Escape : PhysicalKey.Enter
        });
    }

    private void Closed(object? sender, EventArgs e) => Dispose();
    public void Dispose()
    {
        if (disposed) return;
        disposed=true;
        host.Closed-=Closed;
        subscription?.Dispose();
        bus.Dispose();
    }
}
