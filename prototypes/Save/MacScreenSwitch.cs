using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Input;

namespace FlyPin.Desktop;

internal static partial class MacPointer
{
    // AppKit can consume Control-Tab as native focus navigation before it
    // reaches Avalonia. Route just this chord through the existing picker
    // handlers. Leave Tab shape selection and Command-Tab to their owners.
    internal sealed class ScreenSwitch : IDisposable
    {
        [DllImport(Obj, EntryPoint="objc_msgSend")]
        private static extern nint AddMonitor(nint target,nint selector,nuint mask,nint block);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate nint Handler(nint block,nint evt);
        private static readonly Handler callback = Handle;
        private static readonly nint block = StatusClick.CreateBlock(callback);
        private static ScreenSwitch? current;
        private readonly Window host;
        private nint token;

        private ScreenSwitch(Window host,nint token)
        {
            this.host = host;
            this.token = objc_retain(token);
        }

        internal static IDisposable? Listen(Window host)
        {
            if (current != null) return null;
            var token = AddMonitor(objc_getClass("NSEvent"),
                sel_registerName("addLocalMonitorForEventsMatchingMask:handler:"),1<<10,block);
            return token == 0 ? null : current = new ScreenSwitch(host,token);
        }

        private static nint Handle(nint _,nint evt)
        {
            if (current?.host is not { IsVisible:true,IsActive:true,IsEnabled:true } host) return evt;
            try
            {
                if ((Send(evt,sel_registerName("keyCode")) & 0xffff) != 48) return evt;
                var flags = Send(evt,sel_registerName("modifierFlags")) & 0x1e0000;
                if (flags is not (0x40000 or 0x60000)) return evt;
                var window = NativeWindow(host);
                var app = Send(objc_getClass("NSApplication"),sel_registerName("sharedApplication"));
                var target = Send(evt,sel_registerName("window"));
                if (window == 0 || Send(app,sel_registerName("keyWindow")) != window ||
                    target != 0 && target != window) return evt;
                var key = new KeyEventArgs {
                    RoutedEvent=InputElement.KeyDownEvent,Key=Key.Tab,
                    KeyModifiers=flags == 0x40000 ? KeyModifiers.Control : KeyModifiers.Control | KeyModifiers.Shift
                };
                host.RaiseEvent(key);
                return key.Handled ? 0 : evt;
            }
            catch (Exception) { return evt; }
        }

        public void Dispose()
        {
            if (token == 0) return;
            current = null;
            SetNumber(objc_getClass("NSEvent"),sel_registerName("removeMonitor:"),token);
            objc_release(token);
            token = 0;
        }
    }
}
