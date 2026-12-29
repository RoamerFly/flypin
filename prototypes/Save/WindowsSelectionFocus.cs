using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;

namespace FlyPin.Desktop;

// Destroying an unowned picker can leave an empty active window slot.
// A foreground already selected by Windows or by the user always wins.
internal sealed class WindowsSelectionFocus
{
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern nint GetThreadDesktop(uint id);
    [DllImport("user32.dll")] private static extern bool GetUserObjectInformationW(nint handle,int index,out int value,int length,out int size);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint GetActiveWindow();
    [DllImport("user32.dll")] private static extern nint GetFocus();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] private static extern nint SetActiveWindow(nint window);
    [DllImport("user32.dll")] private static extern nint SetFocus(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window,out uint pid);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetClassName(nint window,StringBuilder name,int size);

    private readonly nint source;
    private readonly uint thread, process;
    private readonly bool input;
    private readonly IInputElement? control;
    private bool ownedAtClose;

    private WindowsSelectionFocus(nint source,uint thread,uint process,bool input)
    {
        this.source=source;
        this.thread=thread;
        this.process=process;
        this.input=input;
        if (thread==GetCurrentThreadId() && Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime app)
            control=app.Windows.FirstOrDefault(w=>w.TryGetPlatformHandle()?.Handle==source)?.FocusManager?.GetFocusedElement();
    }

    private static bool? InputDesktop() =>
        GetUserObjectInformationW(GetThreadDesktop(GetCurrentThreadId()),6,out int current,sizeof(int),out _)
            ? current!=0 : null;

    private bool Available() => IsWindow(source) && IsWindowVisible(source) && IsWindowEnabled(source) &&
        !IsIconic(source) && GetWindowThreadProcessId(source,out uint pid)==thread && pid==process;

    internal static WindowsSelectionFocus? Remember()
    {
        if (!OperatingSystem.IsWindows() || InputDesktop() is not bool input) return null;
        // A non-input desktop has no system foreground. Its active window may
        // only be restored within our own UI thread.
        nint source=input ? GetForegroundWindow() : GetActiveWindow();
        if (source==0) return null;
        uint thread=GetWindowThreadProcessId(source,out uint process);
        if (thread==0 || !input && thread!=GetCurrentThreadId()) return null;
        var name=new StringBuilder(128);
        if (GetClassName(source,name,name.Capacity)==0 ||
            name.ToString() is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Progman" or "WorkerW" or "#32768")
            return null;
        var result=new WindowsSelectionFocus(source,thread,process,input);
        return result.Available() ? result : null;
    }

    internal bool SameForeground() => InputDesktop()==input && Available() &&
        (input ? GetForegroundWindow() : GetActiveWindow())==source;

    internal void BeforeShow(Window picker)
    {
        ownedAtClose=false;
        if (!SameForeground()) return;
        picker.Closing += (_,e) =>
        {
            if (e.Cancel) return;
            nint handle=picker.TryGetPlatformHandle()?.Handle ?? 0;
            ownedAtClose=handle!=0 && InputDesktop()==input && GetActiveWindow()==handle &&
                (!input || GetForegroundWindow()==handle);
        };
    }

    internal void Restore()
    {
        if (!ownedAtClose || InputDesktop()!=input || !Available() || GetActiveWindow()!=0 || GetFocus()!=0) return;
        ownedAtClose=false;
        if (input)
        {
            // One normal activation request. Never override a refusal or attach
            // input queues, even if the picker was previously in the foreground.
            if (GetForegroundWindow()!=0 || !SetForegroundWindow(source)) return;
        }
        else SetActiveWindow(source);
        if (thread!=GetCurrentThreadId() || GetActiveWindow()!=source || input && GetForegroundWindow()!=source) return;
        if (GetFocus()==0) SetFocus(source);
        if (GetFocus()==source && control is Visual visual && TopLevel.GetTopLevel(visual) is Window owner &&
            owner.TryGetPlatformHandle()?.Handle==source && owner.FocusManager?.GetFocusedElement()==null)
            control.Focus();
    }
}
