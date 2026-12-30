using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;

namespace FlyPin.Desktop;

internal static partial class MacPointer
{
    // Closing the last key window can leave the hidden tray app in front.
    // Restore the previously active external window on ordinary copy or cancel.
    internal sealed class SelectionFocus : IDisposable
    {
        [DllImport(Obj, EntryPoint = "objc_msgSend")]
        private static extern byte Flag(nint instance, nint selector);
        [DllImport(Obj, EntryPoint = "objc_msgSend")]
        private static extern byte Activate(nint instance, nint selector, nuint options);

        private readonly nint source;
        private readonly int pid;
        private readonly uint window;
        private bool switched, ownedAtClose;

        private SelectionFocus(nint source, int pid, uint window)
        {
            this.source = objc_retain(source);
            this.pid = pid;
            this.window = window;
        }

        private static nint Front() => Send(Send(objc_getClass("NSWorkspace"),
            sel_registerName("sharedWorkspace")), sel_registerName("frontmostApplication"));
        private static int Pid(nint app) => GetInteger(app, sel_registerName("processIdentifier"));
        private static nint ApplicationHandle() => Send(objc_getClass("NSApplication"), sel_registerName("sharedApplication"));
        private static uint FrontWindow(int pid) => VisibleWindows().FirstOrDefault(row => row.Value.Pid == pid).Key;

        internal static SelectionFocus? Remember()
        {
            var app = Front();
            int pid = Pid(app);
            if (pid <= 0 || pid == Environment.ProcessId || Send(app, sel_registerName("activationPolicy")) != 0)
                return null;
            uint window = FrontWindow(pid);
            return window == 0 ? null : new SelectionFocus(app, pid, window);
        }

        internal void BeforeShow(Window picker)
        {
            ownedAtClose = false;
            if (switched || Pid(Front()) != pid || FrontWindow(pid) != window) return;
            picker.Deactivated += (_, _) =>
            {
                if (!ownedAtClose) switched = true;
            };
            picker.Closing += (_, e) =>
            {
                if (e.Cancel || switched || !picker.IsActive || Pid(Front()) != Environment.ProcessId) return;
                var native = NativeWindow(picker);
                ownedAtClose = native != 0 && Send(ApplicationHandle(), sel_registerName("keyWindow")) == native;
            };
        }

        internal void Restore()
        {
            if (!ownedAtClose || switched || Flag(source, sel_registerName("isTerminated")) != 0 ||
                Flag(source, sel_registerName("isHidden")) != 0 || FrontWindow(pid) != window) return;
            ownedAtClose = false;
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop &&
                desktop.Windows.Any(w => w.IsVisible && w.IsActive)) return;
            var app = ApplicationHandle();
            if (Send(app, sel_registerName("keyWindow")) != 0 || Send(app, sel_registerName("modalWindow")) != 0 ||
                Pid(Front()) != Environment.ProcessId) return;
            // Respect AppKit's decision. Never force activation or retry later.
            Activate(source, sel_registerName("activateWithOptions:"), 0);
        }

        public void Dispose() => objc_release(source);
    }
}
