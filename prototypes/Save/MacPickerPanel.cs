using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;

namespace FlyPin.Desktop;

internal static partial class MacPointer
{
    // The input fixture implements this partial method. Calls are omitted
    // entirely from normal builds.
    static partial void ObservePickerPanel(string step);
    internal static void PickerCommandStatus(string stage,uint key,int status) =>
        ObservePickerPanel($"{stage}({key})={status}");

    // ShowActivated only controls the first presentation of a normal NSWindow.
    // AppKit requires a non-activating NSPanel for subsequent mouse clicks.
    // Leave the Avalonia window, its delegate and its layout container intact.
    // Only the actual drawing/input view moves between the two content hosts.
    internal sealed class PickerPanel
    {
        private const nuint NonactivatingPanel = 1u << 7;
        private const nuint Buffered = 2;
        [DllImport(Obj,EntryPoint="objc_msgSend")]
        private static extern nint InitPanel(nint instance,nint selector,Bounds rect,nuint style,nuint backing,byte defer);
        [DllImport(Obj,EntryPoint="objc_msgSend")]
        private static extern void WithView(nint instance,nint selector,nint view);
        [DllImport(Obj,EntryPoint="objc_msgSend")]
        private static extern byte ReadFlag(nint instance,nint selector);

        // AvnView asks its panel to become key, even when the Avalonia
        // picker itself isn't focusable. Override eligibility on a new panel
        // class only. The view and all normal AppKit classes stay untouched.
        private static class PassivePanel
        {
            [DllImport(Obj)] private static extern nint objc_allocateClassPair(nint parent,string name,nuint extra);
            [DllImport(Obj)] private static extern void objc_registerClassPair(nint panel);
            [DllImport(Obj)] private static extern void objc_disposeClassPair(nint panel);
            [DllImport(Obj)] private static extern nint class_getInstanceMethod(nint type,nint selector);
            [DllImport(Obj)] private static extern nint method_getTypeEncoding(nint method);
            [DllImport(Obj)] private static extern byte class_addMethod(nint type,nint selector,nint method,nint encoding);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate byte Eligibility(nint self,nint command);
            // Registered ObjC classes and the callback they reference have
            // process lifetime. Keep the delegate rooted for all picker runs.
            private static readonly Eligibility Never = static (_,_) => 0;
            internal static readonly nint Type = Create();

            private static nint Create()
            {
                var parent = objc_getClass("NSPanel");
                if (parent == 0) return 0;
                var implementation = Marshal.GetFunctionPointerForDelegate(Never);
                var type = objc_allocateClassPair(parent,"FlyPinPassivePickerPanel",0);
                if (type == 0) return 0;
                foreach (string name in new[] { "canBecomeKeyWindow", "canBecomeMainWindow" })
                {
                    var selector = sel_registerName(name);
                    var inherited = class_getInstanceMethod(parent,selector);
                    // AppKit's BOOL encoding differs on Intel and Apple Silicon.
                    var encoding = inherited == 0 ? 0 : method_getTypeEncoding(inherited);
                    if (encoding == 0 || class_addMethod(type,selector,implementation,encoding) == 0)
                    {
                        objc_disposeClassPair(type);
                        return 0;
                    }
                }
                objc_registerClassPair(type);
                return type;
            }
        }

        private readonly FullscreenSource? source;
        private readonly nint original, container, drawing;
        private nint panel;

        private PickerPanel(FullscreenSource? source,nint original,nint container,nint drawing,nint panel)
        {
            this.source = source;
            // Avalonia can release the platform handle before the Closed event.
            this.original = objc_retain(original);
            this.container = objc_retain(container);
            this.drawing = objc_retain(drawing);
            this.panel = panel;
        }

        internal bool SourceIsCurrent => source == null || FullscreenTarget() == source;
        internal bool OwnsView => panel != 0 && Send(drawing,sel_registerName("window")) == panel &&
            ReadFlag(panel,sel_registerName("isVisible")) != 0;

        internal static PickerPanel? Attach(Window host,PixelRect display,FullscreenSource source) =>
            Mount(host,display,source);

        // The main picker owns keyboard focus. Its secondary views have
        // no external fullscreen source and must never become key windows.
        internal static PickerPanel? AttachMirror(Window host,PixelRect display) =>
            Mount(host,display,null);

        private static PickerPanel? Mount(Window host,PixelRect display,FullscreenSource? source)
        {
            ObservePickerPanel($"attach showActivated={host.ShowActivated} active={host.IsActive} top={host.Topmost}");
            if (host.ShowActivated || !host.Topmost || (source != null && FullscreenTarget() != source) ||
                host.TryGetPlatformHandle() is not IMacOSTopLevelPlatformHandle handle) return null;
            var original = handle.NSWindow;
            var view = handle.NSView;
            ObservePickerPanel("native handles");
            if (original == 0 || view == 0 || Send(view,sel_registerName("window")) != original) return null;
            var container = Send(view,sel_registerName("superview"));
            var root = Send(original,sel_registerName("contentView"));
            ObservePickerPanel("original hierarchy");
            if (container == 0 || root == 0 || Send(container,sel_registerName("window")) != original ||
                (container != root && Responds(container,sel_registerName("isDescendantOf:"),root) == 0)) return null;

            var frame = new Bounds {
                Origin = new Pair { X = display.X, Y = CGDisplayBounds(CGMainDisplayID()).Size.Y - display.Bottom },
                Size = new Pair { X = display.Width, Y = display.Height }
            };
            ObservePickerPanel($"panel class={PassivePanel.Type != 0}");
            if (PassivePanel.Type == 0) return null;
            var panel = InitPanel(Send(PassivePanel.Type,sel_registerName("alloc")),
                sel_registerName("initWithContentRect:styleMask:backing:defer:"),frame,NonactivatingPanel,Buffered,0);
            if (panel == 0) return null;
            var scope = new PickerPanel(source,original,container,view,panel);
            bool attached = false;
            try
            {
                SetFlag(panel,sel_registerName("setReleasedWhenClosed:"),0);
                if (ReadFlag(panel,sel_registerName("canBecomeKeyWindow")) != 0 ||
                    ReadFlag(panel,sel_registerName("canBecomeMainWindow")) != 0) return null;
                SetFlag(panel,sel_registerName("setHidesOnDeactivate:"),0);
                SetFlag(panel,sel_registerName("setBecomesKeyOnlyIfNeeded:"),1);
                SetFlag(panel,sel_registerName("setAcceptsMouseMovedEvents:"),1);
                SetFlag(panel,sel_registerName("setMovable:"),0);
                SetFlag(panel,sel_registerName("setHasShadow:"),0);
                SetWindowInteger(panel,sel_registerName("setCollectionBehavior:"),Auxiliary | MoveToActive);
                SetWindowInteger(panel,sel_registerName("setLevel:"),Send(original,sel_registerName("level")));
                SetFrame(panel,sel_registerName("setFrame:display:"),frame,0);
                var content = Send(panel,sel_registerName("contentView"));
                ObservePickerPanel($"created content={content!=0} current={scope.SourceIsCurrent}");
                if (content == 0 || !scope.SourceIsCurrent) return null;
                WithView(content,sel_registerName("addSubview:"),view);
                ObservePickerPanel("reparented");
                if (Send(view,sel_registerName("window")) != panel ||
                    Send(view,sel_registerName("superview")) != content) return null;
                SetFlag(view,sel_registerName("setNeedsDisplay:"),1);
                OrderFront(panel,sel_registerName("orderFrontRegardless"));
                ObservePickerPanel("ordered");
                if (ReadFlag(panel,sel_registerName("isVisible")) == 0) return null;
                WithView(original,sel_registerName("orderOut:"),0);
                attached = true;
                ObservePickerPanel("mounted");
                return scope;
            }
            finally { if (!attached) scope.Restore(showOriginal:true); }
        }

        internal void Restore(bool showOriginal)
        {
            var current = panel;
            if (current == 0) return;
            ObservePickerPanel($"restoring show={showOriginal}");
            panel = 0;
            try
            {
                if (Send(drawing,sel_registerName("window")) == current &&
                    Send(container,sel_registerName("window")) == original)
                {
                    WithView(container,sel_registerName("addSubview:"),drawing);
                    SetFlag(drawing,sel_registerName("setNeedsDisplay:"),1);
                }
                // Leaving fullscreen does not grant permission to steal focus.
                if (showOriginal && Send(drawing,sel_registerName("window")) == original)
                    OrderFront(original,sel_registerName("orderFrontRegardless"));
                WithView(current,sel_registerName("orderOut:"),0);
                OrderFront(current,sel_registerName("close"));
            }
            finally
            {
                objc_release(current);
                objc_release(drawing);
                objc_release(container);
                objc_release(original);
            }
        }
    }
}
