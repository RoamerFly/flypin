using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;

namespace FlyPin.Desktop;

// AppKit clips a spanning NSWindow to its owning display in independent
// Spaces. The other windows paint slices of the same interactive surface.
// Only the original selector owns the image, tools and completion callback.
internal sealed class MacPickerScreens : IDisposable
{
    private static readonly Dictionary<Window,MacPickerScreens> sessions = new();
    private readonly Window host;
    private readonly List<Window> windows = [];
    private readonly DispatcherTimer repaint = new() { Interval=TimeSpan.FromMilliseconds(33) };

    private MacPickerScreens(Window host) => this.host=host;

    internal static MacPickerScreens Open(Window host,PixelRect desktop)
    {
        var group=new MacPickerScreens(host);
        try
        {
            sessions.Add(host,group);
            host.Closed+=group.End;
            var screens=MacPointer.ActiveDisplays();
            if (screens.Length<2 || DesktopCapture.Combined(screens)!=desktop)
                throw new IOException("屏幕布局已变化，请重新截图。");
            var owner=screens.OrderByDescending(s=>(long)s.Width*s.Height).First();
            foreach (var screen in screens)
                if (screen!=owner) group.Add(screen,desktop);
            group.repaint.Tick+=group.Paint;
            group.repaint.Start();
            return group;
        }
        catch
        {
            group.Dispose();
            if (host.IsVisible) host.Close();
            throw;
        }
    }

    private void Add(PixelRect screen,PixelRect desktop)
    {
        var offset=new Vector(screen.X-desktop.X,screen.Y-desktop.Y);
        var surface=new Border { Background=new VisualBrush((Visual)host.Content!) {
            SourceRect=new RelativeRect(offset.X,offset.Y,screen.Width,screen.Height,RelativeUnit.Absolute),
            Stretch=Stretch.Fill
        }};
        var peer=new Window {
            Title="跨屏取景", ShowInTaskbar=false, ShowActivated=false, Topmost=true,
            WindowDecorations=WindowDecorations.None, WindowStartupLocation=WindowStartupLocation.Manual,
            Position=screen.Position, Width=screen.Width, Height=screen.Height, Content=surface
        };
        windows.Add(peer);
        void Forward(object? sender,PointerEventArgs e)
        {
            if (!host.IsVisible || !host.IsEnabled || host.Content is not Control root) return;
            var p=e.GetPosition(surface)+offset;
            var target=e.Pointer.Captured is Control captured && TopLevel.GetTopLevel(captured)==host
                ? captured : root.InputHitTest(p) as Control ?? root;
            var props=e.GetCurrentPoint(surface).Properties;
            PointerEventArgs forwarded=e switch {
                PointerPressedEventArgs down => new PointerPressedEventArgs(target,e.Pointer,host,p,e.Timestamp,props,e.KeyModifiers,down.ClickCount),
                PointerReleasedEventArgs up => new PointerReleasedEventArgs(target,e.Pointer,host,p,e.Timestamp,props,e.KeyModifiers,up.InitialPressMouseButton),
                PointerWheelEventArgs wheel => new PointerWheelEventArgs(target,e.Pointer,host,p,e.Timestamp,props,e.KeyModifiers,wheel.Delta),
                _ => new PointerEventArgs(InputElement.PointerMovedEvent,target,e.Pointer,host,p,e.Timestamp,props,e.KeyModifiers)
            };
            target.RaiseEvent(forwarded);
            e.Handled=true;
        }
        surface.PointerPressed+=Forward;
        surface.PointerMoved+=Forward;
        surface.PointerReleased+=Forward;
        surface.PointerWheelChanged+=Forward;
        peer.Activated+=(_,_)=>{ if (host.IsVisible && host.IsEnabled) host.Activate(); };
        peer.Closed+=(_,_)=>{ if (sessions.ContainsKey(host) && host.IsVisible) host.Close(); };
        MacPointer.PrepareOverlay(peer,picker:true);
        peer.Show();
        MacPointer.PrepareOverlay(peer,picker:true);
        MacPointer.CoverDisplay(peer,screen);
    }

    private void Paint(object? sender,EventArgs e)
    {
        foreach (var peer in windows)
        {
            if (peer.Content is not Border { Background:VisualBrush brush } surface) continue;
            // A VisualBrush keeps a recorded scene across render roots.
            // Invalidating the destination alone replays the old selection.
            surface.Background=new VisualBrush(host.Content as Visual) {
                SourceRect=brush.SourceRect, Stretch=Stretch.Fill
            };
        }
    }

    internal static void SyncOpacity(Window host,double opacity)
    {
        if (!sessions.TryGetValue(host,out var group)) return;
        foreach (var peer in group.windows) MacPointer.SetPickerOpacity(peer,opacity);
    }

    private void End(object? sender,EventArgs e) => Dispose();
    public void Dispose()
    {
        if (!sessions.Remove(host)) return;
        repaint.Stop();
        repaint.Tick-=Paint;
        host.Closed-=End;
        foreach (var peer in windows) peer.Close();
        windows.Clear();
    }
}
