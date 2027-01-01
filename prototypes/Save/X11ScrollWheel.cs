using System.Runtime.InteropServices;
using Avalonia;

namespace FlyPin.Desktop;

// A private XCB connection keeps BadWindow local to this scroll session.
// SendEvent targets one client only. A start click can park the pointer on that client.
internal sealed class X11ScrollWheel : IScrollWheel
{
    private const string Lib = "libxcb.so.1";
    private const uint Cardinal = 6, ButtonPressMask = 1 << 2, EventMask = 1 << 11, StructureNotify = 1 << 17;
    [DllImport(Lib)] private static extern nint xcb_connect(nint display, out int screen);
    [DllImport(Lib)] private static extern int xcb_connection_has_error(nint connection);
    [DllImport(Lib)] private static extern void xcb_disconnect(nint connection);
    [DllImport(Lib)] private static extern nint xcb_get_setup(nint connection);
    [DllImport(Lib)] private static extern Screens xcb_setup_roots_iterator(nint setup);
    [DllImport(Lib)] private static extern void xcb_screen_next(ref Screens screens);
    [DllImport(Lib)] private static extern uint xcb_intern_atom(nint connection, byte exists, ushort length, string name);
    [DllImport(Lib)] private static extern nint xcb_intern_atom_reply(nint connection, uint cookie, nint error);
    [DllImport(Lib)] private static extern uint xcb_get_property(nint connection, byte delete, uint window,
        uint property, uint type, uint offset, uint length);
    [DllImport(Lib)] private static extern nint xcb_get_property_reply(nint connection, uint cookie, nint error);
    [DllImport(Lib)] private static extern nint xcb_get_property_value(nint reply);
    [DllImport(Lib)] private static extern uint xcb_translate_coordinates(nint connection, uint from, uint to, short x, short y);
    [DllImport(Lib)] private static extern nint xcb_translate_coordinates_reply(nint connection, uint cookie, nint error);
    [DllImport(Lib)] private static extern uint xcb_get_window_attributes(nint connection, uint window);
    [DllImport(Lib)] private static extern nint xcb_get_window_attributes_reply(nint connection, uint cookie, nint error);
    [DllImport(Lib)] private static extern uint xcb_change_window_attributes_checked(nint connection, uint window,
        uint mask, ref uint values);
    [DllImport(Lib)] private static extern nint xcb_poll_for_event(nint connection);
    [DllImport(Lib)] private static extern uint xcb_send_event_checked(nint connection, byte propagate,
        uint window, uint mask, ref ButtonEvent message);
    [DllImport(Lib)] private static extern nint xcb_request_check(nint connection, uint cookie);
    [DllImport("libc")] private static extern void free(nint memory);

    [StructLayout(LayoutKind.Sequential)]
    private struct Screens
    {
        public nint Data;
        public int Remaining, Index;
    }

    // Wire layout of xcb_button_press_event_t and xcb_button_release_event_t.
    [StructLayout(LayoutKind.Sequential, Size = 32)]
    private struct ButtonEvent
    {
        public byte Type, Button;
        public ushort Sequence;
        public uint Time, Root, Window, Child;
        public short RootX, RootY, X, Y;
        public ushort State;
        public byte SameScreen;
    }

    private readonly record struct Hit(uint Window, uint Owner, short X, short Y, bool Listens);
    private readonly object gate = new();
    private readonly uint root, pidAtom;
    private readonly short x, y;
    private readonly Hit[] original;
    private readonly int recipient;
    private nint connection;

    [DllImport(Lib)] private static extern uint xcb_warp_pointer_checked(nint connection,
        uint source, uint dest, short left, short top, ushort width, ushort height, short x, short y);

    // GTK drops directed scroll events when the pointer is on another toplevel.
    // Have X check the start-button rectangle atomically. A user who has
    // already moved away keeps control of the pointer.
    internal void LeaveStartButton(PixelRect button)
    {
        if (button.X is < 0 or > short.MaxValue || button.Y is < 0 or > short.MaxValue ||
            button.Width is <= 0 or > ushort.MaxValue || button.Height is <= 0 or > ushort.MaxValue) return;
        Check(xcb_warp_pointer_checked(connection,root,root,(short)button.X,(short)button.Y,
            (ushort)button.Width,(ushort)button.Height,x,y));
    }

    internal X11ScrollWheel(PixelPoint center)
    {
        if (!OperatingSystem.IsLinux() || DesktopCapture.UsesPortal)
            throw new IOException("此桌面不支持 X11 自动滚动，请手动滚动。");
        if (center.X is < 0 or > short.MaxValue || center.Y is < 0 or > short.MaxValue)
            throw new IOException("选区中心超出 X11 坐标范围，请手动滚动。");
        x = (short)center.X;
        y = (short)center.Y;
        try
        {
            connection = xcb_connect(0, out int screen);
            if (connection == 0 || xcb_connection_has_error(connection) != 0)
                throw new IOException("无法连接 X11 桌面，请手动滚动。");
            var screens = xcb_setup_roots_iterator(xcb_get_setup(connection));
            if (screen < 0 || screen >= screens.Remaining) throw Changed();
            while (screen-- > 0) xcb_screen_next(ref screens);
            root = (uint)Marshal.ReadInt32(screens.Data);
            const string name = "_NET_WM_PID";
            var atom = xcb_intern_atom_reply(connection, xcb_intern_atom(connection, 1, (ushort)name.Length, name), 0);
            if (atom == 0) throw Changed();
            try { pidAtom = (uint)Marshal.ReadInt32(atom, 8); }
            finally { free(atom); }
            if (pidAtom == 0) throw UnknownOwner();
            original = Resolve(watch: true);
            int client = Array.FindLastIndex(original, hit => hit.Owner != 0);
            if (client < 0) throw UnknownOwner();
            // Some controls have a native child for drawing, but handle
            // buttons on its parent. Never propagate above the client window.
            recipient = Array.FindLastIndex(original, hit => hit.Listens);
            if (recipient < client) recipient = original.Length - 1;
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            Dispose();
            throw new IOException("X11 滚动组件不可用，请手动滚动。", error);
        }
        catch { Dispose(); throw; }
    }

    private static IOException Changed() => new("选区中心的窗口已变化或被遮挡，自动滚动已停止。");
    private static IOException UnknownOwner() => new("无法确认选区中心的窗口归属，请手动滚动。");

    private void Check(uint cookie)
    {
        var error = xcb_request_check(connection, cookie);
        if (error != 0) { free(error); throw Changed(); }
        if (xcb_connection_has_error(connection) != 0) throw Changed();
    }

    private uint Owner(uint window)
    {
        var request = xcb_get_property(connection, 0, window, pidAtom, Cardinal, 0, 1);
        var reply = xcb_get_property_reply(connection, request, 0);
        if (reply == 0) throw Changed();
        try
        {
            if (Marshal.ReadInt32(reply, 8) == 0) return 0; // Descendant or window-manager frame.
            if (Marshal.ReadInt32(reply, 8) != Cardinal || Marshal.ReadByte(reply, 1) != 32 ||
                Marshal.ReadInt32(reply, 12) != 0 || Marshal.ReadInt32(reply, 16) != 1) throw UnknownOwner();
            int pid = Marshal.ReadInt32(xcb_get_property_value(reply));
            if (pid <= 0) throw UnknownOwner();
            if (pid == Environment.ProcessId)
                throw new IOException("选区中心被 FlyPin 窗口遮挡，自动滚动已停止。");
            return (uint)pid;
        }
        finally { free(reply); }
    }

    private Hit[] Resolve(bool watch)
    {
        var path = new List<Hit>();
        uint window = root;
        for (int depth = 0; depth <= 32; depth++)
        {
            // Translating the fixed point into each successive child finds
            // the topmost mapped descendant, independently of cursor position.
            var request = xcb_translate_coordinates(connection, root, window, x, y);
            var reply = xcb_translate_coordinates_reply(connection, request, 0);
            if (reply == 0) throw Changed();
            uint child;
            short localX, localY;
            try
            {
                if (Marshal.ReadByte(reply, 1) == 0) throw Changed();
                child = (uint)Marshal.ReadInt32(reply, 8);
                localX = Marshal.ReadInt16(reply, 12);
                localY = Marshal.ReadInt16(reply, 14);
            }
            finally { free(reply); }
            if (window != root)
            {
                var info = xcb_get_window_attributes_reply(connection, xcb_get_window_attributes(connection, window), 0);
                if (info == 0) throw Changed();
                bool listens;
                try
                {
                    if (Marshal.ReadByte(info, 26) != 2 || localX < 0 || localY < 0) throw Changed();
                    listens = (Marshal.ReadInt32(info, 32) & ButtonPressMask) != 0;
                }
                finally { free(info); }
                path.Add(new(window, Owner(window), localX, localY, listens));
                if (watch)
                {
                    uint mask = StructureNotify;
                    Check(xcb_change_window_attributes_checked(connection, window, EventMask, ref mask));
                }
            }
            if (child == 0)
            {
                if (path.Count == 0) throw new IOException("选区中心没有应用窗口，请手动滚动。");
                return path.ToArray();
            }
            window = child;
        }
        throw Changed();
    }

    public void Step(bool horizontal, int direction)
    {
        if (direction is not (1 or -1)) throw new ArgumentOutOfRangeException(nameof(direction));
        lock (gate)
        {
            if (connection == 0) throw new IOException("自动滚动已停止，请重新开启。");
            try
            {
                if (!original.SequenceEqual(Resolve(watch: false))) throw Changed();
                // Reject destruction, unmapping or reparenting even if an XID
                // has been reused before the next step.
                nint notification;
                while ((notification = xcb_poll_for_event(connection)) != 0)
                {
                    int type = Marshal.ReadByte(notification) & 127;
                    free(notification);
                    if (type is 17 or 18 or 21 or 22) throw Changed();
                }
                var target = original[recipient];
                var message = new ButtonEvent
                {
                    Type = 4, Button = (byte)(horizontal ? direction > 0 ? 7 : 6 : direction > 0 ? 5 : 4),
                    Root = root, Window = target.Window, SameScreen = 1,
                    Child = recipient + 1 < original.Length ? original[recipient + 1].Window : 0,
                    RootX = x, RootY = y, X = target.X, Y = target.Y
                };
                // Empty mask delivers to the owner only. Queue both halves of
                // the step before waiting for the server's checked replies.
                uint down = xcb_send_event_checked(connection, 0, target.Window, 0, ref message);
                message.Type = 5;
                message.State = (ushort)(message.Button switch { 4 => 1 << 11, 5 => 1 << 12, _ => 0 });
                uint up = xcb_send_event_checked(connection, 0, target.Window, 0, ref message);
                Check(down);
                Check(up);
            }
            catch { Dispose(); throw; }
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (connection != 0) xcb_disconnect(connection);
            connection = 0;
        }
    }
}
