using System.Runtime.InteropServices;
using Avalonia;

namespace FlyPin.Desktop;

// Only the presentation checkbox enables these hints. Keep the recording
// controls and other applications outside the selected rectangle out of them.
// Use the existing independent XCB connection so a closing window is harmless.
internal sealed partial class X11Fullscreen
{
    [DllImport(Lib)] private static extern uint xcb_get_geometry(nint c, uint window);
    [DllImport(Lib)] private static extern nint xcb_get_geometry_reply(nint c, uint cookie, nint error);
    [DllImport(Lib)] private static extern uint xcb_translate_coordinates(nint c, uint from, uint to, short x, short y);
    [DllImport(Lib)] private static extern nint xcb_translate_coordinates_reply(nint c, uint cookie, nint error);
    [DllImport(Lib)] private static extern uint xcb_get_input_focus(nint c);
    [DllImport(Lib)] private static extern nint xcb_get_input_focus_reply(nint c, uint cookie, nint error);
    [DllImport("libX11.so.6")] private static extern int XQueryKeymap(nint d, [Out] byte[] keys);

    [DllImport(Lib)] private static extern uint xcb_query_tree(nint c, uint window);
    [DllImport(Lib)] private static extern nint xcb_query_tree_reply(nint c, uint cookie, nint error);
    // GTK may direct input to a child of its active top-level window.
    // Accept only an unbroken ancestry to that exact client, never a sibling.
    private bool FocusBelongsTo(uint focused, uint window)
    {
        for (int depth=0; depth<16 && focused>1 && focused!=root; depth++)
        {
            if (focused==window) return true;
            nint reply=xcb_query_tree_reply(connection,xcb_query_tree(connection,focused),0);
            if (reply==0) break;
            try { focused=(uint)Marshal.ReadInt32(reply,12); }
            finally { free(reply); }
        }
        return false;
    }

    private uint cueWindow;
    private uint ForegroundIn(PixelRect target)
    {
        const uint WindowType = 33, Cardinal = 6;
        if (connection == 0 || xcb_connection_has_error(connection) != 0) return 0;
        uint window = Read(root,active,WindowType);
        if (window == 0) return 0;
        uint process = Read(window,pid,Cardinal);
        if (process == 0 || process == Environment.ProcessId) return 0;
        uint fc = xcb_get_input_focus(connection);
        uint gc = xcb_get_geometry(connection,window);
        uint tc = xcb_translate_coordinates(connection,window,root,0,0);
        var focus = xcb_get_input_focus_reply(connection,fc,0);
        var size = xcb_get_geometry_reply(connection,gc,0);
        var at = xcb_translate_coordinates_reply(connection,tc,0);
        try
        {
            // XCB replies contain the focused XID at 8, client size at
            // 16/18 and root-relative origin at 12/14 (same_screen at 1).
            if (focus == 0 || !FocusBelongsTo((uint)Marshal.ReadInt32(focus,8),window) || size == 0 ||
                at == 0 || Marshal.ReadByte(at,1) == 0) return 0;
            int x = Marshal.ReadInt16(at,12), y = Marshal.ReadInt16(at,14);
            int width = (ushort)Marshal.ReadInt16(size,16), height = (ushort)Marshal.ReadInt16(size,18);
            return x < target.Right && y < target.Bottom && x + width > target.X && y + height > target.Y
                ? window : 0;
        }
        finally { free(focus); free(size); free(at); }
    }

    // Resolve only the same fixed presentation commands as the Windows host.
    private static uint Symbol(RecordingShortcutCues.Command command) => command.Windows switch
    {
        13 => 0xff0d, 27 => 0xff1b, 9 => 0xff09, 32 => 0x20,
        37 => 0xff51, 38 => 0xff52, 39 => 0xff53, 40 => 0xff54,
        36 => 0xff50, 35 => 0xff57, 33 => 0xff55, 34 => 0xff56,
        46 => 0xffff, 8 => 0xff08,
        >= 112 and <= 123 => (uint)(0xffbe + command.Windows - 112),
        >= 65 and <= 90 => (uint)(command.Windows + 32),
        _ => 0
    };

    internal string? PresentationCue(nint display, PixelRect target, RecordingShortcutCues commands)
    {
        uint next = ForegroundIn(target);
        if (next != cueWindow || next == 0) commands.Reset();
        cueWindow = next;
        if (next == 0) return null;
        // One instantaneous state for modifiers and the allowlist. No hooks,
        // event subscriptions, text conversion or retained keyboard data.
        var state = new byte[32];
        bool Down(uint symbol)
        {
            byte code = XKeysymToKeycode(display,symbol);
            return code != 0 && (state[code >> 3] & (1 << (code & 7))) != 0;
        }
        try
        {
            if (XQueryKeymap(display,state) == 0) { commands.Reset(); return null; }
            bool control = Down(0xffe3) || Down(0xffe4);
            bool shift = Down(0xffe1) || Down(0xffe2);
            bool alt = Down(0xffe9) || Down(0xffea) || Down(0xfe03);
            string? cue = commands.Next(true,false,control,shift,alt,key => Down(Symbol(key)));
            return cue != null && ForegroundIn(target) == next ? cue : null;
        }
        finally { Array.Clear(state); }
    }
}
