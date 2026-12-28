using Avalonia;
using System.Runtime.InteropServices;

namespace FlyPin.Desktop;

internal static partial class DesktopCapture
{
    private const string AtSpi = "libatspi.so.0";
    [DllImport(AtSpi)] private static extern int atspi_init();
    [DllImport(AtSpi)] private static extern void atspi_set_timeout(int call,int startup);
    [DllImport(AtSpi)] private static extern nint atspi_get_desktop(int index);
    [DllImport(AtSpi)] private static extern int atspi_accessible_get_child_count(nint item,nint error);
    [DllImport(AtSpi)] private static extern nint atspi_accessible_get_child_at_index(nint item,int index,nint error);
    [DllImport(AtSpi)] private static extern uint atspi_accessible_get_process_id(nint item,nint error);
    [DllImport(AtSpi)] private static extern int atspi_accessible_get_role(nint item,nint error);
    [DllImport(AtSpi)] private static extern nint atspi_accessible_get_state_set(nint item);
    [DllImport(AtSpi)] private static extern int atspi_state_set_contains(nint states,int state);
    [DllImport(AtSpi)] private static extern nint atspi_accessible_get_component_iface(nint item);
    [DllImport(AtSpi)] private static extern nint atspi_component_get_extents(nint component,int coordinate,nint error);
    [DllImport("libgobject-2.0.so.0")] private static extern void g_object_unref(nint item);
    [DllImport("libglib-2.0.so.0")] private static extern void g_free(nint memory);
    [DllImport(Xlib)] private static extern int XTranslateCoordinates(nint d,nint from,nint to,int x,int y,
        out int left,out int top,out nint child);

    private static uint X11Owner(nint d,nint handle,nint atom)
    {
        if (atom==0) return 0;
        int status = XGetWindowProperty(d,handle,atom,0,1,0,6,out var type,out var bits,
            out var count,out _,out var data); // XA_CARDINAL
        if (data==0) return 0;
        try { return status==0 && type==6 && bits==32 && count==1 ? (uint)Marshal.ReadInt32(data) : 0; }
        finally { XFree(data); }
    }

    private static PixelRect? ScreenBounds(nint item)
    {
        var states = atspi_accessible_get_state_set(item);
        if (states==0) return null;
        try { if (atspi_state_set_contains(states,25)==0) return null; } // ATSPI_STATE_SHOWING
        finally { g_object_unref(states); }
        var component = atspi_accessible_get_component_iface(item);
        if (component==0) return null;
        try
        {
            var rect = atspi_component_get_extents(component,0,0); // ATSPI_COORD_TYPE_SCREEN
            if (rect==0) return null;
            try
            {
                int x=Marshal.ReadInt32(rect), y=Marshal.ReadInt32(rect,4);
                int w=Marshal.ReadInt32(rect,8), h=Marshal.ReadInt32(rect,12);
                if (x is < -1000000 or > 1000000 || y is < -1000000 or > 1000000 ||
                    w is < 2 or > 65536 || h is < 2 or > 65536) return null;
                return new(x,y,w,h);
            }
            finally { g_free(rect); }
        }
        finally { g_object_unref(component); }
    }

    // Only query the client selected by the X11 stacking walk. A portal
    // stream has no such identity, so this worker is never used for it.
    private static int CollectAtSpi()
    {
        using var reader = new BinaryReader(Console.OpenStandardInput());
        var handle = (nint)reader.ReadInt64();
        uint pid = reader.ReadUInt32();
        var expected = new PixelRect(reader.ReadInt32(),reader.ReadInt32(),reader.ReadInt32(),reader.ReadInt32());
        if (pid==0 || Environment.GetEnvironmentVariable("NO_AT_BRIDGE")=="1") return 3;
        var d = XOpenDisplay(0);
        if (d==0) return 3;
        XSetErrorHandler(OnError);
        try
        {
            var atom = XInternAtom(d,"_NET_WM_PID",1);
            bool SameClient() => X11Owner(d,handle,atom)==pid &&
                XGetWindowAttributes(d,handle,out var info)!=0 && info.MapState==2 &&
                XTranslateCoordinates(d,handle,XDefaultRootWindow(d),0,0,out int x,out int y,out _)!=0 &&
                expected==new PixelRect(x,y,info.Width,info.Height);
            if (!SameClient() || atspi_init()!=0) return 3;
            atspi_set_timeout(100,200);
            var desktop = atspi_get_desktop(0);
            if (desktop==0) return 3;
            try
            {
                using var output = new BinaryWriter(Console.OpenStandardOutput());
                int remaining = SnapBox.Limit;
                void Visit(nint parent,int depth,int scale)
                {
                    if (depth>24 || remaining<=0) return;
                    int count = atspi_accessible_get_child_count(parent,0);
                    for (int i=0;i<count && remaining>0;i++)
                    {
                        remaining--;
                        var item=atspi_accessible_get_child_at_index(parent,i,0);
                        if (item==0) continue;
                        try
                        {
                            if (depth==0)
                            {
                                if (atspi_accessible_get_process_id(item,0)==pid) Visit(item,1,1);
                                continue;
                            }
                            if (depth==1)
                            {
                                if (ScreenBounds(item) is not PixelRect top) continue;
                                for (int factor=1;factor<=4;factor++)
                                    if (Scaled(top,factor)==expected) { Visit(item,2,factor); break; }
                                continue;
                            }
                            // Check box, combo, list/menu item, tab, button, radio,
                            // slider, spin, toggle, entry, link and tree item.
                            if (atspi_accessible_get_role(item,0) is 7 or 11 or 32 or 35 or 37 or 43 or 44
                                or 51 or 52 or 62 or 79 or 88 or 91 && ScreenBounds(item) is PixelRect raw)
                            {
                                var r = Scaled(raw,scale);
                                if (r.X>=expected.X && r.Y>=expected.Y && r.Right<=expected.Right &&
                                    r.Bottom<=expected.Bottom && r!=expected)
                                {
                                    output.Write(r.X);
                                    output.Write(r.Y);
                                    output.Write(r.Width);
                                    output.Write(r.Height);
                                }
                            }
                            Visit(item,depth+1,scale);
                        }
                        finally { g_object_unref(item); }
                    }
                }
                Visit(desktop,0,1);
                return SameClient() ? 0 : 3;
            }
            finally { g_object_unref(desktop); }
        }
        finally { XCloseDisplay(d); }

        static PixelRect Scaled(PixelRect r,int scale) =>
            new(r.X*scale,r.Y*scale,r.Width*scale,r.Height*scale);
    }
}
