using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

namespace FlyPin.Desktop;

// A separate connection lets a window close during a property read without
// delivering a BadWindow error to the application's event loop.
internal sealed partial class X11Fullscreen : IDisposable
{
    private const string Lib = "libxcb.so.1";
    [DllImport(Lib)] private static extern nint xcb_connect(nint display, nint screen);
    [DllImport(Lib)] private static extern int xcb_connection_has_error(nint connection);
    [DllImport(Lib)] private static extern void xcb_disconnect(nint connection);
    [DllImport(Lib)] private static extern uint xcb_intern_atom(nint connection, byte onlyIfExists, ushort length, string name);
    [DllImport(Lib)] private static extern nint xcb_intern_atom_reply(nint connection, uint cookie, nint error);
    [DllImport(Lib)] private static extern uint xcb_get_property(nint connection, byte delete, uint window,
        uint property, uint type, uint offset, uint length);
    [DllImport(Lib)] private static extern uint xcb_change_window_attributes_checked(nint connection,
        uint window, uint mask, [In] uint[] values);
    [DllImport(Lib)] private static extern uint xcb_change_property_checked(nint connection, byte mode, uint window,
        uint property, uint type, byte format, uint length, [In] uint[] data);
    [DllImport(Lib)] private static extern nint xcb_request_check(nint connection, uint cookie);
    [DllImport(Lib)] private static extern nint xcb_get_property_reply(nint connection, uint cookie, nint error);
    [DllImport(Lib)] private static extern int xcb_get_property_value_length(nint reply);
    [DllImport(Lib)] private static extern nint xcb_get_property_value(nint reply);
    [DllImport("libc")] private static extern void free(nint memory);
    [DllImport("libX11.so.6")] private static extern nint XOpenDisplay(nint display);
    [DllImport("libX11.so.6")] private static extern int XCloseDisplay(nint display);
    [DllImport("libX11.so.6")] private static extern nuint XDefaultRootWindow(nint display);

    private readonly uint root, active, pid, state, fullscreen;
    private nint connection;

    internal X11Fullscreen()
    {
        nint display = XOpenDisplay(0);
        if (display == 0) return;
        try { root = (uint)XDefaultRootWindow(display); }
        finally { XCloseDisplay(display); }
        connection = xcb_connect(0, 0);
        if (connection == 0 || xcb_connection_has_error(connection) != 0) return;
        active = Atom("_NET_ACTIVE_WINDOW");
        pid = Atom("_NET_WM_PID");
        state = Atom("_NET_WM_STATE");
        fullscreen = Atom("_NET_WM_STATE_FULLSCREEN");
    }

    private uint Atom(string name)
    {
        var reply = xcb_intern_atom_reply(connection, xcb_intern_atom(connection, 0, (ushort)name.Length, name), 0);
        try { return reply == 0 ? 0 : (uint)Marshal.ReadInt32(reply, 8); }
        finally { free(reply); }
    }

    // EWMH window and process IDs are single 32-bit values. The state
    // property is a list of atoms, so look for fullscreen anywhere in it.
    private uint Read(uint window, uint property, uint type, uint match = 0)
    {
        uint cookie = xcb_get_property(connection, 0, window, property, type, 0, match == 0 ? 1u : 128u);
        var reply = xcb_get_property_reply(connection, cookie, 0);
        try
        {
            if (reply == 0 || Marshal.ReadByte(reply, 1) != 32) return 0;
            int length = xcb_get_property_value_length(reply);
            nint data = xcb_get_property_value(reply);
            for (int i = 0; i + 4 <= length; i += 4)
            {
                uint item = (uint)Marshal.ReadInt32(data, i);
                if (match == 0 || item == match) return item;
            }
            return 0;
        }
        finally { free(reply); }
    }

    internal bool IsActive() => ActiveSource() != 0;

    private uint ActiveSource()
    {
        if (connection == 0 || fullscreen == 0 || xcb_connection_has_error(connection) != 0) return 0;
        const uint WindowType = 33, AtomType = 4, Cardinal = 6;
        uint window = Read(root, active, WindowType);
        return window != 0 && Read(window, state, AtomType, fullscreen) != 0 &&
               Read(window, pid, Cardinal) != Environment.ProcessId ? window : 0;
    }

    // Limit the shortcuts to the original focused client. Never register on
    // the root window or select keyboard events from the desktop or client.
    [DllImport("libX11.so.6")] private static extern byte XKeysymToKeycode(nint display, nuint symbol);
    [DllImport(Lib)] private static extern uint xcb_grab_key_checked(nint connection, byte ownerEvents,
        uint window, ushort modifiers, byte key, byte pointerMode, byte keyboardMode);
    [DllImport(Lib)] private static extern nint xcb_poll_for_event(nint connection);

    internal static IDisposable? PickerCommands(Window picker, Func<bool> activePicker)
    {
        if (!OperatingSystem.IsLinux() || DesktopCapture.UsesPortal || !picker.IsVisible ||
            !activePicker() || picker.TryGetPlatformHandle()?.HandleDescriptor != "XID") return null;
        SelectionCommands? scope = null;
        try
        {
            scope = new SelectionCommands(picker,activePicker);
            if (scope.Install()) return scope;
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { }
        catch { scope?.Dispose(); throw; }
        scope?.Dispose();
        return null;
    }

    private sealed class SelectionCommands(Window picker, Func<bool> activePicker) : IDisposable
    {
        private readonly X11Fullscreen source = new();
        private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
        private uint client;
        private byte escape, enter, held;
        private int? released;
        private long nextCheck;

        private bool Ready => picker.IsVisible && picker.IsEffectivelyEnabled && picker.Opacity > 0 &&
            picker.WindowState != WindowState.Minimized && activePicker();

        internal bool Install()
        {
            if (!Ready || (client = source.ActiveSource()) == 0 || client == source.root) return false;
            nint display = XOpenDisplay(0);
            if (display == 0) return false;
            try
            {
                escape = XKeysymToKeycode(display,0xff1b);
                enter = XKeysymToKeycode(display,0xff0d);
            }
            finally { XCloseDisplay(display); }
            if (escape == 0 || enter == 0 || escape == enter) return false;
            foreach (byte command in new[] { escape, enter })
            foreach (ushort locks in new ushort[] { 0, 2, 16, 18 }) // CapsLock, NumLock
            {
                uint cookie = xcb_grab_key_checked(source.connection,0,client,locks,command,1,1);
                nint error = xcb_request_check(source.connection,cookie);
                if (error == 0) continue;
                free(error);
                return false; // Do not replace an existing shortcut.
            }
            picker.PropertyChanged += Changed;
            picker.Closed += Closed;
            timer.Tick += Poll;
            timer.Start();
            return true;
        }

        private void Changed(object? sender,AvaloniaPropertyChangedEventArgs e)
        {
            if (!Ready) Dispose();
        }

        private void Closed(object? sender,EventArgs e) => Dispose();

        private void Poll(object? sender,EventArgs e)
        {
            if (source.connection == 0) return;
            try
            {
                bool finish = released.HasValue;
                long now = Environment.TickCount64;
                if (!Ready || xcb_connection_has_error(source.connection) != 0 ||
                    ((finish || now >= nextCheck) && source.ActiveSource() != client))
                {
                    Dispose();
                    return;
                }
                if (now >= nextCheck) nextCheck = now+150;
                nint evt;
                while ((evt = xcb_poll_for_event(source.connection)) != 0)
                {
                    try
                    {
                        byte type = Marshal.ReadByte(evt);
                        if (type is not (2 or 3) || (uint)Marshal.ReadInt32(evt,12) != client) continue;
                        byte command = Marshal.ReadByte(evt,1);
                        if (command != escape && command != enter) continue;
                        int time = Marshal.ReadInt32(evt,4);
                        if (type == 2)
                        {
                            if (held == 0) held = command;
                            // Core X11 repeat sends a release/press pair with
                            // one timestamp. Ignore it, including across polls.
                            else if (command == held && released == time)
                            {
                                released = null;
                                finish = false;
                            }
                        }
                        else if (command == held) { released = time; finish = false; }
                    }
                    finally { free(evt); }
                }
                // Allow one turn and a round trip to rule out a repeat.
                if (!finish) return;
                var key = held == escape ? Key.Escape : Key.Enter;
                released = null;
                held = 0;
                picker.RaiseEvent(new KeyEventArgs { RoutedEvent=InputElement.KeyDownEvent, Key=key });
            }
            catch { Dispose(); throw; }
        }

        public void Dispose()
        {
            timer.Stop();
            timer.Tick -= Poll;
            picker.PropertyChanged -= Changed;
            picker.Closed -= Closed;
            // Closing the private connection releases the entire partial or
            // completed registration, even if the fullscreen client has exited.
            source.Dispose();
        }
    }

    // An active fullscreen client can outrank even a managed "always on
    // top" window. Map this short-lived, undecorated selection surface as
    // a popup, like a menu. Do this only on our own unmapped X11 picker.
    // Neither the source client's properties nor input grabs are changed.
    internal static void PreparePicker(Avalonia.Controls.Window picker)
    {
        if (!OperatingSystem.IsLinux() || DesktopCapture.UsesPortal || picker.IsVisible ||
            picker.ShowActivated || !picker.Topmost ||
            picker.TryGetPlatformHandle() is not { HandleDescriptor:"XID", Handle:var handle } || handle==0) return;
        nint c=0;
        try
        {
            c=xcb_connect(0,0);
            if (c==0 || xcb_connection_has_error(c)!=0) return;
            const uint OverrideRedirect=1u<<9;
            var request=xcb_change_window_attributes_checked(c,(uint)handle,OverrideRedirect,[1]);
            free(xcb_request_check(c,request));
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { }
        finally { if (c!=0) xcb_disconnect(c); }
    }
    [DllImport(Lib)] private static extern uint xcb_delete_property_checked(nint connection, uint window, uint property);

    // A focused fullscreen client can be stacked above ordinary "always on
    // top" windows. Tell the WM which fullscreen window our question panel
    // accompanies. Keep it managed, with no change to the browser or focus.
    internal static uint UpdateQuestionHint(uint panel, uint previous, bool passive)
    {
        if (panel == 0 || (!passive && previous == 0)) return 0;
        try
        {
            using var x = new X11Fullscreen();
            if (x.connection == 0 || xcb_connection_has_error(x.connection) != 0) return previous;
            const uint TransientFor = 68, WindowType = 33;
            uint owner = x.Read(panel,TransientFor,WindowType);
            if (owner != 0 && owner != previous) return 0; // Never replace another owner.
            uint source = passive ? x.ActiveSource() : 0;
            if (source == owner) return owner;
            if (source == panel) return previous;
            uint request = source == 0
                ? xcb_delete_property_checked(x.connection,panel,TransientFor)
                : xcb_change_property_checked(x.connection,0,panel,TransientFor,WindowType,32,1,[source]);
            nint error = xcb_request_check(x.connection,request);
            if (error == 0) return source;
            free(error);
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { }
        return previous;
    }

    // ICCCM WM_HINTS InputHint applies only to our overlay. A window manager
    // that declines the hint still gets Avalonia's nonactivating Show().
    internal static void SetInputHint(uint window,bool acceptsKeyboard)
    {
        if (window == 0) return;
        const uint WM_HINTS = 35, InputHint = 1;
        nint c = 0, reply = 0;
        try
        {
            c = xcb_connect(0,0);
            if (c == 0 || xcb_connection_has_error(c) != 0) return;
            reply = xcb_get_property_reply(c,xcb_get_property(c,0,window,WM_HINTS,WM_HINTS,0,9),0);
            if (reply == 0) return;
            var values = new uint[9];
            var data = xcb_get_property_value(reply);
            int count = Math.Min(9,xcb_get_property_value_length(reply)/4);
            for (int i=0;i<count;i++) values[i] = (uint)Marshal.ReadInt32(data,i*4);
            if (acceptsKeyboard && ((values[0] & InputHint)==0 || values[1]!=0)) return;
            values[0] |= InputHint;
            values[1] = acceptsKeyboard ? 1u : 0u;
            var request = xcb_change_property_checked(c,0,window,WM_HINTS,WM_HINTS,32,9,values);
            free(xcb_request_check(c,request));
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { }
        finally
        {
            if (reply != 0) free(reply);
            if (c != 0) xcb_disconnect(c);
        }
    }

    public void Dispose()
    {
        if (connection != 0) xcb_disconnect(connection);
        connection = 0;
    }
}
