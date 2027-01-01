using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;

// Invoked only on an independent, non-input desktop created for this test.
// No clipboard APIs, desktop switching, screenshots, hotkeys or global input.
internal static class RecoveryDialogTest
{
    const string Recovery = "FlyPin · 资料恢复";
    const string Picker = "选择截图区域";
    static Process app;
    static StreamWriter log;
    static string desktop;
    static Stopwatch clock = Stopwatch.StartNew();
    delegate bool Callback(IntPtr h, IntPtr unused);
    [DllImport("user32.dll")] static extern bool EnumWindows(Callback callback, IntPtr unused);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder text, int size);
    [DllImport("user32.dll")] static extern IntPtr GetThreadDesktop(uint thread);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern bool GetUserObjectInformation(IntPtr h, int index, StringBuilder text, uint size, out uint actual);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern bool GetUserObjectInformation(IntPtr h, int index, out int flag, uint size, out uint actual);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern bool PostMessage(IntPtr h, int msg, int wParam, int lParam);

    static void Need(bool condition, string problem)
    {
        if (!condition) throw new InvalidOperationException(problem);
    }

    static void Note(string message)
    {
        log.WriteLine("{0}ms {1}", clock.ElapsedMilliseconds, message);
        log.Flush();
    }

    static string Guard(uint thread)
    {
        IntPtr handle = GetThreadDesktop(thread);
        int active;
        uint bytes;
        var name = new StringBuilder(256);
        Need(handle != IntPtr.Zero &&
             GetUserObjectInformation(handle, 2, name, 512, out bytes) &&
             name.ToString().StartsWith("FlyPin-session-") &&
             (desktop == null || desktop == name.ToString()) &&
             GetUserObjectInformation(handle, 6, out active, 4, out bytes) && active == 0,
             "Expected the private non-input desktop");
        return name.ToString();
    }

    static string Caption(IntPtr h)
    {
        int pid;
        var thread = GetWindowThreadProcessId(h, out pid);
        if (pid != app.Id || thread == 0 || !IsWindowVisible(h)) return "";
        Guard(thread);
        var text = new StringBuilder(256);
        GetWindowText(h, text, text.Capacity);
        return text.ToString();
    }

    static IntPtr Find(string title)
    {
        IntPtr result = IntPtr.Zero;
        Exception failure = null;
        EnumWindows(delegate(IntPtr h, IntPtr unused) {
            try { if (Caption(h) == title) result = h; }
            catch (Exception error) { failure = error; return false; }
            return true;
        }, IntPtr.Zero);
        if (failure != null) throw failure;
        return result;
    }

    static IntPtr WaitFor(string title)
    {
        for (int i = 0; i < 90; ++i)
        {
            Need(!app.HasExited, "Test program exited early");
            var h = Find(title);
            if (h != IntPtr.Zero)
            {
                Note("Window " + h + " " + title);
                Thread.Sleep(350);
                return h;
            }
            Thread.Sleep(80);
        }
        throw new TimeoutException(title);
    }

    static void Key(IntPtr h, string title, int key, int scan)
    {
        Guard(GetCurrentThreadId());
        Need(Caption(h) == title, "Wrong target for directed key");
        Need(PostMessage(h, 0x100, key, 1 | (scan << 16)), "Directed keydown failed");
        if (Caption(h) == title) PostMessage(h, 0x101, key, unchecked((int)0xC0000001) | (scan << 16));
        Note("Directed " + (key == 0x70 ? "F1" : "Escape") + " to " + h);
    }

    static void Buttons(IntPtr dialog, bool enabled)
    {
        var root = AutomationElement.FromHandle(dialog);
        Need(root.Current.ProcessId == app.Id, "Foreign automation root");
        var controls = root.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
        bool image = false, text = false;
        foreach (AutomationElement item in controls)
        {
            if (item.Current.Name == "截图并复制  F1") image = item.Current.IsEnabled == enabled;
            if (item.Current.Name == "复制详情") text = item.Current.IsEnabled == enabled;
        }
        Need(image && text, "Expected both actions enabled=" + enabled);
        Note("Recovery actions enabled=" + enabled);
    }

    static void ReturnTo(IntPtr dialog)
    {
        IntPtr picker = WaitFor(Picker);
        Need(picker != dialog, "Dialog replaced");
        Buttons(dialog, false);
        Key(picker, Picker, 0x1b, 1);
        for (int n = 0; n < 40 && Find(Picker) != IntPtr.Zero; ++n) Thread.Sleep(80);
        Need(Find(Picker) == IntPtr.Zero && Find(Recovery) == dialog, "Selection not cancelled");
        Thread.Sleep(250);
        Buttons(dialog, true);
    }

    [StructLayout(LayoutKind.Sequential)] struct Point { public int X, Y; }
    [DllImport("user32.dll")] static extern bool ScreenToClient(IntPtr h, ref Point p);
    [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpi);

    static AutomationElement Button(IntPtr h, string name)
    {
        var root = AutomationElement.FromHandle(h);
        Need(root.Current.ProcessId == app.Id, "Foreign UIA root");
        var test = new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
            new PropertyCondition(AutomationElement.NameProperty, name));
        for (int i=0; i<18; ++i) {
            var item = root.FindFirst(TreeScope.Descendants, test);
            if (item != null && item.Current.IsEnabled) return item;
            Thread.Sleep(95);
        }
        throw new TimeoutException("Button " + name);
    }

    // No cursor movement or global input. Both messages go to a known test HWND.
    static void RightClick(IntPtr h, string caption, AutomationElement button)
    {
        var box = button.Current.BoundingRectangle;
        var p = new Point { X = (int)(box.X+box.Width/2), Y = (int)(box.Y+box.Height/2) };
        Need(Caption(h) == caption && button.Current.ProcessId == app.Id &&
             ScreenToClient(h, ref p) && p.X > 0 && p.X < 10000 && p.Y > 0 && p.Y < 10000,
             "Unexpected test button location");
        int pos = (p.Y << 16) | p.X;
        Need(PostMessage(h,0x0204,2,pos) && PostMessage(h,0x0205,0,pos), "Cannot open test context menu");
        Note("Directed context request to " + h + " Save button at " + p.X + "," + p.Y);
        Thread.Sleep(450);
    }

    static AutomationElement QuickMenu()
    {
        var windows = new System.Collections.Generic.List<IntPtr>();
        EnumWindows(delegate(IntPtr h, IntPtr unused) {
            int pid;
            if (GetWindowThreadProcessId(h,out pid) != 0 && pid == app.Id && IsWindowVisible(h)) windows.Add(h);
            return true;
        }, IntPtr.Zero);
        foreach (var h in windows)
        {
            var name = Caption(h);
            var root = AutomationElement.FromHandle(h);
            Need(root.Current.ProcessId == app.Id, "Foreign menu");
            var menu = root.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem));
            Note("Test window " + h + " " + name + " menu count " + menu.Count);
            foreach (AutomationElement elem in menu)
            {
                string text = elem.Current.Name ?? "";
                Note("Menu " + text);
                if (text.StartsWith("快速保存") && !text.StartsWith("快速保存设置")) return elem;
            }
        }
        throw new InvalidOperationException("Quick save menu not found");
    }

    static void Quick(string exe)
    {
        SetThreadDpiAwarenessContext(new IntPtr(-4));
        const string main = "FlyPin  ·  保存图片";
        const string failed = "快速保存失败";
        string sample = Path.Combine(Path.GetDirectoryName(exe), "sample.png");
        var start = new ProcessStartInfo(exe, "\""+sample+"\"") {
            UseShellExecute=false, WorkingDirectory=Path.GetDirectoryName(exe)
        };
        app = Process.Start(start);
        Note("PID " + app.Id);
        var editor = WaitFor(main);
        RightClick(editor, main, Button(editor,"保存"));
        var menu = QuickMenu();
        Need(menu.Current.ProcessId == app.Id && menu.Current.IsEnabled, "Unexpected menu owner");
        object command;
        if (menu.TryGetCurrentPattern(InvokePattern.Pattern, out command))
            ((InvokePattern)command).Invoke();
        else throw new InvalidOperationException("Quick save command not invokable");
        var dialog = WaitFor(failed);
        var tree = AutomationElement.FromHandle(dialog);
        var detail = tree.FindFirst(TreeScope.Descendants, new PropertyCondition(
            AutomationElement.NameProperty, "保存路径指向已有文件，请改用文件夹。\n" + sample));
        Need(detail != null && Button(dialog, "更改设置并重试") != null, "Expected a path collision");
        Note("PASS quick-save error, destination is an existing test file");
        Key(dialog, failed, 0x70, 0x3b);
        var picker = WaitFor(Picker);
        Need(Caption(dialog) == failed && dialog != picker, "Error window hidden");
        Key(picker, Picker, 0x1b, 1);
        for (int i=0; i<40 && Find(Picker) != IntPtr.Zero; ++i) Thread.Sleep(75);
        Need(Find(Picker) == IntPtr.Zero && Find(failed) == dialog, "Error not restored");
        Thread.Sleep(200);
        var cancel = Button(dialog, "取消");
        Need(Button(dialog,"重试") != null, "Retry not available");
        ((InvokePattern)cancel.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        Thread.Sleep(300);
        Need(Find(failed) == IntPtr.Zero && Find(main) == editor && Button(editor,"保存") != null,
             "Editor not restored");
        Note("PASS quick-error F1, cancellation, retry enabled, cancel returned to editor");
        app.Refresh();
        Note("Peak working set " + app.PeakWorkingSet64);
        Need(Caption(editor) == main && PostMessage(editor, 0x0010, 0, 0), "Cannot close test window");
        Need(app.WaitForExit(4500) && app.ExitCode == 0, "Editor did not exit normally");
        Note("PASS editor closed normally");
    }

    static void Run(string exe, string mode)
    {
        desktop = Guard(GetCurrentThreadId());
        Note("Non-input desktop UOI_IO=0 " + desktop);
        if (mode == "quick") { Quick(exe); return; }
        var start = new ProcessStartInfo(exe) { UseShellExecute=false, WorkingDirectory=Path.GetDirectoryName(exe) };
        app = Process.Start(start);
        Note("PID " + app.Id);
        var dialog = WaitFor(Recovery);
        Buttons(dialog, true);
        Need(Find(Picker) == IntPtr.Zero, "Unexpected initial picker");
        if (mode != "ipc")
        {
            Key(dialog, Recovery, 0x70, 0x3b);
            ReturnTo(dialog);
            Note("PASS F1 -> picker -> Escape -> same recovery window");
        }
        if (mode != "key")
        {
            Guard(GetCurrentThreadId());
            Need(Caption(dialog) == Recovery, "Missing recovery window");
            start.Arguments = "--capture-copy";
            using (var forward = Process.Start(start))
            {
                Need(forward.WaitForExit(6000) && forward.ExitCode == 0, "Second process failed to forward");
                Note("Forwarded --capture-copy from second PID " + forward.Id);
            }
            ReturnTo(dialog);
            Note("PASS second launch -> picker -> Escape -> same recovery window");
        }
        app.Refresh();
        Note("Peak working set " + app.PeakWorkingSet64);
        Key(dialog, Recovery, 0x1b, 1);
        Need(app.WaitForExit(4500) && app.ExitCode == 0, "Recovery application did not exit normally");
        Note("PASS recovery window closed normally");
    }

    [MTAThread] static int Main(string[] args)
    {
        using (log = new StreamWriter(args[1], false, new UTF8Encoding(false)))
        {
            try { Run(args[0], args[2]); return 0; }
            catch (Exception error) { Note(error.ToString()); return 1; }
            finally
            {
                if (app != null && !app.HasExited)
                {
                    Note("Stopping own isolated test copy only");
                    app.Kill();
                    app.WaitForExit(2500);
                }
            }
        }
    }
}
