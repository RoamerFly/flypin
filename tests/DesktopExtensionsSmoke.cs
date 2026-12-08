using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

internal static partial class PinSmoke
{
    static void CrashPinWriter()
    {
        string file=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"env/data/pins.flypins");
        var pin=(Form)Call(app,"PinImage",Pattern());
        HistoryPump(()=>File.Exists(file));
        var changed=File.GetLastWriteTimeUtc(file);
        pin.Location=new Point(225,188);
        Key(pin,Keys.L);
        HistoryPump(()=>File.GetLastWriteTimeUtc(file)>changed);
        File.WriteAllText(Path.Combine(output,"kill-ready.txt"),"Checkpoint written by timer after move and lock.");
        // This isolated fixture is force-terminated by the test runner.
        while(true){Application.DoEvents();System.Threading.Thread.Sleep(30);}
    }
    static void CrashPinReader()
    {
        var pin=Pins().Single();
        Check(pin.Location==new Point(225,188) && (bool)Field(pin,"locked"),"crash checkpoint lost pin geometry or lock");
        using(var image=Pattern()) using(var restored=Shot(pin)) Match(image,restored,"crash checkpoint image pixels");
        File.WriteAllText(Path.Combine(output,"crash-pins.txt"),"PASS: killed the writer without exit handlers; new process restored exact pixels, moved coordinates and lock state from the periodic checkpoint.");
    }

    [DllImport("user32")] static extern bool SetForegroundWindow(IntPtr hwnd);
    static void AccessibleCaptureChecks(Assembly assembly)
    {
        const string title="FlyPin Accessible Capture Fixture";
        app.Hide();
        IntPtr window=IntPtr.Zero;
        HistoryPump(()=>{
            EnumWindows((h,p)=>{
                var caption=new StringBuilder(150);GetWindowText(h,caption,caption.Capacity);
                if(caption.ToString().StartsWith(title,StringComparison.Ordinal)) window=h;
                return window==IntPtr.Zero;
            },IntPtr.Zero);
            return window!=IntPtr.Zero;
        });
        File.WriteAllText(Path.Combine(output,"browser-probe.txt"),"Fixture window found.");
        SetForegroundWindow(window);
        Application.DoEvents();
        var desktop=assembly.GetType("Desktop");
        var flags=BindingFlags.Static|BindingFlags.NonPublic;
        var bounds=(Rectangle)desktop.GetMethod("Bounds",flags).Invoke(null,new object[]{window});
        var accessible=assembly.GetType("AccessibleCapture").GetMethod("ElementAt",flags);
        var from=new Point(bounds.Left+160,bounds.Top+112);
        Rectangle button=Rectangle.Empty;
        HistoryPump(()=>{
            var probe=System.Threading.Tasks.Task.Run(()=>(Rectangle)accessible.Invoke(null,new object[]{window,from}));
            while(!probe.IsCompleted){Application.DoEvents();System.Threading.Thread.Sleep(10);}
            button=probe.Result;
            File.WriteAllText(Path.Combine(output,"browser-probe.txt"),"Fixture window "+bounds+", tested "+from+", provider returned "+button);
            return button.Width>=90 && button.Width<=320 && button.Height>=45 && button.Height<=165 &&
                Math.Abs(button.Width/(double)button.Height-185/98d)<.1 && button.Contains(from);
        });
        OnLayoutWindow(f=>f.GetType().Name=="Selector",f=>{
            var point=f.PointToClient(from);
            SendMessage(f.Handle,0x100,(IntPtr)Keys.F2,IntPtr.Zero);
            var packed=(IntPtr)((point.Y<<16)|(point.X&65535));
            SendMessage(f.Handle,0x200,IntPtr.Zero,packed);
            var hover=Rectangle.Empty;
            HistoryPump(()=>{
                hover=(Rectangle)Call(f,"Hover");
                File.WriteAllText(Path.Combine(output,"browser-hover.txt"),"F2="+Field(f,"elements")+
                    " window matches="+((IntPtr)Call(f,"Find",point)==window)+" hover="+hover+" expected="+button);
                return hover.Size==button.Size;
            });
            SendMessage(f.Handle,0x201,(IntPtr)1,packed);
            SendMessage(f.Handle,0x202,IntPtr.Zero,packed);
            var selected=(Rectangle)Field(f,"selected");
            Check(f.RectangleToScreen(selected)==button,"clicked selection did not match the browser button");
            f.DialogResult=DialogResult.Cancel;
        });
        Call(app,"CaptureNew");
        File.WriteAllText(Path.Combine(output,"accessible-capture.txt"),"PASS: real Chromium HTML button (no HWND) selected via F2 and click; selected desktop bounds "+button+".");
    }
}
