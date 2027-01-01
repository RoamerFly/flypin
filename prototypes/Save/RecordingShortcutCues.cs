using Avalonia;
using Avalonia.Input;
using System.Runtime.InteropServices;

namespace FlyPin.Desktop;

// Presentation commands only, during a user-enabled recording of the foreground
// window. There is no keyboard hook, character conversion or event log.
internal sealed class RecordingShortcutCues
{
    // Win32 virtual keys and macOS virtual key codes. Letter commands are
    // checked only while Ctrl/Cmd is pressed, never in plain text or AltGr.
    internal readonly record struct Command(string Text, int Windows, ushort Mac);
    private static readonly Command[] navigation =
    [
        new("Enter",13,36), new("Esc",27,53), new("Tab",9,48), new("Left",37,123),
        new("Right",39,124), new("Up",38,126), new("Down",40,125), new("Home",36,115),
        new("End",35,119), new("Page Up",33,116), new("Page Down",34,121),
        new("Delete",46,117), new("Backspace",8,51), new("F1",112,122), new("F2",113,120),
        new("F3",114,99), new("F4",115,118), new("F5",116,96), new("F6",117,97),
        new("F7",118,98), new("F8",119,100), new("F9",120,101), new("F10",121,109),
        new("F11",122,103), new("F12",123,111)
    ];
    private static readonly Command[] actions =
    [
        new("A",65,0), new("C",67,8), new("V",86,9), new("X",88,7),
        new("Z",90,6), new("Y",89,16), new("S",83,1), new("F",70,3)
    ];
    // Translate only the fixed 1.0.1 commands. No KeySymbol or text input.
    internal static string? BoardLabel(Key key, KeyModifiers mods)
    {
        if ((mods & KeyModifiers.Meta) != 0) return null;
        bool control = (mods & KeyModifiers.Control) != 0, alt = (mods & KeyModifiers.Alt) != 0;
        string? name = key switch
        {
            Key.A or Key.C or Key.V or Key.X or Key.Z or Key.Y or Key.S or Key.F when control && !alt => key.ToString(),
            Key.Space when control || alt => "Space",
            Key.Return => "Enter", Key.Escape => "Esc", Key.Back => "Backspace",
            Key.PageUp => "Page Up", Key.PageDown => "Page Down",
            Key.Tab or Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.Delete
                or >= Key.F1 and <= Key.F12 => key.ToString(),
            _ => null
        };
        return name == null ? null : (control ? "Ctrl + " : "") +
            ((mods & KeyModifiers.Shift) != 0 ? "Shift + " : "") + (alt ? "Alt + " : "") + name;
    }

    private readonly HashSet<Command> held = [];
    private bool primed;
    internal void Reset()
    {
        primed = false;
        held.Clear();
    }

    internal string? Next(bool intersects, bool mac, bool control, bool shift, bool alt, Func<Command,bool> down)
    {
        if (!intersects)
        {
            Reset();
            return null;
        }
        string? label = null;
        void Check(Command key, bool enabled = true)
        {
            if (!enabled || !down(key)) held.Remove(key);
            else if (held.Add(key) && primed) label = key.Text;
        }
        foreach (var command in navigation) Check(command);
        Check(new("Space",32,49),control || alt);
        foreach (var command in actions) Check(command,control && !alt);
        primed = true;
        return label == null ? null : (control ? mac ? "Cmd + " : "Ctrl + " : "")
            + (shift ? "Shift + " : "") + (alt ? mac ? "Option + " : "Alt + " : "") + label;
    }
}

internal static partial class DesktopCapture
{
    internal sealed partial class RecordingClicks
    {
        [DllImport("user32")] private static extern nint GetForegroundWindow();
        private readonly RecordingShortcutCues commands = new();
        private static bool WindowsDown(int key) => GetAsyncKeyState(key) < 0;

        internal static bool SupportsShortcuts()
        {
            if (OperatingSystem.IsWindows() || RecordingHost.LocalX11) return true;
            if (!OperatingSystem.IsMacOS()) return false;
            try { return MacPointer.CanDisplayCommands(); }
            catch (Exception e) when (e is EntryPointNotFoundException or DllNotFoundException) { return false; }
        }

        private string? CommandCue(PixelRect target)
        {
            if (OperatingSystem.IsWindows())
            {
                var window = GetForegroundWindow();
                if (window != 0 && GetWindowThreadProcessId(window,out uint process) != 0 &&
                    process != Environment.ProcessId && GetWindowRect(window,out var box) &&
                    box.Left < target.Right && box.Top < target.Bottom && box.Right > target.X && box.Bottom > target.Y)
                    return commands.Next(true,false,WindowsDown(17),WindowsDown(16),WindowsDown(18),
                        static key => WindowsDown(key.Windows));
            }
            if (display != 0 && RecordingHost.LocalX11)
                return (x11Cues ??= new X11Fullscreen()).PresentationCue(display, target, commands);
            if (OperatingSystem.IsMacOS() && MacPointer.ForegroundCoversDisplay(target))
                return MacPointer.DisplayCommand(commands);
            commands.Reset();
            return null;
        }
    }
}

internal static partial class MacPointer
{
    [DllImport(CG)] private static extern byte CGPreflightListenEventAccess();
    [DllImport(CG)] private static extern byte CGEventSourceKeyState(int source, ushort key);
    internal static bool CanDisplayCommands() => CGPreflightListenEventAccess() != 0;
    private static bool MacDown(ushort code) => CGEventSourceKeyState(0,code) != 0;
    internal static string? DisplayCommand(RecordingShortcutCues commands) =>
        commands.Next(true,true,MacDown(55) || MacDown(54),MacDown(56) || MacDown(60),MacDown(58) || MacDown(61),
            static key => MacDown(key.Mac));
}
