using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;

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
        private readonly QuestionWindow? question;
        private bool switched, ownedAtClose;

        private SelectionFocus(nint source, int pid, uint window, QuestionWindow? question)
        {
            this.source = objc_retain(source);
            this.pid = pid;
            this.window = window;
            this.question = question;
            if (question != null)
            {
                // AppKit can give the key window back to the open question
                // after the selector closes. Yield to any real user input.
                question.AddHandler(InputElement.PointerPressedEvent, UserInput, RoutingStrategies.Tunnel, true);
                question.AddHandler(InputElement.KeyDownEvent, UserInput, RoutingStrategies.Tunnel, true);
                question.AddHandler(InputElement.TextInputEvent, UserInput, RoutingStrategies.Tunnel, true);
            }
        }

        private void UserInput(object? sender, RoutedEventArgs e) => switched = true;

        private static nint Front() => Send(Send(objc_getClass("NSWorkspace"),
            sel_registerName("sharedWorkspace")), sel_registerName("frontmostApplication"));
        private static int Pid(nint app) => GetInteger(app, sel_registerName("processIdentifier"));
        private static nint ApplicationHandle() => Send(objc_getClass("NSApplication"), sel_registerName("sharedApplication"));
        private static uint FrontWindow(int pid) => VisibleWindows().FirstOrDefault(row => row.Value.Pid == pid).Key;

        [DllImport(Obj, EntryPoint = "objc_msgSend")]
        private static extern nint RunningApp(nint cls,nint selector,int pid);

        internal static async Task<bool> ReturnToLive(LiveSource target)
        {
            if (!target.IsOnlyVisibleWindow()) return false;
            var app=RunningApp(objc_getClass("NSRunningApplication"),
                sel_registerName("runningApplicationWithProcessIdentifier:"),target.Pid);
            if (app==0 || Pid(app)!=target.Pid || Flag(app,sel_registerName("isTerminated"))!=0 ||
                Flag(app,sel_registerName("isHidden"))!=0 || Activate(app,sel_registerName("activateWithOptions:"),0)==0)
                return false;
            // Only observe the result. Never steal focus back on a later timer.
            for (int i=0;i<10 && Pid(Front())!=target.Pid;i++) await Task.Delay(40);
            return Pid(Front())==target.Pid && target.IsOnlyVisibleWindow();
        }

        internal static SelectionFocus? Remember(QuestionWindow? question = null)
        {
            var app = Front();
            int pid = Pid(app);
            if (pid <= 0 || pid == Environment.ProcessId || Send(app, sel_registerName("activationPolicy")) != 0)
                return null;
            uint window = FrontWindow(pid);
            return window == 0 ? null : new SelectionFocus(app, pid, window, question);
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
                if (e.Cancel || switched || !picker.IsActive || Pid(Front()) != Environment.ProcessId ||
                    question != null && (!question.IsVisible || question.IsActive)) return;
                var native = NativeWindow(picker);
                ownedAtClose = native != 0 && Send(ApplicationHandle(), sel_registerName("keyWindow")) == native;
            };
        }

        internal void Restore()
        {
            if (!ownedAtClose || switched || Flag(source, sel_registerName("isTerminated")) != 0 ||
                Flag(source, sel_registerName("isHidden")) != 0 || FrontWindow(pid) != window) return;
            ownedAtClose = false;
            if (question is { IsVisible:false }) return;
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop &&
                desktop.Windows.Any(w => w != question && w.IsVisible && w.IsActive)) return;
            var app = ApplicationHandle();
            var key = Send(app, sel_registerName("keyWindow"));
            if (key != 0 && (question == null || key != NativeWindow(question)) ||
                Send(app, sel_registerName("modalWindow")) != 0 ||
                Pid(Front()) != Environment.ProcessId) return;
            // Respect AppKit's decision. Never force activation or retry later.
            Activate(source, sel_registerName("activateWithOptions:"), 0);
        }

        public void Dispose()
        {
            if (question != null)
            {
                question.RemoveHandler(InputElement.PointerPressedEvent, UserInput);
                question.RemoveHandler(InputElement.KeyDownEvent, UserInput);
                question.RemoveHandler(InputElement.TextInputEvent, UserInput);
            }
            objc_release(source);
        }
    }
}
