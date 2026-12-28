using System;
using System.Diagnostics;
using System.ComponentModel;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
#if !NET10_0_OR_GREATER
using System.Windows.Forms;
#endif

// Apply to our own top-level windows, including native dialogs created on a FlyPin UI thread.
internal static class CapturePrivacy
{
    internal const uint ExcludeFromCapture = 0x11;
    [DllImport("user32", SetLastError = true)]
    static extern bool SetWindowDisplayAffinity(IntPtr window, uint affinity);
    [DllImport("user32")] static extern bool GetWindowDisplayAffinity(IntPtr window, out uint affinity);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32")] static extern IntPtr GetAncestor(IntPtr window, uint flags);
    delegate bool WindowVisitor(IntPtr window, IntPtr data);
    [DllImport("user32")] static extern bool EnumWindows(WindowVisitor visitor, IntPtr data);
    delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32", SetLastError=true)] static extern IntPtr SetWindowsHookEx(int kind, HookProc callback, IntPtr module, uint thread);
    [DllImport("user32")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32")] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("kernel32")] static extern uint GetCurrentThreadId();
    [DllImport("kernel32")] static extern uint GetCurrentProcessId();
    [StructLayout(LayoutKind.Sequential)]
    struct CallMessage { public IntPtr result, lParam, wParam; public uint message; public IntPtr window; }
    static readonly uint processId = GetCurrentProcessId();
    static readonly HookProc callback = BeforeWindowMessage;
    static readonly Dictionary<uint,IntPtr> hooks = new Dictionary<uint,IntPtr>();
    [ThreadStatic] static IntPtr threadHook;
    [ThreadStatic] static bool applying;
    static bool enabled;
#if NET10_0_OR_GREATER
    internal static string? LastHookError;
#else
    internal static string LastHookError;
#endif

    static CapturePrivacy()
    {
#if !NET10_0_OR_GREATER
        Application.ThreadExit += (s,e) => {
            lock(hooks) {
                if(threadHook!=IntPtr.Zero)UnhookWindowsHookEx(threadHook);
                hooks.Remove(GetCurrentThreadId());threadHook=IntPtr.Zero;
            }
        };
#endif
        // Standalone tools can pump DoEvents without Application.Run. Release
        // their hooks before CLR teardown can invalidate a managed callback.
        AppDomain.CurrentDomain.ProcessExit += (s,e) => {
            lock(hooks) {
                foreach(var hook in hooks.Values)UnhookWindowsHookEx(hook);
                hooks.Clear();
            }
        };
    }

    internal static bool Enabled
    {
        get { return enabled; }
        set {
            enabled = value;
            // Include hidden/owned windows so showing an existing dialog cannot
            // retain the previous setting. Other processes are never changed.
            EnumWindows((window, data) => { Apply(window); return true; }, IntPtr.Zero);
        }
    }

    internal static void InstallForCurrentThread()
    {
        if (threadHook != IntPtr.Zero) return;
        // Native common dialogs and tooltips do not inherit our Form base class.
        // Their modal message loops still run on this UI thread.
        // Run after the receiving WndProc: querying a partially initialized HWND
        // during WM_CREATE can reenter native window initialization on Server.
        threadHook = SetWindowsHookEx(12, callback, IntPtr.Zero, GetCurrentThreadId());
        if (threadHook == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        lock(hooks)hooks[GetCurrentThreadId()]=threadHook;
    }

    static IntPtr BeforeWindowMessage(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && !applying)
        {
            // A managed exception must never cross an unmanaged hook boundary.
            try {
                var message = Marshal.PtrToStructure<CallMessage>(lParam);
                if (message.message == 1 || message.message == 0x18 || message.message == 0x46)
                    Apply(message.window);
            }
            catch(Exception ex) { LastHookError=ex.GetType().Name+": "+ex.Message; }
        }
        return CallNextHookEx(threadHook, code, wParam, lParam);
    }

    internal static bool Apply(IntPtr window)
    {
        if (window == IntPtr.Zero || applying) return false;
        applying = true;
        try {
            if (GetAncestor(window, 2) != window) return false;
            uint owner;
            GetWindowThreadProcessId(window, out owner);
            if (owner != processId) return false;
            uint current, desired = enabled ? ExcludeFromCapture : 0;
            if (GetWindowDisplayAffinity(window, out current) && current == desired) return true;
            bool ok = SetWindowDisplayAffinity(window, desired);
            if (!ok) Trace.WriteLine("FlyPin capture exclusion failed: " + Marshal.GetLastWin32Error());
            return ok;
        }
        finally { applying = false; }
    }

#if !NET10_0_OR_GREATER
    static readonly ConditionalWeakTable<ToolStripDropDown, object> menus =
        new ConditionalWeakTable<ToolStripDropDown, object>();

    internal static void ProtectMenu(ToolStripDropDown menu)
    {
        menus.GetValue(menu, m => {
            m.HandleCreated += (s, e) => Apply(m.Handle);
            m.Opening += (s, e) => {
                Apply(m.Handle);
                foreach (ToolStripItem item in m.Items) ProtectSubmenu(item);
            };
            m.ItemAdded += (s, e) => ProtectSubmenu(e.Item);
            return new object();
        });
        if (menu.IsHandleCreated) Apply(menu.Handle);
        foreach (ToolStripItem item in menu.Items) ProtectSubmenu(item);
    }

    static void ProtectSubmenu(ToolStripItem item)
    {
        var parent = item as ToolStripDropDownItem;
        // Track empty dropdowns too: menu Opening handlers can populate them later.
        if (parent != null) ProtectMenu(parent.DropDown);
    }
#endif
}

#if !NET10_0_OR_GREATER
internal class CapturePrivateForm : Form
{
    internal CapturePrivateForm() { CapturePrivacy.InstallForCurrentThread(); }
    protected override void OnHandleCreated(EventArgs e)
    {
        CapturePrivacy.Apply(Handle);
        base.OnHandleCreated(e);
    }
}

internal sealed class CapturePrivateMenu : ContextMenuStrip
{
    internal CapturePrivateMenu() { CapturePrivacy.ProtectMenu(this); }
}
#endif
