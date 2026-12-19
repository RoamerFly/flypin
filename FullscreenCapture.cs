using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal partial class Workbench
{
    // Compare the client area as well: a maximized window's resize frame can
    // extend beyond the monitor even though its content isn't fullscreen.
    [DllImport("user32")] static extern bool GetClientRect(IntPtr hwnd, out Desktop.Rect rect);
    [DllImport("user32")] static extern bool ClientToScreen(IntPtr hwnd, ref Point point);
    bool KeepFullscreenFocus()
    {
        var window = GetForegroundWindow();
        if (!Fullscreen() || window == IntPtr.Zero) return false;
        Desktop.Rect client;
        var origin = Point.Empty;
        if (!GetClientRect(window, out client) || !ClientToScreen(window, ref origin)) return false;
        return new Rectangle(origin, new Size(client.R,client.B)).Contains(Screen.FromHandle(window).Bounds);
    }

    [DllImport("user32")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int height, uint flags);
    static void RaiseWithoutFocus(Form window)
    {
        // HWND_TOPMOST, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE | SWP_SHOWWINDOW
        SetWindowPos(window.Handle, new IntPtr(-1), 0, 0, 0, 0, 0x53);
    }
}

internal partial class Selector
{
    internal bool Passive { get; private set; }
    internal void KeepFocusOnSource()
    {
        sourceWindow = GetForegroundWindow();
        Passive = true;
        SetStyle(ControlStyles.Selectable, false);
    }
    protected override bool ShowWithoutActivation { get { return Passive; } }
    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            if (Passive) p.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE
            return p;
        }
    }

    // Only route selection commands while the original fullscreen window has
    // focus. Windows hotkeys alone still forward key-up (Chrome exits on Esc up).
    const int OverlayCommand = 0x8000 + 210;
    delegate IntPtr ShortcutProc(int code,IntPtr message,IntPtr data);
    [DllImport("user32")] static extern IntPtr SetWindowsHookEx(int kind,ShortcutProc callback,IntPtr module,uint thread);
    [DllImport("user32")] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32")] static extern IntPtr CallNextHookEx(IntPtr hook,int code,IntPtr message,IntPtr data);
    [DllImport("user32")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] static extern bool PostMessage(IntPtr h,int message,IntPtr key,IntPtr data);
    [DllImport("kernel32")] static extern IntPtr GetModuleHandle(string name);
    ShortcutProc shortcutProc;
    IntPtr shortcutHook, sourceWindow;
    readonly System.Collections.Generic.HashSet<Keys> pressedShortcuts = new System.Collections.Generic.HashSet<Keys>();

    static bool OverlayShortcut(Keys key)
    {
        switch (key)
        {
            case Keys.Escape: case Keys.Enter: case Keys.Control|Keys.C: case Keys.Control|Keys.S:
            case Keys.Control|Keys.T: case Keys.Shift|Keys.C: case Keys.Control|Keys.Shift|Keys.S:
            case Keys.Control|Keys.A: case Keys.Control|Keys.P: case Keys.Control|Keys.Z:
            case Keys.Control|Keys.Y: case Keys.Control|Keys.Shift|Keys.Z:
            case Keys.Space: case Keys.L: case Keys.G: case Keys.F2: case Keys.F5:
            case Keys.Tab: case Keys.M: case Keys.W: case Keys.A: case Keys.S: case Keys.D:
            case Keys.R: case Keys.Shift|Keys.R: case Keys.C: case Keys.Oemtilde:
            case Keys.Oemcomma: case Keys.OemPeriod: case Keys.Delete: case Keys.Back:
                return true;
        }
        var vk=key & Keys.KeyCode;
        return vk>=Keys.Left && vk<=Keys.Down && (key & Keys.Alt)==0;
    }

    IntPtr RouteShortcut(int code,IntPtr message,IntPtr data)
    {
        if (code>=0 && GetForegroundWindow()==sourceWindow && (message==(IntPtr)0x100 || message==(IntPtr)0x101))
        {
            var vk=(Keys)Marshal.ReadInt32(data);
            if (message==(IntPtr)0x101)
            {
                if (pressedShortcuts.Remove(vk))
                {
                    // Finish on release, before tearing down the temporary handler.
                    if (vk==Keys.Escape || vk==Keys.Enter || vk==Keys.F5)
                        PostMessage(Handle,OverlayCommand,(IntPtr)vk,(IntPtr)1);
                    return (IntPtr)1;
                }
            }
            else
            {
                var key=vk | ModifierKeys;
                if (key!=LocalCaptureKey && OverlayShortcut(key))
                {
                    bool first=pressedShortcuts.Add(vk);
                    if (vk!=Keys.Escape && vk!=Keys.Enter && (first || vk>=Keys.Left && vk<=Keys.Down))
                        PostMessage(Handle,OverlayCommand,(IntPtr)key,IntPtr.Zero);
                    return (IntPtr)1;
                }
            }
        }
        return CallNextHookEx(shortcutHook,code,message,data);
    }

    void UpdateOverlayKeys(bool enable)
    {
        if (!Passive || enable==(shortcutHook!=IntPtr.Zero)) return;
        if (enable)
        {
            shortcutProc=RouteShortcut;
            shortcutHook=SetWindowsHookEx(13,shortcutProc,GetModuleHandle(null),0);
        }
        else
        {
            UnhookWindowsHookEx(shortcutHook);
            shortcutHook=IntPtr.Zero;
            pressedShortcuts.Clear();
        }
    }
    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        UpdateOverlayKeys(Visible && Enabled);
    }
    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        UpdateOverlayKeys(Visible && Enabled);
    }
    protected override void OnHandleDestroyed(EventArgs e)
    {
        UpdateOverlayKeys(false);
        base.OnHandleDestroyed(e);
    }
    protected override void WndProc(ref Message m)
    {
        if (Passive && m.Msg==0x21) { m.Result=(IntPtr)3; return; } // MA_NOACTIVATE
        if (Passive && m.Msg==OverlayCommand)
        {
            if (Visible && Enabled && GetForegroundWindow()==sourceWindow)
            {
                var key=(Keys)m.WParam.ToInt32();
                var msg=Message.Create(Handle,0x100,(IntPtr)(key & Keys.KeyCode),IntPtr.Zero);
                if (key==Keys.F5 && m.LParam!=IntPtr.Zero) OnKeyUp(new KeyEventArgs(key));
                else if (!ProcessCmdKey(ref msg,key)) OnKeyDown(new KeyEventArgs(key));
            }
            return;
        }
        base.WndProc(ref m);
    }
}

internal partial class Canvas
{
    internal void PassiveCapture() { SetStyle(ControlStyles.Selectable,false); }
}
