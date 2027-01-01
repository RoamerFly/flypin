using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal static class DesktopPointer
{
    [DllImport("user32.dll")]
    static extern void mouse_event(uint flags, int dx, int dy, uint data, UIntPtr extra);

    internal static void MoveTo(Point location)
    {
        // On touch-only hosted desktops SetCursorPos leaves CURSOR_SUPPRESSED set.
        // Send a mouse movement before setting the precise test coordinate.
        const uint MouseMove = 1;
        mouse_event(MouseMove, 1, 0, 0, UIntPtr.Zero);
        Cursor.Position = location;
    }
}
