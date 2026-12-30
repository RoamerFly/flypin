using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Threading;

namespace FlyPin.Desktop;

// Use the single, existing FlyPin notification-area icon. Avalonia 12.2.2
// handles left and right clicks but does not surface balloon notifications.
internal sealed partial class WindowsTrayNotice : IDisposable
{
    private const uint TrayMessage=0x800;
    private const int BalloonHide=0x403, BalloonTimeout=0x404, BalloonClick=0x405;
    private const int QuietTime=6; // QUNS_QUIET_TIME on a new or upgraded desktop
    private const uint Modify=1, Info=0x10, InformationIcon=1;
    private const nuint Listener=1;
    private static readonly SubclassProc callback=Receive;
    [ThreadStatic] private static WindowsTrayNotice? active;
    private readonly nint handle;
    private readonly uint id;
    private Action? reveal;

    private WindowsTrayNotice(nint handle,uint id)
    {
        this.handle=handle;
        this.id=id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
    private struct IconData
    {
        internal uint Size;
        internal nint Handle;
        internal uint Id,Flags,Message;
        internal nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] internal string Tip;
        internal uint State,StateMask;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)] internal string Body;
        internal uint Duration;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=64)] internal string Title;
        internal uint IconFlags;
        internal Guid Guid;
        internal nint BalloonIcon;
    }

    // Private implementation details are confined to this version-checked
    // adapter. Unknown backends and future incompatible versions keep the
    // existing clickable in-app notice.
    private static (nint Window,uint Id)? Address(TrayIcon icon)
    {
        const BindingFlags instance=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
        var impl=typeof(TrayIcon).GetProperty("Impl",instance)?.GetValue(icon);
        if (impl==null) return null;
        var type=impl.GetType();
        if (type.FullName!="Avalonia.Win32.TrayIconImpl" ||
            type.Assembly.GetName().Version!=new Version(12,2,2,0) ||
            type.GetField("_iconAdded",instance)?.GetValue(impl) is not true ||
            type.GetField("_uniqueId",instance)?.GetValue(impl) is not int number) return null;
        var window=PlatformWindow(type);
        return window==0 ? null : (window,(uint)number);
    }

    private static nint PlatformWindow(Type type)
    {
        const BindingFlags instance=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
        var platform=type.Assembly.GetType("Avalonia.Win32.Win32Platform");
        var current=platform?.GetProperty("Instance",BindingFlags.Static|BindingFlags.NonPublic)?.GetValue(null);
        if (current==null || platform?.GetProperty("Handle",instance)?.GetValue(current) is not nint window)
            return 0;
        return window;
    }

    internal static WindowsTrayNotice? Show(TrayIcon? icon,string title,string path,Action onClick)
    {
        if (!OperatingSystem.IsWindows() || !Dispatcher.UIThread.CheckAccess() ||
            active!=null || title.Length>63 || path.Length>255) return null;
        WindowsTrayNotice? next=null;
        try
        {
#if CLASSIC_NATIVE
            var address=TestAddress;
#else
            // During initial Windows quiet time, Shell_NotifyIcon can report
            // success and immediately expire the balloon. Let QuickSaved
            // show its single non-activating confirmation instead.
            if (SHQueryUserNotificationState(out var state)==0 && state==QuietTime) return null;
            var address=icon is { IsVisible:true } ? Address(icon) : null;
#endif
            if (address is not { } slot || slot.Window==0 ||
                GetWindowThreadProcessId(slot.Window,out uint process)!=GetCurrentThreadId() ||
                process!=Environment.ProcessId) return null;
            next=new WindowsTrayNotice(slot.Window,slot.Id);
            if (!SetWindowSubclass(slot.Window,callback,Listener,0)) return null;
            active=next;
            next.reveal=onClick;
            if (next.Write(title,path)) return next;
        }
        catch (Exception ex) when (ex is MemberAccessException or TargetInvocationException or
            DllNotFoundException or EntryPointNotFoundException or NotSupportedException or ArgumentException)
        {
            // Fall through to the application notice when the shell is unavailable.
        }
        next?.Detach();
        return null;
    }

    private bool Write(string title,string body)
    {
        var data=new IconData { Size=(uint)Marshal.SizeOf<IconData>(),Handle=handle,Id=id,Flags=Info,
            Tip="",Body=body,Duration=2500,Title=title,IconFlags=InformationIcon };
#if CLASSIC_NATIVE
        return TestNotify?.Invoke(Modify,data)==true;
#else
        return Shell_NotifyIconW(Modify,ref data);
#endif
    }

    private static nint Receive(nint window,uint message,nuint w,nint l,nuint listener,nuint context)
    {
        if (active is { } current && window==current.handle && listener==Listener)
        {
            if (message==0x82) current.Detach(); // WM_NCDESTROY
            else if (message==TrayMessage && w==current.id && l is BalloonClick or BalloonHide or BalloonTimeout)
            {
                var click=current.reveal;
                current.Detach();
                if (l==BalloonClick && click!=null) Dispatcher.UIThread.Post(click);
            }
        }
        return DefSubclassProc(window,message,w,l);
    }

    private void Detach()
    {
        reveal=null;
        if (active!=this) return;
        active=null;
        RemoveWindowSubclass(handle,callback,Listener);
    }

    // A native callback contains the icon ID, not the saved file. Keep the
    // old ID reserved with no callback until the shell acknowledges the
    // dismissal. If it never responds, subsequent saves still get a popup.
    internal void Withdraw()
    {
        if (active!=this || reveal==null) return;
        reveal=null;
        Write("","");
    }

    public void Dispose()
    {
        if (active!=this) return;
        bool visible=reveal!=null;
        Detach();
        if (visible) Write("","");
    }

    private delegate nint SubclassProc(nint window,uint message,nuint w,nint l,nuint listener,nuint context);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint hwnd,out uint process);
    [DllImport("kernel32")] private static extern uint GetCurrentThreadId();
    [DllImport("comctl32")] private static extern bool SetWindowSubclass(nint hwnd,SubclassProc proc,nuint id,nuint context);
    [DllImport("comctl32")] private static extern bool RemoveWindowSubclass(nint hwnd,SubclassProc proc,nuint id);
    [DllImport("comctl32")] private static extern nint DefSubclassProc(nint hwnd,uint message,nuint w,nint l);
    [DllImport("shell32",ExactSpelling=true,CharSet=CharSet.Unicode)]
    private static extern bool Shell_NotifyIconW(uint action,ref IconData icon);
    [DllImport("shell32",ExactSpelling=true)]
    private static extern int SHQueryUserNotificationState(out int state);

#if CLASSIC_NATIVE
    private static (nint Window,uint Id)? TestAddress;
    private static Func<uint,IconData,bool>? TestNotify;
#endif
    internal bool Pending=>active==this;
}
