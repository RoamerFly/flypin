using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;

namespace FlyPin.Desktop;

internal static partial class MacPointer
{
    // AppKit resolves equally sized screens itself. Do not guess by area.
    internal static PixelRect PickerOutput(Window host)
    {
        var screen=Send(NativeWindow(host),sel_registerName("screen"));
        var info=Send(screen,sel_registerName("deviceDescription"));
        var key=CFStringCreateWithCString(0,"NSScreenNumber",0x08000100 /* UTF-8 */);
        if (key==0) throw new IOException("无法读取取景屏幕。");
        try
        {
            var number=WithObject(info,sel_registerName("objectForKey:"),key);
            var id=(uint)Send(number,sel_registerName("unsignedIntValue"));
            if (id==0) throw new IOException("找不到取景窗口所在屏幕。");
            var b=CGDisplayBounds(id);
            return new PixelRect((int)b.Origin.X,(int)b.Origin.Y,(int)b.Size.X,(int)b.Size.Y);
        }
        finally { CFRelease(key); }
    }
}

// AppKit clips a spanning NSWindow to its owning display in independent
// Spaces. The other windows paint slices of the same interactive surface.
// Only the original selector owns the image, tools and completion callback.
internal sealed class MacPickerScreens : IDisposable
{
    private static readonly Dictionary<Window,MacPickerScreens> sessions = new();
    private readonly Window host;
    private readonly List<Window> windows = [];
    private readonly List<MacPointer.PickerPanel> panels = [];
    private bool pending;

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
            var owner=MacPointer.PickerOutput(host);
            if (!screens.Contains(owner)) throw new IOException("屏幕布局已变化，请重新截图。");
            foreach (var screen in screens)
                if (screen!=owner) group.Add(screen,desktop);
            group.Listen(true);
            group.Schedule(host,EventArgs.Empty);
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
        var surface=new MirrorSurface(host,offset);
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
        peer.Closed+=(_,_)=>{ if (sessions.ContainsKey(host) && host.IsVisible) host.Close(); };
        MacPointer.PrepareOverlay(peer,picker:true);
        peer.Show();
        MacPointer.PrepareOverlay(peer,picker:true);
        MacPointer.CoverDisplay(peer,screen);
        // Reactivating the host after a click is too late. AppKit already
        // revoked the original picker's drag capture by then.
        panels.Add(MacPointer.PickerPanel.AttachMirror(peer,screen)
            ?? throw new IOException("无法在副屏保持取景焦点。"));
    }

    private void Listen(bool attach)
    {
        foreach (var routed in new Avalonia.Interactivity.RoutedEvent[] {
            InputElement.PointerPressedEvent, InputElement.PointerMovedEvent, InputElement.PointerReleasedEvent,
            InputElement.PointerWheelChangedEvent, InputElement.KeyDownEvent, InputElement.KeyUpEvent,
            InputElement.TextInputEvent })
        {
            EventHandler<Avalonia.Interactivity.RoutedEventArgs> notify=Schedule;
            if (attach) host.AddHandler(routed,notify,Avalonia.Interactivity.RoutingStrategies.Tunnel,true);
            else host.RemoveHandler(routed,notify);
        }
        if (attach) host.LayoutUpdated+=Schedule;
        else host.LayoutUpdated-=Schedule;
    }

    private void Schedule(object? sender,EventArgs e)
    {
        if (pending || windows.Count==0) return;
        pending=true;
        Dispatcher.UIThread.Post(Paint,DispatcherPriority.Render);
    }

    private void Paint()
    {
        pending=false;
        foreach (var peer in windows)
            if (peer.Content is MirrorSurface surface) surface.InvalidateVisual();
    }

    // A VisualBrush of the entire desktop records a second full desktop
    // scene for every pointer update. Draw directly into the clipped output
    // instead, and only replay the controls that overlap this screen.
    private sealed class MirrorSurface(Window owner,Vector offset) : Control
    {
        public override void Render(DrawingContext context)
        {
            if (owner.Content is not Control scene) return;
            var viewport=new Rect(offset.X,offset.Y,Bounds.Width,Bounds.Height);
            using var clip=context.PushClip(new Rect(Bounds.Size));
            using var translate=context.PushTransform(Matrix.CreateTranslation(-offset.X,-offset.Y));
            var picker=scene switch {
                RegionPicker direct => direct,
                Grid { Children: [RegionPicker first,Canvas { Children.Count:0 }] } => first,
                _ => null
            };
            if (picker==null || picker.Bounds.Position!=default || picker.Bounds.Size!=scene.Bounds.Size)
            {
                // Preserve extra layers such as text entry and page headers.
                context.FillRectangle(new VisualBrush(scene) {
                    SourceRect=new RelativeRect(viewport,RelativeUnit.Absolute), Stretch=Stretch.Fill
                },viewport);
                return;
            }
            picker.Render(context);
            if (picker.Child is { IsVisible:true } bar && viewport.Intersects(bar.Bounds))
                context.FillRectangle(new VisualBrush(bar) { Stretch=Stretch.Fill },bar.Bounds);
        }
    }

    internal static void SyncOpacity(Window host,double opacity)
    {
        if (!sessions.TryGetValue(host,out var group)) return;
        foreach (var peer in group.windows) MacPointer.SetPickerOpacity(peer,opacity);
        if (opacity>0) group.Schedule(host,EventArgs.Empty);
    }

    private void End(object? sender,EventArgs e) => Dispose();
    public void Dispose()
    {
        if (!sessions.Remove(host)) return;
        Listen(false);
        host.Closed-=End;
        foreach (var panel in panels) panel.Restore(showOriginal:false);
        panels.Clear();
        foreach (var peer in windows) peer.Close();
        windows.Clear();
    }
}
