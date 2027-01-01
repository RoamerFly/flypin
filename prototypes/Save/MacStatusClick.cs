using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace FlyPin.Desktop;

internal static partial class MacPointer
{
    // Avalonia.Native attaches an NSMenu to its NSStatusItem. AppKit then
    // handles the press itself and TrayIcon.Clicked never fires on macOS.
    // Intercept just an unmodified left click on our own status button,
    // leaving right-click, Control-click and menu-bar rearrangement to AppKit.
    internal sealed class StatusClick : IDisposable
    {
        [DllImport(Obj, EntryPoint = "objc_msgSend")]
        private static extern nint AddMonitor(nint type, nint selector, nuint mask, nint block);
        [DllImport(Obj, EntryPoint = "objc_msgSend")]
        private static extern Pair ConvertPoint(nint view, nint selector, Pair point, nint from);
        [DllImport(Obj, EntryPoint = "objc_msgSend")]
        private static extern nint HitTest(nint view, nint selector, Pair point);
        [DllImport(Obj, EntryPoint = "objc_msgSend")]
        private static extern byte Flag(nint instance, nint selector);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate nint Monitor(nint block, nint evt);
        private static readonly Monitor callback = Handle;
        private static readonly nint block = CreateBlock(callback);
        private static StatusClick? current;
        private readonly TrayIcon icon;
        private readonly Action click;
        private nint token, pressed;

        private StatusClick(TrayIcon icon, Action click)
        {
            this.icon = icon;
            this.click = click;
        }

        // One process-lifetime global block with no captured object. The
        // monitor token and managed tray reference live only with the tray.
        internal static nint CreateBlock(Delegate callback)
        {
            var system = NativeLibrary.Load("/usr/lib/libSystem.B.dylib");
            var memory = Marshal.AllocHGlobal(48);
            Marshal.WriteIntPtr(memory, 0, NativeLibrary.GetExport(system, "_NSConcreteGlobalBlock"));
            Marshal.WriteInt32(memory, 8, 1 << 28);
            Marshal.WriteInt32(memory, 12, 0);
            Marshal.WriteIntPtr(memory, 16, Marshal.GetFunctionPointerForDelegate(callback));
            Marshal.WriteIntPtr(memory, 24, memory + 32);
            Marshal.WriteInt64(memory, 32, 0);
            Marshal.WriteInt64(memory, 40, 32);
            return memory;
        }

        internal static IDisposable? Listen(TrayIcon icon, Action click)
        {
            if (current != null) return null;
            var listener = new StatusClick(icon, click);
            var monitor = AddMonitor(objc_getClass("NSEvent"),
                sel_registerName("addLocalMonitorForEventsMatchingMask:handler:"), (1 << 1) | (1 << 2), block);
            if (monitor == 0) return null;
            listener.token = objc_retain(monitor);
            return current = listener;
        }

        private nint Button(nint evt)
        {
            if (!icon.IsVisible || (Send(evt, sel_registerName("modifierFlags")) & 0x1E0000) != 0) return 0;
            var window = Send(evt, sel_registerName("window"));
            var content = Send(window, sel_registerName("contentView"));
            if (content == 0) return 0;
            var point = GetPair(evt, sel_registerName("locationInWindow"));
            var parent = Send(content, sel_registerName("superview"));
            if (parent != 0) point = ConvertPoint(parent, sel_registerName("convertPoint:fromView:"), point, 0);
            for (var view = HitTest(content, sel_registerName("hitTest:"), point); view != 0;
                view = Send(view, sel_registerName("superview")))
            {
                if (Responds(view, sel_registerName("isKindOfClass:"), objc_getClass("NSStatusBarButton")) == 0) continue;
                var tip = Send(view, sel_registerName("toolTip"));
                return tip != 0 && Send(view, sel_registerName("window")) == window &&
                    Flag(view, sel_registerName("isEnabled")) != 0 && Send(view, sel_registerName("image")) != 0 &&
                    Marshal.PtrToStringUTF8(Send(tip, sel_registerName("UTF8String"))) == icon.ToolTipText &&
                    TrayIcon.GetIcons(Avalonia.Application.Current!) is [var only] && only == icon ? view : 0;
            }
            return 0;
        }

        private static nint Handle(nint _, nint evt)
        {
            if (current is not { } listener) return evt;
            try
            {
                var previous = listener.pressed;
                listener.pressed = 0;
                if (Send(evt, sel_registerName("type")) == 1)
                {
                    listener.pressed = listener.Button(evt);
                    if (listener.pressed != 0) return 0;
                }
                else if (previous != 0 && listener.Button(evt) == previous)
                {
                    listener.click();
                    return 0;
                }
            }
            catch (Exception) { listener.pressed = 0; } // Fall back to AppKit.
            return evt;
        }

        public void Dispose()
        {
            if (token == 0) return;
            current = null;
            SetNumber(objc_getClass("NSEvent"), sel_registerName("removeMonitor:"), token);
            objc_release(token);
            token = pressed = 0;
        }
    }
}
