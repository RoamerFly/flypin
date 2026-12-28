using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace FlyPin.Desktop;

internal static partial class DesktopCapture
{
    internal static int ChooseClient(BinaryWriter output,string[] labels,Func<int,LivePinTarget.Identity?> identify)
    {
        var names=JsonSerializer.SerializeToUtf8Bytes(labels);
        output.Write(names.Length);
        output.Write(names);
        output.Flush();
        string? request=Console.ReadLine();
        if (request?.StartsWith("snap ",StringComparison.Ordinal)==true)
        {
            // The worker independently enumerated eligible windows. A stale
            // identity cannot fall back to a similar title or screen location.
            for (int i=0;i<labels.Length;i++)
                if (identify(i) is { Process: > 0 } candidate && candidate.Request==request) return i;
            return -1;
        }
        return int.TryParse(request,out int n) && n>=0 && n<labels.Length ? n : -1;
    }

    internal static bool ReadArea(string request,int fullWidth,int fullHeight,
        out int left,out int top,out int width,out int height)
    {
        left=top=0;
        width=fullWidth;
        height=fullHeight;
        if (request=="frame") return true;
        return request.Split(' ') is ["area",var x,var y,var w,var h] &&
            int.TryParse(x,out left) && int.TryParse(y,out top) &&
            int.TryParse(w,out width) && int.TryParse(h,out height) &&
            left>=0 && top>=0 && width>0 && height>0 &&
            left<=fullWidth-width && top<=fullHeight-height;
    }

    private delegate bool WindowVisitor(nint window,nint state);
    [StructLayout(LayoutKind.Sequential)]
    private struct WinBounds { public int Left,Top,Right,Bottom; }
    internal readonly record struct WinSource(nint Handle,uint Process,uint Thread,int Width,int Height);

    [DllImport("user32")] private static extern bool EnumWindows(WindowVisitor visit,nint state);
    [DllImport("user32",CharSet=CharSet.Unicode)] private static extern int GetWindowText(nint w,StringBuilder title,int capacity);
    [DllImport("user32")] private static extern bool IsWindowVisible(nint w);
    [DllImport("user32")] private static extern bool IsIconic(nint w);
    [DllImport("user32")] private static extern bool GetWindowRect(nint w,out WinBounds r);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint w,out uint pid);
    [DllImport("user32",ExactSpelling=true)]
    private static extern nint SendMessageTimeoutW(nint window,uint message,nuint wParam,nint lParam,
        uint flags,uint milliseconds,out nuint result);
    [DllImport("user32")] private static extern bool PrintWindow(nint w,nint dc,uint flags);
    [DllImport("user32")] private static extern nint GetWindowDpiAwarenessContext(nint window);
    [DllImport("user32")] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("dwmapi")] private static extern int DwmGetWindowAttribute(nint w,int key,out int value,int size);
    [DllImport("gdi32")] private static extern bool PatBlt(nint dc,int x,int y,int width,int height,uint mode);

    private static WinSource? Describe(nint window)
    {
        if (!IsWindowVisible(window) || IsIconic(window) ||
            !GetWindowRect(window,out var r) ||
            DwmGetWindowAttribute(window,14,out int cloaked,4)==0 && cloaked!=0) return null;
        int width=r.Right-r.Left,height=r.Bottom-r.Top;
        uint thread=GetWindowThreadProcessId(window,out uint pid);
        if (thread==0 || pid==0 || width<1 || height<1 || Math.Max(width,height)>32768 ||
            (long)width*height>32000000) return null;
        return new WinSource(window,pid,thread,width,height);
    }

    [DllImport("user32")] private static extern bool SetForegroundWindow(nint window);

    internal static bool MatchesSource(WinSource target) =>
        OperatingSystem.IsWindows() && Describe(target.Handle)==target;

    internal static bool FocusSource(WinSource target) =>
        MatchesSource(target) && SetForegroundWindow(target.Handle);

    // PrintWindow renders legacy clients in their own logical pixels. Measure
    // them in that context, then return to physical coordinates for selection.
    private static (int Width,int Height) PaintSize(nint window)
    {
        var context=GetWindowDpiAwarenessContext(window);
        if (context==0) return default;
        var before=SetThreadDpiAwarenessContext(context);
        if (before==0) return default;
        try
        {
            return GetWindowRect(window,out var r) ? (r.Right-r.Left,r.Bottom-r.Top) : default;
        }
        finally { SetThreadDpiAwarenessContext(before); }
    }

    // PrintWindow is synchronous. A stalled target is confined to this disposable
    // process and the parent stops waiting when its per-frame deadline expires.
    internal static int RunWinWindowWorker()
    {
        nint dc=0,dib=0,previous=0;
        try
        {
            SetThreadDpiAwarenessContext(-4);
            var choices=new List<(WinSource Window,string Label)>();
            if (!EnumWindows((w,_)=>{
                if (Describe(w) is not { } source) return true;
                var title=new StringBuilder(161);
                if (GetWindowText(w,title,title.Capacity)<=0) return true;
                var text=new string(title.ToString().Where(c=>!char.IsControl(c)).ToArray()).Trim();
                if (text.Length!=0) choices.Add((source,$"{text}   ·   {source.Width} × {source.Height}"));
                return true;
            },0)) return 2;
            using var output=new BinaryWriter(Console.OpenStandardOutput(),Encoding.UTF8);
            int index=ChooseClient(output,choices.Select(item=>item.Label).ToArray(),i =>
            {
                var source=choices[i].Window;
                return new LivePinTarget.Identity(source.Handle,source.Process,source.Thread,source.Width,source.Height);
            });
            if (index<0) return 0;
            var selected=choices[index].Window;
            if (Describe(selected.Handle)!=selected) return 3;
            int w=selected.Width,h=selected.Height;
            var paint=PaintSize(selected.Handle);
            CheckImageSize(paint.Width,paint.Height);
            var scale=paint!=(w,h) ? new WindowPixelMap(paint.Width,paint.Height,w,h) : null;
            dc=CreateCompatibleDC(0);
            if (dc==0) return 2;
            var header=new Header { Size=40,Width=paint.Width,Height=-paint.Height,Planes=1,Bits=32 };
            dib=CreateDIBSection(dc,ref header,0,out var pixels,0,0);
            if (dib==0 || pixels==0) return 2;
            previous=SelectObject(dc,dib);
            if (previous==0 || previous==-1) return 2;
            byte[] buffer=[];
            while (Console.ReadLine() is { } request)
            {
                bool withSource=request=="frame-source";
                bool review=request=="review-frame";
                if (review)
                {
                    // PrintWindow can report the new bounds while DWM still holds the previous surface.
                    // Allow the target's paint queue to settle, then recheck before and after sampling.
                    if (Describe(selected.Handle) is not { } pending || pending.Process!=selected.Process ||
                        pending.Thread!=selected.Thread) return 3;
                    Thread.Sleep(150);
                    if (Describe(selected.Handle) is not { } current || current.Process!=selected.Process ||
                        current.Thread!=selected.Thread) return 3;
                    var next=PaintSize(current.Handle);
                    CheckImageSize(next.Width,next.Height);
                    if (next!=paint)
                    {
                        header.Width=next.Width;
                        header.Height=-next.Height;
                        var replacement=CreateDIBSection(dc,ref header,0,out var address,0,0);
                        if (replacement==0) return 2;
                        if (address==0 || SelectObject(dc,replacement)!=dib)
                        {
                            DeleteObject(replacement);
                            return 2;
                        }
                        DeleteObject(dib);
                        dib=replacement;
                        pixels=address;
                        paint=next;
                    }
                    selected=current;
                    (w,h)=(current.Width,current.Height);
                    scale=paint!=(w,h) ? new WindowPixelMap(paint.Width,paint.Height,w,h) : null;
                }
                if (!ReadArea(withSource || review ? "frame" : request,w,h,out int left,out int top,out int width,out int height) ||
                    Describe(selected.Handle)!=selected) return 3;
                // A failed draw must never publish the cleared DIB or a previous
                // frame. Retry once, within the parent's 8s deadline, only if the
                // same source is still visible and has the original dimensions.
                for (int attempt=0;;attempt++)
                {
                    if (!PatBlt(dc,0,0,paint.Width,paint.Height,0x42)) return 2;
                    bool drawn=PrintWindow(selected.Handle,dc,2) && GdiFlush();
                    if (Describe(selected.Handle)!=selected) return 3;
                    if (drawn) break;
                    if (attempt!=0) return 4;
                    Thread.Sleep(50);
                    if (Describe(selected.Handle)!=selected) return 3;
                }
                // PrintWindow can succeed while the target's UI is stalled.
                bool responsive=SendMessageTimeoutW(selected.Handle,0,0,0,0x20,10000,out _)!=0;
                if (Describe(selected.Handle)!=selected) return 3;
                if (!responsive) return 5;
                if (PaintSize(selected.Handle)!=paint) return 3;
                if (buffer.Length!=width*height*4) buffer=new byte[checked(width*height*4)];
                if (scale!=null) scale.Copy(pixels,left,top,width,height,buffer);
                else if (width==w) Marshal.Copy(pixels+top*w*4,buffer,0,buffer.Length);
                else for (int row=0;row<height;row++)
                    Marshal.Copy(pixels+((top+row)*w+left)*4,buffer,row*width*4,width*4);
                output.Write(width);
                output.Write(height);
                output.Write(buffer);
                if (withSource)
                {
                    output.Write((long)selected.Handle);
                    output.Write(selected.Process);
                    output.Write(selected.Thread);
                }
                output.Flush();
            }
            return 0;
        }
        catch (Exception) { return 2; }
        finally
        {
            if (previous!=0 && previous!=-1) SelectObject(dc,previous);
            if (dib!=0) DeleteObject(dib);
            if (dc!=0) DeleteDC(dc);
        }
    }
}
