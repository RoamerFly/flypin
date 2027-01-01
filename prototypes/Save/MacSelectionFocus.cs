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

        [DllImport(Services)] private static extern int AXUIElementPerformAction(nint item,nint action);
        [DllImport(Services)] private static extern int AXUIElementSetAttributeValue(nint item,nint name,nint value);
        [DllImport(Foundation)] private static extern byte CFEqual(nint first,nint second);
        [DllImport(Foundation)] private static extern nuint CFArrayGetTypeID();

        // AX windows have no public Quartz ID. Require the original ID and a
        // single exact frame in both lists. Never choose by title or z-order.
        private static PixelRect? UniqueFrame(LiveSource target)
        {
            if (target.Pid<=0 || target.Pid==Environment.ProcessId || CGPreflightScreenCaptureAccess()==0 ||
                !VisibleWindows().TryGetValue(target.Id,out var current) ||
                current!=(target.Pid,target.Width,target.Height)) return null;
            var windows=new Dictionary<int,SnapWindow>();
            if (WindowBoxes(windows).Count>=SnapBox.Limit) return null;
            var owned=windows.Values.Where(w=>w.ProcessId==target.Pid).ToArray();
            foreach (var w in owned)
                if (w.Handle==(nint)target.Id && owned.Count(other=>other.Bounds==w.Bounds)==1)
                    return w.Bounds;
            return null;
        }

        [System.Diagnostics.Conditional("FLYPIN_AX_TRACE")]
        private static void TraceSelection(string value) => Console.WriteLine("AX select "+value);

        private static bool SelectWindow(LiveSource target,PixelRect frame,bool raise)
        {
            if (!CanReadControls()) return false;
            var app=AXUIElementCreateApplication(target.Pid);
            if (app==0) return false;
            try
            {
                using var tree=new AxTree();
                if (AXUIElementSetMessagingTimeout(app,.15f)!=0 ||
                    AXUIElementCopyAttributeValue(app,tree.Key("AXWindows"),out var windows)!=0 || windows==0) return false;
                try
                {
                    if (CFGetTypeID(windows)!=CFArrayGetTypeID()) return false;
                    nint count=CFArrayGetCount(windows),match=0;
                    var elapsed=System.Diagnostics.Stopwatch.StartNew();
                    for (int i=0;i<count;i++)
                    {
                        var w=CFArrayGetValueAtIndex(windows,i);
                        if (w==0 || CFGetTypeID(w)!=AXUIElementGetTypeID() || elapsed.ElapsedMilliseconds>250 ||
                            tree.BoundsFor(w) is not PixelRect bounds) return false;
                        TraceSelection($"frame {bounds} target {frame}");
                        if (bounds!=frame) continue;
                        if (match!=0) return false;
                        match=w;
                    }
                    if (match==0 || UniqueFrame(target)!=frame) return false;
                    if (raise)
                    {
                        // An inactive app need not have a focused window. Select
                        // the main window first, then verify focus after activation.
                        int raised=AXUIElementPerformAction(match,tree.Key("AXRaise"));
                        TraceSelection($"raise {raised}");
                        if (raised!=0 || UniqueFrame(target)!=frame) return false;
                        nint library=NativeLibrary.Load(Foundation);
                        try
                        {
                            var yes=Marshal.ReadIntPtr(NativeLibrary.GetExport(library,"kCFBooleanTrue"));
                            int result=AXUIElementSetAttributeValue(match,tree.Key("AXMain"),yes);
                            TraceSelection($"main {result} front={FrontWindow(target.Pid)}");
                        }
                        finally { NativeLibrary.Free(library); }
                    }
                    int status=AXUIElementCopyAttributeValue(app,tree.Key(raise ? "AXMainWindow" : "AXFocusedWindow"),out var focused);
                    TraceSelection($"selected {status} match={focused!=0 && CFEqual(focused,match)!=0}");
                    if (status!=0 || focused==0) return false;
                    try { return CFEqual(focused,match)!=0 && UniqueFrame(target)==frame; }
                    finally { CFRelease(focused); }
                }
                finally { CFRelease(windows); }
            }
            catch (IOException) { return false; }
            finally { CFRelease(app); }
        }

        internal static async Task<bool> ReturnToLive(LiveSource target)
        {
            var single=target.IsOnlyVisibleWindow();
            PixelRect? frame=single ? null : UniqueFrame(target);
            TraceSelection($"single={single} bounds={frame}");
            if (!single && frame==null) return false;
            var app=RunningApp(objc_getClass("NSRunningApplication"),
                sel_registerName("runningApplicationWithProcessIdentifier:"),target.Pid);
            if (app==0 || Pid(app)!=target.Pid || Flag(app,sel_registerName("isTerminated"))!=0 ||
                Flag(app,sel_registerName("isHidden"))!=0) return false;
            if (frame is PixelRect bounds)
            {
                // Inactive applications can retain their old stacking order
                // until activation even after AX confirms the new main window.
                if (!SelectWindow(target,bounds,true)) return false;
            }
            else if (!target.IsOnlyVisibleWindow()) return false;
            if (Pid(Front())!=target.Pid && Activate(app,sel_registerName("activateWithOptions:"),0)==0)
                return false;
            // Only observe the result. Never steal focus back on a later timer.
            for (int i=0;i<10 && Pid(Front())!=target.Pid;i++) await Task.Delay(40);
            if (Pid(Front())!=target.Pid) return false;
            if (frame is not PixelRect exact) return target.IsOnlyVisibleWindow();
            for (int i=0;i<8 && FrontWindow(target.Pid)!=target.Id;i++)
            {
                if (Pid(Front())!=target.Pid || UniqueFrame(target)!=exact) return false;
                await Task.Delay(20);
            }
            return Pid(Front())==target.Pid && FrontWindow(target.Pid)==target.Id &&
                SelectWindow(target,exact,false);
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
