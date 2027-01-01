using System;
using System.Collections;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

static class ModalHotkeySmoke
{
    const BindingFlags Instance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern IntPtr GetThreadDesktop(uint id);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern bool GetUserObjectInformation(
        IntPtr obj, int index, System.Text.StringBuilder buffer, int size, out int needed);

    static object Call(object obj, string name, params object[] args)
    {
        return obj.GetType().GetMethod(name, Instance).Invoke(obj, args);
    }

    static object Field(object obj, string name)
    {
        return obj.GetType().GetField(name, Instance).GetValue(obj);
    }

    static void Require(bool value, string message)
    {
        if (!value) throw new Exception(message);
    }

    static string ErrorText(Form dialog)
    {
        return dialog.Controls.Cast<Control>().SelectMany(c=>c.Controls.Cast<Control>())
            .SelectMany(c=>c.Controls.Cast<Control>()).OfType<Label>().Single().Text;
    }

    static void Key(Form form, Keys key)
    {
        var msg = Message.Create(form.Handle, 0x100, (IntPtr)(int)(key & Keys.KeyCode), IntPtr.Zero);
        Call(form, "ProcessCmdKey", msg, key);
    }

    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            var name = new System.Text.StringBuilder(256);
            int needed;
            Require(GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()),2,name,512,out needed)
                && name.ToString().StartsWith("FlyPin-Modal-"), "Requires the private desktop launcher");
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            var assembly = Assembly.LoadFrom(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"FlyPin.exe"));
            var resolver = assembly.GetType("Program").GetMethod("ResolveBundled", BindingFlags.NonPublic|BindingFlags.Static);
            AppDomain.CurrentDomain.AssemblyResolve += (ResolveEventHandler)Delegate.CreateDelegate(typeof(ResolveEventHandler),resolver);
            assembly.GetType("Portable").GetMethod("Prepare",BindingFlags.NonPublic|BindingFlags.Static).Invoke(null,null);
            using (var app = (Form)Activator.CreateInstance(assembly.GetType("Workbench"),true))
            using (var timer = new Timer { Interval=250 })
            {
                var prefs = Field(app, "prefs");
                Action<string,object> set = (n,v) => prefs.GetType().GetField(n).SetValue(prefs,v);
                set("PauseFullscreen",false);
                set("HistoryLimit",0);
                set("RegionHistoryLimit",0);
                set("CaptureDetectElements",false);
                foreach (var other in new[]{"PinKey","DelayKey","RestoreKey","ClosePinsKey","CopyKey"}) set(other,"");
                string blocker=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"blocker");
                File.WriteAllText(blocker,"unchanged");
                set("QuickFolder",blocker);
                Call(app,"Bind");
                var commands=(IDictionary)Field(app,"commands");
                int shortcut = (int)Keys.F1 << 16;
                if (!commands.Contains(1))
                {
                    Require(((string)Field(app,"keySummary")).Contains("F1"),"missing conflict notice");
                    Console.WriteLine("PASS F1 conflict reported; testing Ctrl+Alt+Shift+F10");
                    set("CaptureKey","Ctrl+Alt+Shift+F10");
                    shortcut = ((int)Keys.F10 << 16) | 7;
                    Call(app,"Bind");
                }
                Require(commands.Contains(1) && commands.Count==1, "hotkey not registered");
                Console.WriteLine("PASS registered capture key");
                Action capture=()=> Require(PostMessage(app.Handle,0x312,(IntPtr)1,(IntPtr)shortcut), "WM_HOTKEY");
                int phase=0;
                bool grabFailed=false;
                Form error=null, prior=null;
                timer.Tick += (s,e) => {
                    var selector = (Form)Field(app,"activeSelector");
                    var dialog = Application.OpenForms.Cast<Form>().FirstOrDefault(f=>f.Modal && f.Text=="截图");
                    Console.WriteLine("phase={0} selector={1} dialog={2}",phase,selector!=null,dialog!=null);
                    if (phase==0 && dialog!=null)
                    {
                        Require(!args.Contains("--expect-selector"),"No first selector");
                        grabFailed=true;
                        error=dialog;
                    }
                    if (grabFailed)
                    {
                        Require(Application.OpenForms.Cast<Form>().Count(f=>f.Modal && f.Text=="截图")==1,
                            "nested screenshot errors");
                        Require(dialog==error && !(bool)Field(app,"capturing"),"dialog lost or lock held");
                        if (phase>0 && !ErrorText(dialog).Contains("再次截图失败（"+phase+"）")) return;
                        if (phase<2) { phase++; capture(); }
                        else { timer.Stop(); phase=6; ((Button)dialog.AcceptButton).PerformClick(); }
                        return;
                    }
                    if (phase==0 && selector!=null && selector.Visible)
                    {
                        phase++;
                        Call(selector,"Stage",new Rectangle(30,30,180,100));
                        Key(selector,Keys.Control | Keys.Shift | Keys.S);
                    }
                    else if ((phase==1 || phase==3 || phase==5) && dialog!=null && selector==null)
                    {
                        if (phase==1) error=dialog;
                        Require(ErrorText(dialog).Contains("blocker"),"missing quick save error: "+ErrorText(dialog));
                        Require(error==dialog && dialog.Visible && dialog.Enabled && !(bool)Field(app,"capturing"),
                            "error lost or lock held");
                        if (phase==5)
                        {
                            timer.Stop();
                            ((Button)dialog.AcceptButton).PerformClick();
                        }
                        else capture();
                        phase++;
                    }
                    else if ((phase==2 || phase==4) && selector!=null && selector.Visible)
                    {
                        Require(selector!=prior && dialog==error && dialog.Visible && (bool)Field(app,"capturing"),
                            "duplicate selector or original dialog lost");
                        prior=selector;
                        phase++;
                        Key(selector,Keys.Escape);
                    }
                };
                timer.Start();
                Call(app,"CaptureNew");
                Require(phase==6 && error!=null && !error.Visible && Field(app,"activeSelector")==null &&
                    !(bool)Field(app,"capturing") && File.ReadAllText(blocker)=="unchanged","incomplete recovery");
                Call(app,"ReleaseKeys");
                Require(commands.Count==0,"binding leaked");
                Console.WriteLine(grabFailed ? "PASS two capture retries, one error and released keys" : "PASS failed quick save, WM_HOTKEY, Escape, WM_HOTKEY, Escape, same dialog and released keys");
            }
            return 0;
        }
        catch(Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
