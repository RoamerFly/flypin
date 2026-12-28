using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;

namespace FlyPin.Desktop;

// Front to back at each level. X11 also carries client IDs for matching accessibility bounds.
internal readonly record struct SnapBox(int Parent, PixelRect Rect)
{
    internal const int Limit = 2048;
}

internal static partial class DesktopCapture
{
    [DllImport("user32", EntryPoint="GetWindowLongPtrW")]
    private static extern nint SnapStyle(nint window, int index);
    [DllImport("user32")] private static extern nint GetWindow(nint parent, uint command);
    [DllImport("dwmapi", EntryPoint="DwmGetWindowAttribute")]
    private static extern int FrameBounds(nint window, int key, out WinBounds rect, int size);

    internal static List<SnapBox> WindowsBoxes(Dictionary<int,SnapWindow>? windows = null)
    {
        var result = new List<SnapBox>();
        var seen = new HashSet<nint>();
        var elapsed = Stopwatch.StartNew();
        bool Room() => seen.Count < SnapBox.Limit && elapsed.ElapsedMilliseconds < 160;
        void Add(nint handle, int parent, int depth)
        {
            if (!seen.Add(handle) || !IsWindowVisible(handle) || IsIconic(handle)) return;
            var style = (long)SnapStyle(handle, -20);
            if ((style & 0x20) != 0 && (parent >= 0 || (style & 0x8080000) != 0)) return;
            if (parent < 0 && DwmGetWindowAttribute(handle,14,out int hidden,4) == 0 && hidden != 0) return;
            WinBounds r;
            if ((parent >= 0 || FrameBounds(handle,9,out r,16) != 0) && !GetWindowRect(handle,out r)) return;
            if (r.Right - r.Left < 2 || r.Bottom - r.Top < 2) return;
            int index = result.Count;
            result.Add(new(parent, new(r.Left,r.Top,r.Right-r.Left,r.Bottom-r.Top)));
            if (parent < 0 && windows != null)
            {
                var thread = GetWindowThreadProcessId(handle,out uint pid);
                if (thread != 0) windows[index] = new SnapWindow(handle,pid,result[index].Rect,thread);
            }
            if (depth >= 24) return;
            for (nint child = GetWindow(handle,5); child != 0 && Room(); child = GetWindow(child,2))
            {
                if (seen.Contains(child)) break;
                Add(child,index,depth+1);
            }
        }
        EnumWindows((window,_) => { Add(window,-1,0); return Room(); },0);
        return result;
    }

    // X errors, including a window disappearing during traversal, stay in the
    // disposable helper. Never replace the UI process's Xlib error handler.
    internal static int RunSnapWorker()
    {
        if (!OperatingSystem.IsLinux() || UsesPortal || !Console.IsOutputRedirected) return 2;
        var d = XOpenDisplay(0);
        if (d == 0) return 2;
        XSetErrorHandler(OnError);
        try
        {
            using var output = new BinaryWriter(Console.OpenStandardOutput());
            // X11 client identity is independent of accessibility permission.
            var pidAtom = XInternAtom(d,"_NET_WM_PID",1);
            int count = 0, visited = 0;
            var elapsed = Stopwatch.StartNew();
            void Walk(nint window, int parent, int x, int y, int depth)
            {
                if (depth > 24 || XQueryTree(d,window,out _,out _,out var children,out var n) == 0) return;
                try
                {
                    for (int i = (int)n-1; i >= 0 && visited++ < SnapBox.Limit && elapsed.ElapsedMilliseconds < 180; i--)
                    {
                        var child = Marshal.ReadIntPtr(children,i*IntPtr.Size);
                        if (XGetWindowAttributes(d,child,out var item) == 0 || item.Class != 1 ||
                            item.MapState != 2 || item.Width < 2 || item.Height < 2) continue;
                        int left = x + item.X + item.Border, top = y + item.Y + item.Border;
                        output.Write(parent);
                        output.Write(left);
                        output.Write(top);
                        output.Write(item.Width);
                        output.Write(item.Height);
                        output.Write((long)child);
                        // Reparenting window managers put the client inside a decoration frame.
                        output.Write(depth <= 3 ? X11Owner(d,child,pidAtom) : 0u);
                        Walk(child,count++,left,top,depth+1);
                    }
                }
                finally { if (children != 0) XFree(children); }
            }
            Walk(XDefaultRootWindow(d),-1,0,0,0);
            return 0;
        }
        finally { XCloseDisplay(d); }
    }

    internal static async Task<List<SnapBox>> X11Boxes(Dictionary<int,SnapWindow> windows,CancellationToken token,nint exclude = 0)
    {
        var exe = Environment.ProcessPath ?? throw new IOException();
        var start = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        if (Path.GetFileNameWithoutExtension(exe) == "dotnet") start.ArgumentList.Add(typeof(Program).Assembly.Location);
        start.ArgumentList.Add("--snap-boxes");
        using var worker = Process.Start(start) ?? throw new IOException();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(900);
        try
        {
            using var buffer = new MemoryStream();
            await worker.StandardOutput.BaseStream.CopyToAsync(buffer, timeout.Token);
            await worker.WaitForExitAsync(timeout.Token);
            if (worker.ExitCode != 0 || buffer.Length > SnapBox.Limit * 32 || buffer.Length % 32 != 0) return [];
            buffer.Position = 0;
            using var reader = new BinaryReader(buffer);
            var result = new List<SnapBox>();
            while (buffer.Position < buffer.Length)
            {
                int parent = reader.ReadInt32();
                var rect = new PixelRect(reader.ReadInt32(),reader.ReadInt32(),reader.ReadInt32(),reader.ReadInt32());
                var handle = (nint)reader.ReadInt64();
                var pid = reader.ReadUInt32();
                if (pid != 0 || exclude != 0 && handle == exclude) windows[result.Count] = new(handle,pid,rect);
                result.Add(new(parent,rect));
            }
            return result;
        }
        finally { if (!worker.HasExited) worker.Kill(); }
    }
}

internal static partial class MacPointer
{
    internal static nint SnapWindowNumber(nint window) =>
        window == 0 ? 0 : Send(window,sel_registerName("windowNumber"));

    internal static List<SnapBox> WindowBoxes(Dictionary<int,SnapWindow> windows)
    {
        var result = new List<SnapBox>();
        if (WindowKeys.Layer == 0 || WindowKeys.Frame == 0) return result;
        var list = CGWindowListCopyWindowInfo(1 | 16,0);
        if (list == 0) return result;
        try
        {
            var integer = sel_registerName("intValue");
            nint count = CFArrayGetCount(list);
            for (nint i = 0; i < count && i < SnapBox.Limit; i++)
            {
                var item = CFArrayGetValueAtIndex(list,i);
                if (GetInteger(CFDictionaryGetValue(item,WindowKeys.Layer),integer) != 0) continue;
                var value = CFDictionaryGetValue(item,WindowKeys.Frame);
                if (value == 0 || CGRectMakeWithDictionaryRepresentation(value,out var r) == 0) continue;
                if (ScreenRect(r.Origin.X,r.Origin.Y,r.Size.X,r.Size.Y) is not PixelRect rect) continue;
                int index = result.Count;
                result.Add(new(-1,rect));
                if (WindowKeys.Owner==0 || WindowKeys.Number==0) continue;
                int pid = GetInteger(CFDictionaryGetValue(item,WindowKeys.Owner),integer);
                uint id = (uint)GetInteger(CFDictionaryGetValue(item,WindowKeys.Number),integer);
                if (pid>0 && id!=0) windows[index] = new((nint)id,(uint)pid,rect);
            }
            return result;
        }
        finally { CFRelease(list); }
    }
}
