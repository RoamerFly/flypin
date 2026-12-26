using System;
using System.Drawing;
using System.Diagnostics;
using System.Text;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal static class CapturePrivacySmoke
{
    [DllImport("user32", SetLastError=true)]
    static extern bool GetWindowDisplayAffinity(IntPtr window, out uint affinity);
    [DllImport("user32")] static extern bool SetWindowDisplayAffinity(IntPtr window, uint affinity);
    [DllImport("user32")] static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32")] static extern IntPtr GetAncestor(IntPtr window,uint flags);
    delegate bool Visitor(IntPtr window,IntPtr data);
    [DllImport("user32")] static extern bool EnumWindows(Visitor visitor,IntPtr data);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr window,StringBuilder text,int count);
    [DllImport("user32")] static extern bool PostMessage(IntPtr window,uint message,IntPtr w,IntPtr l);
    static Control FindToggle(Control root)
    {
        if(root.AccessibleName=="录制隐形") return root;
        foreach(Control child in root.Controls) { var found=FindToggle(child); if(found!=null)return found; }
        return null;
    }
    static void NativeDialog(Form owner,uint expected)
    {
        bool found=false; string failure=null; int ticks=0;
        using(var timer=new Timer {Interval=100})
        using(var file=new SaveFileDialog {Title="FlyPin capture dialog fixture",FileName="capture-test.png"})
        {
            timer.Tick+=(s,e)=>{
                EnumWindows((window,data)=>{
                    var title=new StringBuilder(256);GetWindowText(window,title,256);
                    if(title.ToString()==file.Title) {
                        found=true;
                        try {Check(window,expected);} catch(Exception ex){failure=ex.Message;}
                        PostMessage(window,0x10,IntPtr.Zero,IntPtr.Zero);
                    }
                    return true;
                },IntPtr.Zero);
                if(++ticks>50) {timer.Stop();SendKeys.SendWait("{ESC}");}
            };
            timer.Start();file.ShowDialog(owner);timer.Stop();
        }
        if(!found || failure!=null) throw new Exception("Native save dialog: "+failure);
    }
    static void Check(IntPtr window, uint expected = 0x11)
    {
        uint affinity;
        if (!GetWindowDisplayAffinity(window,out affinity) || affinity!=expected)
            throw new Exception("Missing capture exclusion on " + window);
    }
    [STAThread]
    static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        var folder=Path.GetFullPath(args[0]);
        if(args.Length>1 && args[1]=="background")
        {
            using(var underlay=new Form {TopMost=true,FormBorderStyle=FormBorderStyle.None,
                BackColor=Color.FromArgb(22,132,83),StartPosition=FormStartPosition.Manual,
                Bounds=new Rectangle(260,260,1000,1000)})
            using(var stop=new Timer {Interval=100})
            {
                int ticks=0;
                stop.Tick+=(s,e)=>{if(++ticks>600 || File.Exists(Path.Combine(folder,"stop.txt"))) underlay.Close();};
                underlay.Shown+=(s,e)=>underlay.BeginInvoke((Action)(()=>{
                    underlay.TopMost=false;underlay.TopMost=true;underlay.BringToFront();
                    Check(underlay.Handle,0);
                    File.WriteAllText(Path.Combine(folder,"background-ready.txt"),"ready "+Process.GetCurrentProcess().Id);
                }));
                stop.Start(); Application.Run(underlay);
            }
            return 0;
        }
        using(var underlay=Process.Start(new ProcessStartInfo(Application.ExecutablePath,"\""+folder+"\" background") {UseShellExecute=false}))
        {
        for(int wait=0;wait<80 && !File.Exists(Path.Combine(folder,"background-ready.txt"));wait++) System.Threading.Thread.Sleep(100);
        var app=Assembly.LoadFrom(Path.Combine(folder,"FlyPin.exe"));
        var flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var privacy=app.GetType("CapturePrivacy");
        var enabled=privacy.GetProperty("Enabled",BindingFlags.Static|BindingFlags.NonPublic);
        var preferences=app.GetType("Preferences");
        var pref=Activator.CreateInstance(preferences);
        if((bool)preferences.GetField("HideFromCapture").GetValue(pref)) throw new Exception("Default must be disabled");
        var prefPath=Path.Combine(folder,"preferences.xml");
        File.WriteAllText(prefPath,"<Preferences />");
        var loaded=preferences.GetMethod("Read").Invoke(null,new object[]{prefPath});
        if((bool)preferences.GetField("HideFromCapture").GetValue(loaded)) throw new Exception("Legacy preference default");
        preferences.GetField("HideFromCapture").SetValue(loaded,true);
        preferences.GetMethod("Write").Invoke(loaded,new object[]{prefPath});
        loaded=preferences.GetMethod("Read").Invoke(null,new object[]{prefPath});
        if(!(bool)preferences.GetField("HideFromCapture").GetValue(loaded)) throw new Exception("Enabled preference persistence");
        var privateForm=app.GetType("CapturePrivateForm");
        foreach (string name in new[]{"AuroraWindow","Workbench","Pin","Selector","LongCaptureShade","Workbench+TranslationProgress","RecordingInkSurface"})
            if (!privateForm.IsAssignableFrom(app.GetType(name))) throw new Exception("Unprotected form: "+name);
        using(var background=new Form { TopMost=true, FormBorderStyle=FormBorderStyle.None, BackColor=Color.FromArgb(22,132,83),
            StartPosition=FormStartPosition.Manual,Bounds=new Rectangle(260,260,650,400),Text="FlyPin capture privacy fixture" })
        using(var image=new Bitmap(300,160))
        using(var timer=new Timer { Interval=100 })
        {
            using(var g=Graphics.FromImage(image)) g.Clear(Color.Magenta);
            using(var pin=args.Length>1 && args[1]=="chat"
                ? (Form)Activator.CreateInstance(app.GetType("ScreenshotChat"),new object[]{(Action)(()=>{}),(Action<string,string,string,string>)((a,b,c,d)=>{})})
                : (Form)Activator.CreateInstance(app.GetType("Pin"),new object[]{image}))
            using(var dialog=(Form)Activator.CreateInstance(app.GetType("AuroraWindow"),true))
            using(var menu=(ContextMenuStrip)Activator.CreateInstance(app.GetType("CapturePrivateMenu"),true))
            {
                // This marker only normalizes the negative-control pixel; the
                // tested HWND is the real screenshot question/answer window.
                if(args.Length>1 && args[1]=="chat") {
                    pin.Controls.Add(new Panel {Dock=DockStyle.Fill,BackColor=Color.Magenta});
                    pin.Controls[pin.Controls.Count-1].BringToFront();
                }
                dialog.ShowInTaskbar=false;
                Check(dialog.Handle,0);
                using(var settings=(Form)Activator.CreateInstance(app.GetType("SettingsWindow"),new object[]{pref,false})) {
                    Check(settings.Handle,0);
                    var toggle=FindToggle(settings);
                    if(toggle==null || (bool)toggle.GetType().GetProperty("Checked").GetValue(toggle,null))
                        throw new Exception("Settings toggle default missing");
                    toggle.GetType().GetProperty("Checked").SetValue(toggle,true,null);
                    var draft=app.GetType("SettingsWindow").GetField("Draft",flags).GetValue(settings);
                    if(!(bool)preferences.GetField("HideFromCapture").GetValue(draft)) throw new Exception("Settings draft toggle failed");
                    if((bool)preferences.GetField("HideFromCapture").GetValue(pref)) throw new Exception("Canceled settings changed original");
                }
                typeof(Control).GetMethod("RecreateHandle",flags).Invoke(dialog,null);
                Check(dialog.Handle,0);
                enabled.SetValue(null,true,null);
                Check(dialog.Handle);
                var parent=new ToolStripMenuItem("submenu");
                parent.DropDownItems.Add("child");
                menu.Items.Add(parent);
                pin.StartPosition=FormStartPosition.Manual;
                pin.Location=new Point(340,340);
                int ticks=0,visible=0;
                background.Shown+=(s,e)=>background.BeginInvoke((Action)(()=>{
                    pin.Show();
                    Check(pin.Handle);
                    NativeDialog(pin,0x11);
                    using(var ordinary=new Form()) { Check(ordinary.Handle); }
                    enabled.SetValue(null,false,null);
                    Check(pin.Handle,0); Check(dialog.Handle,0);
                    using(var ordinary=new Form()) { Check(ordinary.Handle,0); }
                    NativeDialog(pin,0);
                    enabled.SetValue(null,true,null);
                    Check(pin.Handle); Check(dialog.Handle);
                    typeof(Control).GetMethod("RecreateHandle",flags).Invoke(pin,null);
                    Check(pin.Handle);
                    menu.Show(pin,new Point(20,20));
                    Check(menu.Handle);
                    parent.ShowDropDown();
                    Check(parent.DropDown.Handle);
                    parent.HideDropDown(); menu.Close();
                    pin.TopMost=false; pin.TopMost=true; pin.BringToFront();
                    timer.Start();
                }));
                timer.Tick+=(s,e)=>{
                    if(File.Exists(Path.Combine(folder,"control.txt"))) enabled.SetValue(null,false,null);
                    var center=new Point(pin.Left+pin.Width/2,pin.Top+pin.Height/2);
                    if(GetAncestor(WindowFromPoint(center),2)==pin.Handle) visible++;
                    if(++ticks==5) File.WriteAllText(Path.Combine(folder,"ready.txt"),center.X+","+center.Y+","+Screen.FromControl(pin).Bounds.Width+","+Screen.FromControl(pin).Bounds.Height);
                    if(File.Exists(Path.Combine(folder,"stop.txt")) || ticks>300) background.Close();
                };
                Application.Run(background);
                if(visible<5) { File.WriteAllText(Path.Combine(folder,"native.txt"),"FAIL: visible="+visible+" ticks="+ticks); return 2; }
                File.WriteAllText(Path.Combine(folder,"native.txt"),"PASS: settings toggle/default/cancel, legacy preferences, persisted enable, live toggle for existing/new windows, native save dialog on/off, native Form hook, recreated HWNDs, menus, submenus, visible overlay; samples="+visible);
            }
        }
        File.WriteAllText(Path.Combine(folder,"stop.txt"),"stop");
        underlay.WaitForExit(5000);
        }
        return 0;
    }
}
