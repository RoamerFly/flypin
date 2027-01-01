using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using System.Runtime.InteropServices;

namespace FlyPin.Desktop;

// Exercise only our own HWNDs on a non-input desktop. No keyboard hooks,
// global shortcut changes, simulated desktop input, captures, or network.
public partial class SaveWindow
{
    [DllImport("user32", CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern nint CreateWindowExW(uint extended,string name,string text,uint style,
        int x,int y,int width,int height,nint parent,nint menu,nint instance,nint data);
    [DllImport("user32")] private static extern bool DestroyWindow(nint handle);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern nint GetThreadDesktop(uint id);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    private static extern bool GetUserObjectInformation(nint handle,int index,System.Text.StringBuilder name,int size,out int needed);
    [DllImport("user32",EntryPoint="GetWindowLongW")] private static extern int GetStyle(nint hwnd,int index);
    [DllImport("user32",ExactSpelling=true)] private static extern nint SendMessageW(nint hwnd,uint message,nint arg,nint info);

    internal static void CheckWindowState(Window window,bool passive,int result=3)
    {
        nint handle = window.TryGetPlatformHandle()?.Handle ?? 0;
        if (handle==0 || window.ShowActivated==passive ||
            ((GetStyle(handle,-20) & 0x08000000)!=0)!=passive)
            throw new IOException($"Unexpected activation style on {window.Title}, passive {passive}");
        if (passive && SendMessageW(handle,0x21,handle,0x02010001)!=result)
            throw new IOException($"Unexpected mouse activation response on {window.Title}");
    }

    internal async Task<string> RunDesktopCase(string directory,CancellationToken stop)
    {
        var desktop = new System.Text.StringBuilder(256);
        if (!OperatingSystem.IsWindows() || !GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()),2,desktop,512,out _) ||
            !desktop.ToString().StartsWith("FlyPin-",StringComparison.Ordinal))
            throw new IOException("Private Windows desktop required");
        var screen = Screens.Primary!.Bounds;
        nint Make(uint style) => CreateWindowExW(0x08000080,"STATIC","测试",style,
            screen.X,screen.Y,screen.Width,screen.Height,0,0,0,0);
        var content = Make(0x90000000);
        var titled = Make(0x10CF0000);
        try
        {
            if (content==0 || titled==0 || !ForegroundFullscreen.CoversMonitor(content,true) ||
                ForegroundFullscreen.CoversMonitor(titled,true))
                throw new IOException("Fullscreen client not distinguished from a monitor-sized titled window");
            await RegionPicker.CheckPassiveFocus(stop);
            await QuestionWindow.CheckPassiveChat(stop);
            return "F01-36 F08-16 fullscreen client vs monitor-sized titled window, synthetic foreground switch, WS_EX_NOACTIVATE + WM_MOUSEACTIVATE, mouse toolbar, draft, paste button and keyboard eligibility";
        }
        finally
        {
            if (content!=0) DestroyWindow(content);
            if (titled!=0) DestroyWindow(titled);
        }
    }
}

internal sealed partial class RegionPicker
{
    internal static async Task CheckPassiveFocus(CancellationToken stop)
    {
        using var frame = new WriteableBitmap(new PixelSize(800,500),new Vector(96,96),PixelFormat.Bgra8888,AlphaFormat.Premul);
        using (var view=frame.Lock()) Marshal.Copy(new byte[view.RowBytes*500],0,view.Address,view.RowBytes*500);
        RegionAction? chosen = null;
        PixelRect? committed = null;
        var picker = new RegionPicker(frame,r=>committed=r)
        {
            toolbarOnRelease = true,
            regionAction = action=>chosen=action,
            primary = RegionAction.Copy
        };
        var overlay = new Window { Title="测试选区",Content=picker.Surface(),Width=800,Height=500,
            Topmost=true,WindowDecorations=WindowDecorations.None,ShowInTaskbar=false };
        bool full = true;
        using var focus = new FullscreenFocus(overlay,picker.PreserveSourceFocus,fullscreen:()=>full);
        try
        {
            overlay.Show();
            await Task.Delay(60,stop);
            SaveWindow.CheckWindowState(overlay,true);
            if (!picker.passive || picker.Focusable || !picker.Interactive || !picker.KeepSelection(KeyModifiers.None))
                throw new IOException("Passive selection stopped accepting pointer operations");
            var rect = new PixelRect(135,100,310,200);
            picker.recalled = rect;
            if (picker.Child?.IsVisible!=true || !picker.ChooseAction(RegionAction.Copy) ||
                chosen!=RegionAction.Copy || committed!=rect)
                throw new IOException("Toolbar could not confirm the passive selection");
            full = false;
            focus.Prepare();
            SaveWindow.CheckWindowState(overlay,false);
            if (!picker.Focusable || picker.passive || picker.recalled!=rect)
                throw new IOException("Leaving fullscreen changed the selection or blocked keyboard focus");
        }
        finally { overlay.Close(); }
    }
}

public partial class QuestionWindow
{
    internal static async Task CheckPassiveChat(CancellationToken stop)
    {
        var question = new QuestionWindow();
        bool full = true, overEditor = false;
        using var focus = new FullscreenFocus(question,question.SetPassive,()=>overEditor,()=>full);
        try
        {
            question.Draft.Text="继续之前的问题";
            question.Show();
            await Task.Delay(60,stop);
            SaveWindow.CheckWindowState(question,true);
            if (question.Draft.Focusable || question.SharedRules.Focusable || !question.PasteDraft.IsVisible)
                throw new IOException("Missing fullscreen follow-up mode");
            overEditor = true;
            SaveWindow.CheckWindowState(question,true,4);
            full = false;
            focus.Prepare();
            SaveWindow.CheckWindowState(question,false);
            if (!question.Draft.Focusable || !question.SharedRules.Focusable || question.PasteDraft.IsVisible ||
                question.Draft.Text!="继续之前的问题") throw new IOException("Keyboard or draft not restored");
            full = true;
            focus.Prepare();
            SaveWindow.CheckWindowState(question,true,4);
            question.Hide();
            question.Show();
            SaveWindow.CheckWindowState(question,true,4);
        }
        finally { question.Close(); }
    }
}
