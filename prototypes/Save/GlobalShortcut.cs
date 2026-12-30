using Avalonia.Controls;
using Avalonia.Threading;
using System.Runtime.InteropServices;

namespace FlyPin.Desktop;

internal abstract class GlobalShortcut : IDisposable
{
    internal static GlobalShortcut Register(Window window, Action pressed)
    {
#if FLYPIN_F24_FIXTURE
        // Isolated test build when the installed editor already owns F1.
        if (OperatingSystem.IsWindows()) return new WindowsShortcut(window, pressed, 0x87);
#else
        if (OperatingSystem.IsWindows()) return new WindowsShortcut(window, pressed);
#endif
        if (OperatingSystem.IsMacOS()) return new MacShortcut(pressed, exclusive:true);
        if (DesktopCapture.UsesPortal)
            throw new NotSupportedException("请在桌面快捷键中绑定 FlyPin.Save --capture。");
        return new XShortcut(pressed);
    }

    internal static GlobalShortcut Bind(Window owner, ShortcutBinding binding, Action pressed)
    {
        if (binding is { Key: "F1", Mods: 0 }) return Register(owner,pressed);
        var (win,mac,x) = binding.Codes;
        uint m = binding.Mods;
        if (OperatingSystem.IsWindows()) return new WindowsShortcut(owner,pressed,win,m);
        if (OperatingSystem.IsMacOS() ? mac == ShortcutBinding.NoMacKey : x == 0)
            throw new PlatformNotSupportedException($"当前桌面不支持 {binding}，请更换快捷键。");
        if (OperatingSystem.IsMacOS())
            return new MacShortcut(pressed,mac,((m & 1) << 11) | ((m & 2) << 11) | ((m & 4) << 7) | ((m & 8) << 5),
                exclusive:true);
        if (DesktopCapture.UsesPortal) throw new PlatformNotSupportedException();
        return new XShortcut(pressed,x,(ushort)(((m & 1) << 3) | ((m & 2) << 1) | ((m & 4) >> 2) | ((m & 8) << 3)));
    }

    internal static GlobalShortcut WindowsSelectionCommand(Window picker, Avalonia.Input.Key key, Action action)
        => new WindowsShortcut(picker,action,key switch
        {
            Avalonia.Input.Key.Escape => 0x1b,
            Avalonia.Input.Key.Enter => 0x0d,
            _ => throw new ArgumentOutOfRangeException(nameof(key))
        });

    internal static GlobalShortcut RegisterRecordingPause(Window toolbar, Action pressed)
    {
        try
        {
            if (OperatingSystem.IsWindows()) return new WindowsShortcut(toolbar, pressed, 0x77);
            if (OperatingSystem.IsMacOS()) return new MacShortcut(pressed, 0x64);
            if (!OperatingSystem.IsLinux() || DesktopCapture.UsesPortal) throw new PlatformNotSupportedException();
            return new XShortcut(pressed, 0xffc5);
        }
        catch (InvalidOperationException ex)
        {
            throw new InvalidOperationException("F8 已被占用，未启动全屏录制。请释放快捷键或缩小选区。", ex);
        }
    }

    protected static Exception Conflict() => new InvalidOperationException("无法注册全局 F1，请检查快捷键冲突。窗口内 F1 仍可用。");
    public abstract void Dispose();

    private sealed class WindowsShortcut : GlobalShortcut
    {
        [DllImport("user32")] private static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint key);
        [DllImport("user32")] private static extern bool UnregisterHotKey(nint hwnd, int id);
        private readonly int Id;
        private readonly nint handle;
        private readonly Window owner;
        private readonly Action pressed;

        internal WindowsShortcut(Window window, Action callback, uint key = 0x70, uint modifiers = 0)
        {
            Id = 0x5000 + (int)(key | (modifiers << 8));
            owner = window;
            pressed = callback;
            handle = window.TryGetPlatformHandle()?.Handle ?? 0;
            if (handle == 0 || !RegisterHotKey(handle, Id, 0x4000 | modifiers, key)) throw Conflict();
            try { Win32Properties.AddWndProcHookCallback(owner, OnMessage); }
            catch { UnregisterHotKey(handle, Id); throw; }
        }

        private nint OnMessage(nint hwnd, uint message, nint wParam, nint lParam, ref bool handled)
        {
            if (message == 0x312 && wParam == Id)
            {
                handled = true;
                Dispatcher.UIThread.Post(pressed);
            }
            return 0;
        }

        public override void Dispose()
        {
            UnregisterHotKey(handle, Id);
            Win32Properties.RemoveWndProcHookCallback(owner, OnMessage);
        }
    }

    internal static GlobalShortcut MacSelectionCommand(Avalonia.Input.Key key, Action action)
        => new MacShortcut(action,key switch
        {
            Avalonia.Input.Key.Escape => 0x35,
            Avalonia.Input.Key.Enter => 0x24,
            _ => throw new ArgumentOutOfRangeException(nameof(key))
        });

    private sealed class MacShortcut : GlobalShortcut
    {
        private const string Carbon = "/System/Library/Frameworks/Carbon.framework/Carbon";
        [StructLayout(LayoutKind.Sequential)]
        private struct Pair { public uint First, Second; }
        private delegate int Handler(nint next, nint evt, nint data);
        [DllImport(Carbon)] private static extern nint GetApplicationEventTarget();
        [DllImport(Carbon)] private static extern int InstallEventHandler(nint target, Handler method, uint count,
            ref Pair spec, nint data, out nint reference);
        [DllImport(Carbon)] private static extern int RemoveEventHandler(nint reference);
        [DllImport(Carbon)] private static extern int RegisterEventHotKey(uint key, uint mods, Pair id,
            nint target, uint flags, out nint reference);
        [DllImport(Carbon)] private static extern int UnregisterEventHotKey(nint reference);
        [DllImport(Carbon)] private static extern int GetEventParameter(nint evt, uint name, uint type,
            nint actualType, uint size, nint actualSize, out Pair result);
        private readonly Handler callback;
        private readonly nint handler, key;

        internal MacShortcut(Action pressed, uint code = 0x7a, uint modifiers = 0, bool exclusive = false)
        {
            var target = GetApplicationEventTarget();
            var spec = new Pair { First = 0x6b657962, Second = 5 }; // keyb, kEventHotKeyPressed
            var id = new Pair { First = 0x4650696e, Second = code | (modifiers << 8) }; // FPin
            callback = (_, evt, _) => {
                if (GetEventParameter(evt, 0x2d2d2d2d, 0x686b6964, 0, 8, 0, out var value) != 0 ||
                    value.First != id.First || value.Second != id.Second) return -9874;
                Dispatcher.UIThread.Post(pressed);
                return 0;
            };
            int installed = InstallEventHandler(target, callback, 1, ref spec, 0, out handler);
            if (installed != 0)
            {
                if (code is 0x35 or 0x24) MacPointer.PickerCommandStatus("handler",code,installed);
                throw Conflict();
            }
            // Carbon accepts nonexclusive registrations even while another
            // app owns a key exclusively. Request exclusion for configured
            // shortcuts so an unavailable chord enters the normal retry path.
            const uint kEventHotKeyExclusive = 1u << 0;
            int status = RegisterEventHotKey(code, modifiers, id, target, exclusive ? kEventHotKeyExclusive : 0, out key);
            if (code is 0x35 or 0x24) MacPointer.PickerCommandStatus("bind",code,status);
            if (status != 0)
            {
                RemoveEventHandler(handler);
                throw Conflict();
            }
        }

        public override void Dispose()
        {
            UnregisterEventHotKey(key);
            RemoveEventHandler(handler);
            GC.KeepAlive(callback);
        }
    }

    // A dedicated XCB connection keeps grab errors local to this shortcut.
    private sealed class XShortcut : GlobalShortcut
    {
        private const string Xcb = "libxcb.so.1", Xlib = "libX11.so.6";
        [DllImport(Xlib)] private static extern nint XOpenDisplay(nint display);
        [DllImport(Xlib)] private static extern int XCloseDisplay(nint display);
        [DllImport(Xlib)] private static extern nuint XDefaultRootWindow(nint display);
        [DllImport(Xlib)] private static extern byte XKeysymToKeycode(nint display, nuint sym);
        [DllImport(Xcb)] private static extern nint xcb_connect(nint display, nint screen);
        [DllImport(Xcb)] private static extern int xcb_connection_has_error(nint connection);
        [DllImport(Xcb)] private static extern void xcb_disconnect(nint connection);
        [DllImport(Xcb)] private static extern uint xcb_grab_key_checked(nint connection, byte owner,
            uint window, ushort modifiers, byte key, byte pointerMode, byte keyboardMode);
        [DllImport(Xcb)] private static extern nint xcb_request_check(nint connection, uint cookie);
        [DllImport(Xcb)] private static extern nint xcb_poll_for_event(nint connection);
        [DllImport("libc")] private static extern void free(nint memory);
        private readonly nint connection;
        private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(35) };

        internal XShortcut(Action pressed, nuint symbol = 0xffbe, ushort mask = 0)
        {
            nint display = XOpenDisplay(0);
            if (display == 0) throw Conflict();
            uint root;
            byte key;
            try
            {
                root = (uint)XDefaultRootWindow(display);
                key = XKeysymToKeycode(display, symbol);
            }
            finally { XCloseDisplay(display); }
            if (key == 0) throw Conflict();
            connection = xcb_connect(0, 0);
            try
            {
                if (xcb_connection_has_error(connection) != 0) throw Conflict();
                foreach (ushort modifiers in new ushort[] { 0, 2, 16, 18 }) // CapsLock and common NumLock mask
                {
                    var cookie = xcb_grab_key_checked(connection, 0, root, (ushort)(modifiers | mask), key, 1, 1);
                    var error = xcb_request_check(connection, cookie);
                    if (error == 0) continue;
                    free(error);
                    throw Conflict();
                }
                timer.Tick += (_, _) => {
                    nint evt;
                    while ((evt = xcb_poll_for_event(connection)) != 0)
                    {
                        bool down = Marshal.ReadByte(evt) == 2 && Marshal.ReadByte(evt, 1) == key;
                        free(evt);
                        if (down) Dispatcher.UIThread.Post(pressed);
                    }
                };
                timer.Start();
            }
            catch { xcb_disconnect(connection); throw; }
        }

        public override void Dispose()
        {
            timer.Stop();
            xcb_disconnect(connection);
        }
    }
}
