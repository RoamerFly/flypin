using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;

namespace FlyPin.Desktop;

internal static partial class DesktopCapture
{
    // MSAA exposes some rows and items as child IDs, without a child HWND or
    // an independent UIA provider. Only request state and bounds, never text.
    [ComImport, Guid("618736E0-3C3D-11CF-810C-00AA00389B71"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
    private interface ILegacyAccessible
    {
        [DispId(-5001)] int ChildCount { get; }
        [DispId(-5007)] object this[object child] { get; }
        [DispId(-5015)] void Location(out int left,out int top,out int width,out int height,object child);
    }

    [DllImport("oleacc.dll",ExactSpelling=true)]
    private static extern int AccessibleObjectFromWindow(nint handle,int objectId,ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out ILegacyAccessible result);
    [DllImport("oleacc.dll",ExactSpelling=true)]
    private static extern int AccessibleChildren([MarshalAs(UnmanagedType.Interface)] ILegacyAccessible root,
        int first,int count,[Out,MarshalAs(UnmanagedType.LPArray,ArraySubType=UnmanagedType.Struct,SizeParamIndex=2)] object[] children,
        out int obtained);

    [SupportedOSPlatform("windows")]
    internal static List<PixelRect> LegacyControlBoxes(nint handle,Action? denied=null)
    {
        // Run only in the disposable control worker. Even a single COM call
        // may block indefinitely if the target is unresponsive.
        var result = new List<PixelRect>();
        var watch = Stopwatch.StartNew();
        int remaining = 240;
        void Walk(ILegacyAccessible root,int depth)
        {
            if (depth >= 20 || remaining <= 0 || watch.ElapsedMilliseconds >= 160) return;
            int count = Math.Min(remaining,root.ChildCount);
            if (count <= 0) return;
            var children = new object[count];
            int status=AccessibleChildren(root,0,count,children,out var obtained);
            if (status==ControlAccessDenied) denied?.Invoke();
            if (status<0) return;
            for (int i=0;i<Math.Min(obtained,count) && remaining>0 && watch.ElapsedMilliseconds<160;i++)
            {
                remaining--;
                try
                {
                    var control = children[i] as ILegacyAccessible;
                    if (control is null && children[i] is not int) continue;
                    object id = control is null ? children[i] : 0;
                    var provider = control ?? root;
                    // STATE_SYSTEM_INVISIBLE and STATE_SYSTEM_OFFSCREEN.
                    if (provider[id] is int state && (state & 0x18000) != 0) continue;
                    provider.Location(out int x,out int y,out int width,out int height,id);
                    if (width is >=2 and <=65536 && height is >=2 and <=65536)
                        result.Add(new PixelRect(x,y,width,height));
                    if (control != null) Walk(control,depth+1);
                }
                catch (Exception error) when (ControlReadDenied(error)) { denied?.Invoke(); }
                catch (Exception error) when (error is COMException or ArgumentException or InvalidCastException) { }
            }
        }
        try
        {
            SetThreadDpiAwarenessContext(-4);
            var iid = typeof(ILegacyAccessible).GUID;
            int status=AccessibleObjectFromWindow(handle,-4,ref iid,out var client);
            if (status==ControlAccessDenied) denied?.Invoke();
            if (status==0 && client!=null) Walk(client,0);
        }
        catch (Exception error) when (ControlReadDenied(error)) { denied?.Invoke(); }
        catch (Exception error) when (error is COMException or ArgumentException or InvalidCastException) { }
        return result;
    }
}
