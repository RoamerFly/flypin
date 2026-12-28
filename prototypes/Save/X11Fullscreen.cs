using System.Runtime.InteropServices;

namespace FlyPin.Desktop;

// A separate connection lets a window close during a property read without
// delivering a BadWindow error to the application's event loop.
internal sealed class X11Fullscreen : IDisposable
{
    private const string Lib = "libxcb.so.1";
    [DllImport(Lib)] private static extern nint xcb_connect(nint display, nint screen);
    [DllImport(Lib)] private static extern int xcb_connection_has_error(nint connection);
    [DllImport(Lib)] private static extern void xcb_disconnect(nint connection);
    [DllImport(Lib)] private static extern uint xcb_intern_atom(nint connection, byte onlyIfExists, ushort length, string name);
    [DllImport(Lib)] private static extern nint xcb_intern_atom_reply(nint connection, uint cookie, nint error);
    [DllImport(Lib)] private static extern uint xcb_get_property(nint connection, byte delete, uint window,
        uint property, uint type, uint offset, uint length);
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

    internal bool IsActive()
    {
        if (connection == 0 || fullscreen == 0 || xcb_connection_has_error(connection) != 0) return false;
        const uint Window = 33, AtomType = 4, Cardinal = 6;
        uint window = Read(root, active, Window);
        return window != 0 && Read(window, state, AtomType, fullscreen) != 0 &&
               Read(window, pid, Cardinal) != Environment.ProcessId;
    }

    public void Dispose()
    {
        if (connection != 0) xcb_disconnect(connection);
        connection = 0;
    }
}
