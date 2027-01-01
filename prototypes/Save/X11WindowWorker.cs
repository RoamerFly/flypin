using System.Runtime.InteropServices;
using System.Text;

namespace FlyPin.Desktop;

// Run in a separate process so Xlib connection failures and the X error handler
// cannot affect Avalonia. The private X connection owns the redirect and pixmap.
internal static partial class DesktopCapture
{
    private const string Composite="libXcomposite.so.1";
    [DllImport(Composite)] private static extern int XCompositeQueryVersion(nint d,ref int major,ref int minor);
    [DllImport(Composite)] private static extern void XCompositeRedirectWindow(nint d,nint w,int update);
    [DllImport(Composite)] private static extern nint XCompositeNameWindowPixmap(nint d,nint w);
    [DllImport("libXmu.so.6")] private static extern nint XmuClientWindow(nint display,nint window);
    [DllImport(Xlib)] private static extern int XQueryTree(nint d,nint w,out nint root,out nint parent,out nint list,out uint count);
    [DllImport(Xlib)] private static extern int XGetWindowAttributes(nint d,nint w,out WindowInfo info);
    [DllImport(Xlib)] private static extern nint XInternAtom(nint d,string name,int onlyIfExists);
    [DllImport(Xlib)] private static extern int XGetWindowProperty(nint d,nint w,nint prop,nint offset,nint length,
        int remove,nint type,out nint actual,out int bits,out nuint count,out nuint left,out nint data);
    [DllImport(Xlib)] private static extern int XFree(nint p);
    [DllImport(Xlib)] private static extern int XFreePixmap(nint d,nint pixmap);
    [DllImport(Xlib)] private static extern int XSync(nint d,int discard);
    [DllImport(Xlib)] private static extern int XSelectInput(nint d,nint window,nint events);
    [DllImport(Xlib)] private static extern int XCheckTypedWindowEvent(nint d,nint window,int type,out WindowEvent result);
    [DllImport(Xlib)] private static extern nint XSetErrorHandler(ErrorCallback handler);
    private delegate int ErrorCallback(nint display,nint error);
    private static readonly ErrorCallback OnError=(_,_)=>{ xFault=true; return 0; };
    private static bool xFault;

    [StructLayout(LayoutKind.Sequential,Size=192)]
    private struct WindowEvent { public int Type; }
    [StructLayout(LayoutKind.Sequential)]
    private struct WindowInfo
    {
        public int X,Y,Width,Height,Border,Depth;
        public nint Visual,Root;
        public int Class,Gravity,WinGravity,Backing;
        public nuint Planes,Pixel;
        public int SaveUnder;
        public nint Colormap;
        public int Installed,MapState;
        public nint AllEvents,YourEvents,Propagate;
        public int Override;
        public nint Screen;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct VisualInfo
    {
        public nint Ext,Id;
        public int Class;
        public nuint Red,Green,Blue;
    }

    private static string WindowTitle(nint d,nint w,nint atom)
    {
        if (atom==0) return "";
        var status=XGetWindowProperty(d,w,atom,0,256,0,0,out _,out var bits,out var count,out _,out var ptr);
        try
        {
            if (status!=0 || ptr==0 || bits!=8 || count>1024) return "";
            string text=Marshal.PtrToStringUTF8(ptr,(int)count) ?? "";
            return new string(text.Where(c=>!char.IsControl(c)).Take(160).ToArray()).Trim();
        }
        finally { if (ptr!=0) XFree(ptr); }
    }

    private static bool Viewable(nint d,nint w,out WindowInfo info)
    {
        if (XGetWindowAttributes(d,w,out info)==0 || info.Class!=1 || info.MapState!=2 ||
            info.Visual==0 || info.Width<1 || info.Height<1 ||
            (long)info.Width*info.Height>32000000) return false;
        var v=Marshal.PtrToStructure<VisualInfo>(info.Visual);
        return v.Class==4 && FlyPin.Core.X11Color.Supports(info.Depth, v.Red, v.Green, v.Blue);
    }

    private static bool Lost(nint d,nint w) =>
        XCheckTypedWindowEvent(d,w,17,out _)!=0 || XCheckTypedWindowEvent(d,w,18,out _)!=0;

    [StructLayout(LayoutKind.Sequential,Size=192)]
    private struct ActivationEvent
    {
        public int Type;
        public nuint Serial;
        public int Send;
        public nint Display,Window,Message;
        public int Format;
        public nint Source,Time,Current,Reserved1,Reserved2;
    }
    [DllImport(Xlib)] private static extern int XSendEvent(nint d,nint destination,int propagate,nint mask,ref ActivationEvent ev);

    // Keep the request on the same connection that watches the selected client
    // for DestroyNotify and UnmapNotify. Never find a replacement by name.
    private static bool ActivateClient(nint d,nint client,nint root)
    {
        nint atom=XInternAtom(d,"_NET_ACTIVE_WINDOW",1);
        if (atom==0) return false;
        var ev=new ActivationEvent { Type=33,Display=d,Window=client,Message=atom,Format=32,Source=1 };
        if (XSendEvent(d,root,0,(1<<20)|(1<<19),ref ev)==0) return false;
        // The WM may decline activation. Confirm the actual foreground XID.
        for (int i=0;i<20;i++)
        {
            int status=XGetWindowProperty(d,root,atom,0,1,0,33,out var type,out var bits,
                out var count,out _,out var data);
            try
            {
                if (status==0 && type==33 && bits==32 && count==1 && data!=0 && Marshal.ReadIntPtr(data)==client)
                    return true;
            }
            finally { if (data!=0) XFree(data); }
            Thread.Sleep(12);
        }
        return false;
    }

    internal static int RunWindowWorker()
    {
        if (UsesPortal || !Console.IsInputRedirected || !Console.IsOutputRedirected || IntPtr.Size!=8) return 2;
        nint d=XOpenDisplay(0);
        if (d==0) return 2;
        XSetErrorHandler(OnError);
        try
        {
            int major=0,minor=0;
            if (XCompositeQueryVersion(d,ref major,ref minor)==0 || major==0 && minor<2) return 2;
            var utf=XInternAtom(d,"_NET_WM_NAME",1);
            var wm=XInternAtom(d,"WM_NAME",1);
            var windows=new List<(nint Id,string Label)>();
            if (XQueryTree(d,XDefaultRootWindow(d),out _,out _,out var children,out var count)==0) return 2;
            try
            {
                for (int i=(int)count-1;i>=0;i--)
                {
                    var top=Marshal.ReadIntPtr(children,i*IntPtr.Size);
                    if (XGetWindowAttributes(d,top,out var entry)==0 || entry.Override!=0 || entry.MapState!=2) continue;
                    var w=XmuClientWindow(d,top);
                    XSelectInput(d,w,1<<17);
                    if (!Viewable(d,w,out var info)) continue;
                    string title=WindowTitle(d,w,utf);
                    if (title.Length==0) title=WindowTitle(d,w,wm);
                    if (title.Length!=0) windows.Add((w,$"{title}   ·   {info.Width} × {info.Height}"));
                }
            }
            finally { if (children!=0) XFree(children); }
            using var output=new BinaryWriter(Console.OpenStandardOutput(),Encoding.UTF8);
            uint expectedOwner=0;
            nint ownerAtom=XInternAtom(d,"_NET_WM_PID",1);
            int index=ChooseClient(output,windows.Select(item=>item.Label).ToArray(),i =>
            {
                nint client=windows[i].Id;
                expectedOwner=X11Owner(d,client,ownerAtom);
                return Viewable(d,client,out var details)
                    ? new LivePinTarget.Identity(client,expectedOwner,0,details.Width,details.Height) : null;
            });
            if (index<0) return 0;
            nint selected=windows[index].Id;
            expectedOwner=X11Owner(d,selected,ownerAtom);
            XSync(d,0);
            xFault=false;
            if (Lost(d,selected) || !Viewable(d,selected,out var original)) return 3;
            XCompositeRedirectWindow(d,selected,0);
            XSync(d,0);
            if (xFault) return 4;
            nint pixmap=XCompositeNameWindowPixmap(d,selected);
            XSync(d,0);
            if (xFault || pixmap==0) return 4;
            byte[] bytes=[];
            while (Console.ReadLine() is { } request)
            {
                if (!Viewable(d,selected,out var info) || Lost(d,selected) ||
                    expectedOwner!=0 && X11Owner(d,selected,ownerAtom)!=expectedOwner) return 3;
                bool review=request=="review-frame";
                if (review)
                {
                    // Resizing replaces the backing pixmap even if the client later returns to its old size.
                    XFreePixmap(d,pixmap);
                    pixmap=XCompositeNameWindowPixmap(d,selected);
                    XSync(d,0);
                    if (xFault || pixmap==0) return 4;
                }
                else if (info.Width!=original.Width || info.Height!=original.Height || info.Border!=original.Border) return 3;
                if (request=="focus")
                {
                    output.Write(ActivateClient(d,selected,info.Root));
                    output.Flush();
                    continue;
                }
                if (!ReadArea(review ? "frame" : request,info.Width,info.Height,out int left,out int top,out int width,out int height))
                    return 3;
                var image=XGetImage(d,pixmap,info.Border+left,info.Border+top,(uint)width,(uint)height,nuint.MaxValue,2);
                if (image==0) return 3;
                try
                {
                    var frame=Marshal.PtrToStructure<XImage>(image);
                    if (xFault || frame.Depth!=info.Depth) return 3;
                    if (bytes.Length!=width*height*4) bytes=new byte[checked(width*height*4)];
                    var visual=Marshal.PtrToStructure<VisualInfo>(info.Visual);
                    CopyXImage(frame,visual,width,height,bytes,width*4,bytes);
                }
                finally { XDestroyImage(image); }
                if (review && (!Viewable(d,selected,out var current) || Lost(d,selected) ||
                    current.Width!=width || current.Height!=height || current.Border!=info.Border)) return 3;
                output.Write(width);
                output.Write(height);
                output.Write(bytes);
                output.Flush();
            }
            return 0;
        }
        catch (Exception) { return 2; }
        finally { XCloseDisplay(d); }
    }
}
