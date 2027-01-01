// Compile with the .NET Framework UIAutomationClient, UIAutomationTypes and
// WindowsBase references. This helper only invokes Edge's own Stop sharing
// control for a nonce-titled local fixture on a private non-input desktop.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;

internal static class LessonStopWin
{
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern IntPtr GetThreadDesktop(uint id);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern bool GetUserObjectInformationW(
        IntPtr obj,int index,StringBuilder name,int length,out int size);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern bool GetUserObjectInformationW(
        IntPtr obj,int index,out int value,int length,out int size);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowTextW(
        IntPtr window,StringBuilder name,int length);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window,out int pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    delegate bool Visit(IntPtr window, IntPtr state);
    [DllImport("user32.dll")] static extern bool EnumDesktopWindows(IntPtr desk,Visit visit,IntPtr state);

    static IntPtr CheckDesk()
    {
        IntPtr desktop=GetThreadDesktop(GetCurrentThreadId());
        var name=new StringBuilder(256);
        int used,active;
        if (desktop==IntPtr.Zero || !GetUserObjectInformationW(desktop,2,name,512,out used) ||
            !name.ToString().StartsWith("FlyPin-Parity-",StringComparison.Ordinal) ||
            !GetUserObjectInformationW(desktop,6,out active,4,out used) || active!=0)
            throw new InvalidOperationException("Private non-input desktop required");
        return desktop;
    }

    static bool Tagged(IntPtr hwnd,string ticket,out int pid)
    {
        var title=new StringBuilder(512);
        return GetWindowThreadProcessId(hwnd,out pid)!=0 && IsWindowVisible(hwnd) &&
            GetWindowTextW(hwnd,title,512)>0 && title.ToString().Contains(ticket);
    }

    // Walk only the browser chrome. Never descend into lesson/recorder content.
    static void Inspect(AutomationElement item,int pid,int depth,List<AutomationElement> matches,ref int visited)
    {
        if (++visited>800 || depth>22) return;
        var info=item.Current;
        if (info.ControlType==ControlType.Document || info.ProcessId!=pid) return;
        if (info.ControlType==ControlType.Button && !info.IsOffscreen && info.IsEnabled)
        {
            var text=info.Name.Trim();
            if (text.Contains("共享") || text.Contains("分享") || text.IndexOf("shar",StringComparison.OrdinalIgnoreCase)>=0)
                Console.WriteLine("Edge control: "+text.Substring(0,Math.Min(text.Length,90)));
            if (text=="停止共享" || text=="停止分享" || text=="停止共享标签页" ||
                string.Equals(text,"Stop sharing",StringComparison.OrdinalIgnoreCase))
                matches.Add(item);
        }
        var walker=TreeWalker.ControlViewWalker;
        for (var child=walker.GetFirstChild(item); child!=null && visited<800; child=walker.GetNextSibling(child))
            Inspect(child,pid,depth+1,matches,ref visited);
    }

    [MTAThread]
    static int Main(string[] args)
    {
        Console.OutputEncoding=new UTF8Encoding(false);
        Guid id;
        if (args.Length!=1 || !args[0].StartsWith("FlyPinFixture-",StringComparison.Ordinal) ||
            !Guid.TryParseExact(args[0].Substring("FlyPinFixture-".Length),"N",out id)) return 2;
        string tag=args[0];
        try
        {
            var desk=CheckDesk();
            var own=new List<IntPtr>();
            EnumDesktopWindows(desk,delegate(IntPtr hwnd,IntPtr state) {
                int pid;
                if (Tagged(hwnd,tag,out pid)) own.Add(hwnd);
                return true;
            },IntPtr.Zero);
            int process;
            if (own.Count!=1 || !Tagged(own[0],tag,out process)) { Console.WriteLine("Tagged windows "+own.Count); return 3; }
            using (var edge=Process.GetProcessById(process))
            {
                string browser=edge.MainModule.FileName;
                string expected=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                    "Microsoft","Edge","Application","msedge.exe");
                if (!string.Equals(browser,expected,StringComparison.OrdinalIgnoreCase)) return 4;
                var hits=new List<AutomationElement>();
                int visited=0,again;
                Inspect(AutomationElement.FromHandle(own[0]),process,0,hits,ref visited);
                Console.WriteLine("Edge chrome nodes "+visited+", Stop sharing controls "+hits.Count);
                if (hits.Count!=1 || CheckDesk()!=desk || edge.HasExited ||
                    !Tagged(own[0],tag,out again) || again!=process) return 5;
                var button=hits[0];
                if (button.Current.ProcessId!=process || !button.Current.IsEnabled || button.Current.IsOffscreen) return 6;
                ((InvokePattern)button.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
                return 0;
            }
        }
        catch (Exception error) { Console.WriteLine(error.ToString()); return 7; }
    }
}
