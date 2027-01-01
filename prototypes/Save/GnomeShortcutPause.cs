using Avalonia.Controls;
using Avalonia.Threading;
using Tmds.DBus.Protocol;

namespace FlyPin.Desktop;

// The optional GNOME extension reports external fullscreen state. It never
// handles the shortcuts. Only closing the portal session releases those keys.
internal sealed class GnomeShortcutPause(string address) : IDisposable
{
    private const string Shell="org.gnome.Shell", Path="/org/flypin/Fullscreen", Interface="org.flypin.Fullscreen";
    private readonly DBusConnection bus=new(address);
    private IDisposable? listener;
    private bool disposed;
    private uint? latest;
    internal bool Active => latest == 1;

    private MessageBuffer Watch()
    {
        using var writer=bus.GetMessageWriter();
        writer.WriteMethodCallHeader(Shell,Path,Interface,"WatchPause");
        return writer.CreateMessage();
    }

    internal static async Task<GnomeShortcutPause?> Open(Window host,Action<uint> changed)
    {
        if (!PinInput.IsGnomeWayland(host) || DBusAddress.Session is not { } address) return null;
        var watch=new GnomeShortcutPause(address);
        try
        {
            using var deadline=new CancellationTokenSource(1500);
            await watch.bus.ConnectAsync().AsTask().WaitAsync(deadline.Token);
            watch.listener=await watch.bus.AddMatchAsync<uint>(new MatchRule {
                Type=MessageType.Signal, Sender=Shell, Path=Path, Interface=Interface, Member="Pause"
            },static (m,_)=>m.GetBodyReader().ReadUInt32(),n=>{
                uint value=n.IsCompletion ? 2u : n.Value;
                Dispatcher.UIThread.Post(()=>{
                    if (watch.disposed) return;
                    watch.latest=value;
                    changed(value);
                });
            },false,ObserverFlags.EmitOnConnectionFailed | ObserverFlags.EmitOnOwnerChanged);
            bool initial=await watch.bus.CallMethodAsync(watch.Watch(),
                static (m,_)=>m.GetBodyReader().ReadBool()).WaitAsync(deadline.Token);
            watch.latest ??= initial ? 1u : 0u;
            if (watch.latest<=1 && !watch.disposed) return watch;
        }
        catch (Exception) { /* The extension is optional. */ }
        watch.Dispose();
        return null;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed=true;
        listener?.Dispose();
        bus.Dispose();
    }
}

public partial class SaveWindow
{
    private GnomeShortcutPause? gnomePause;
    private bool portalPaused;
    private bool CanPausePortal => gnomePause!=null;
    private bool ShouldPausePortal => gnomePause?.Active==true && PauseFullscreen.IsChecked==true;

    private async Task WatchPortalFullscreen()
    {
        var watch=await GnomeShortcutPause.Open(this, state=>{
            if (closed || gnomePause==null) return;
            if (state>1)
            {
                gnomePause.Dispose();
                gnomePause=null;
                PauseFullscreen.IsChecked=false;
                PortalKeysChanged?.Invoke();
            }
            ReconcilePortalPause();
        });
        if (watch==null) return;
        if (closed) { watch.Dispose(); return; }
        gnomePause=watch;
        bool pause=ReadSwitch("pause-fullscreen","全屏暂停");
        try
        {
            if (!File.Exists(Path.Combine(Portable.Data,"pause-fullscreen")))
                pause=HistorySettings.LegacyValue(Portable.Data,"PauseFullscreen")?.Trim() is "true" or "1";
        }
        catch (Exception e) { Report(e.Message); }
        PauseFullscreen.IsChecked=pause;
        PauseFullscreen.IsCheckedChanged+=(_,_)=>{
            if (!CanPausePortal || closed) return;
            WriteSwitch("pause-fullscreen",PauseFullscreen.IsChecked==true,"全屏暂停");
            PortalKeysChanged?.Invoke();
            ReconcilePortalPause();
        };
        PortalKeysChanged?.Invoke();
        ReconcilePortalPause();
    }

    private async void ReconcilePortalPause()
    {
        if (closed || PortalKeysBusy || portalPaused==ShouldPausePortal || !PortalKeysActive) return;
        changingPortalKeys=true;
        try
        {
            if (ShouldPausePortal)
                await ReleasePortalKeys("全屏时已暂停快捷键。",pause:true);
            else
                await RequestPortalKeys(this,grantedKeys);
        }
        finally
        {
            changingPortalKeys=false;
            if (!closed)
            {
                PortalKeysChanged?.Invoke();
                // A focus change can arrive while the portal is closing.
                if (portalPaused!=ShouldPausePortal && PortalKeysActive)
                    Dispatcher.UIThread.Post(ReconcilePortalPause);
            }
        }
    }
}
