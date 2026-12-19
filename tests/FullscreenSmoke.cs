using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using System.Runtime.InteropServices;

static partial class ChatSmoke
{
    [DllImport("user32")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32")] static extern void mouse_event(uint flags,int x,int y,int data,UIntPtr extra);
    [DllImport("user32")] static extern void keybd_event(byte key, byte scan,uint flags,UIntPtr extra);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h,StringBuilder text,int length);
    [DllImport("user32")] static extern bool PostMessage(IntPtr h,int msg,IntPtr w,IntPtr l);
    [DllImport("user32")] static extern bool GetWindowRect(IntPtr h, out WinRect r);
    struct WinRect { public int Left,Top,Right,Bottom; }
    static string BrowserTitle(IntPtr h)
    {
        var t=new StringBuilder(256); GetWindowText(h,t,256);return t.ToString();
    }
    static void KeyStroke(IntPtr foreground,Keys key)
    {
        Check(GetForegroundWindow()==foreground,"unexpected foreground before "+key);
        keybd_event((byte)key,0,0,UIntPtr.Zero);
        keybd_event((byte)key,0,2,UIntPtr.Zero);
    }
    static void FullscreenTest(Form app,string browser,string mode)
    {
        var log=Path.Combine(output,"focus.txt");
        Action<string> record=s=>File.AppendAllText(log,s+Environment.NewLine);
        record("mode "+mode+" "+browser);
        var handle=app.Handle;
        var work=app.GetType();
        var prefs=work.GetField("prefs",Methods).GetValue(app);
        prefs.GetType().GetField("VisionModel").SetValue(prefs,"history-vision");
        prefs.GetType().GetField("ChatInstructions").SetValue(prefs,"只核对截图");
        work.GetMethod("StartDesktop",Methods).Invoke(app,null);
        Application.DoEvents();
        string path=browser=="Edge" ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),@"Microsoft\Edge\Application\msedge.exe")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),@"Google\Chrome\Application\chrome.exe");
        string html=Path.Combine(output,"local.html");
        File.WriteAllText(html,@"<!doctype html><meta charset='utf-8'><title>FlyPin-local</title>
<style>html {background:#206452; color:white;font:32px system-ui;padding:7vw}</style>FlyPin local fullscreen test<div style='height:5500px;background:linear-gradient(#123456,#ffeeaa)'></div>
<script>let lost=0;function report(){document.title='FlyPin-local '+(document.fullscreenElement?'page':'normal')+' blur='+lost+' y='+scrollY} addEventListener('scroll',report);
addEventListener('blur',()=>{lost++;report()}); document.onfullscreenchange=report;
addEventListener('click',()=>document.documentElement.requestFullscreen()); report()</script>".Replace("FlyPin-local",Path.GetFileName(output)));
        var old=Cursor.Position;
        var arguments=(mode=="F11" ? "--start-fullscreen " : "")+"--no-first-run --no-default-browser-check --disable-background-networking --disable-sync --disable-features=ChromeWhatsNewUI --user-data-dir=\""+
            Path.Combine(output,"browser-profile")+"\" --new-window \""+new Uri(html).AbsoluteUri+"\"";
        IntPtr h=IntPtr.Zero;
        using(var p=Process.Start(new ProcessStartInfo(path,arguments){UseShellExecute=false}))
        try
        {
            var tag=Path.GetFileName(output);
            Until(()=>{
                foreach(var item in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path)))
                using(item)
                {
                    try { if(item.MainWindowTitle.StartsWith(tag+" ")) {h=item.MainWindowHandle;return true;} }
                    catch(InvalidOperationException) {}
                }
                return false;
            },"local page did not load");
            if(GetForegroundWindow()!=h)
            {
                var oldWindow=GetForegroundWindow();
                if(oldWindow!=IntPtr.Zero) record("background launch");
            }
            SetForegroundWindow(h);
            Thread.Sleep(400);
            if(GetForegroundWindow()!=h)
            {
                WinRect target;GetWindowRect(h,out target);
                var titlePoint=new Point(target.Left+125,target.Top+22);
                if(GetAncestor(WindowFromPoint(titlePoint),2)==h)
                {
                    Cursor.Position=titlePoint;
                    mouse_event(2,0,0,0,UIntPtr.Zero);mouse_event(4,0,0,0,UIntPtr.Zero);
                }
            }
            if(GetForegroundWindow()!=h) {
                WinRect r;GetWindowRect(h,out r);
                record("target="+h+" active="+GetForegroundWindow()+" frame="+Rectangle.FromLTRB(r.Left,r.Top,r.Right,r.Bottom));
            }
            Until(()=>GetForegroundWindow()==h,"test browser not active");
            Thread.Sleep(400);
            if(mode=="F11")
            {
                WinRect window; GetWindowRect(h,out window);
                if(!Rectangle.FromLTRB(window.Left,window.Top,window.Right,window.Bottom).Contains(Screen.FromHandle(h).Bounds))
                    KeyStroke(h,Keys.F11);
            }
            else
            {
                WinRect wr;GetWindowRect(h,out wr);
                Cursor.Position=new Point((wr.Left+wr.Right)/2,(wr.Top+wr.Bottom)/2);
                Thread.Sleep(120);
                Check(GetAncestor(WindowFromPoint(Cursor.Position),2)==h,"browser obstructed");
                mouse_event(2,0,0,0,UIntPtr.Zero);mouse_event(4,0,0,0,UIntPtr.Zero);
            }
            var screen=Screen.FromHandle(h).Bounds;
            Func<bool> full=()=>{
                WinRect r;GetWindowRect(h,out r);
                return Rectangle.FromLTRB(r.Left,r.Top,r.Right,r.Bottom).Contains(screen) &&
                    (mode=="F11" || BrowserTitle(h).StartsWith(tag+" page"));
            };
            Thread.Sleep(1000);
            WinRect dims; GetWindowRect(h,out dims);
            record(BrowserTitle(h)+" "+Rectangle.FromLTRB(dims.Left,dims.Top,dims.Right,dims.Bottom)+" "+screen);
            Until(full,"browser did not enter "+mode+" "+File.ReadAllText(log));
            Thread.Sleep(600);
            var initial=BrowserTitle(h);
            Func<bool> front=()=>GetForegroundWindow()==h && full() && initial.Split('=')[1]==BrowserTitle(h).Split('=')[1];
            var bottom=new Point(screen.Left+screen.Width/2,screen.Bottom-8);
            Action<string> stage=label=>record(label+" foreground="+(GetForegroundWindow()==h)+" full="+full()+" "+BrowserTitle(h)+" bottom="+(GetAncestor(WindowFromPoint(bottom),2)==h));
            stage("start");
            Check(front(),"failed to establish browser focus");
            byte[] first=null;
            for(int round=0;round<3;round++)
            {
                int step=0;Exception error=null;bool pressed=false;
                var start=Offset(screen.Location,110,130);
                var end=Offset(start,392,171);
                using(var timer=new System.Windows.Forms.Timer {Interval=95})
                {
                    timer.Tick+=(sender,e)=>{
                        var sel=Window("Selector");
                        if(sel==null||!sel.Visible)return;
                        try
                        {
                            switch(step++)
                            {
                                case 0:
                                    stage("overlay");
                                    Check(GetAncestor(WindowFromPoint(start),2)==sel.Handle,"overlay covered");
                                    Cursor.Position=start;break;
                                case 1: mouse_event(2,0,0,0,UIntPtr.Zero);pressed=true;break;
                                case 2: Cursor.Position=end;break;
                                case 3: mouse_event(4,0,0,0,UIntPtr.Zero);pressed=false;break;
                                case 4:
                                    stage("drag");
                                    var ask=Find(sel,"actionAsk");
                                    Check(ask.Visible,"action missing");
                                    if(round!=0){KeyStroke(h,round==1?Keys.Enter:Keys.Escape);step=7;break;}
                                    Cursor.Position=ask.PointToScreen(new Point(ask.Width/2,ask.Height/2));break;
                                case 5:
                                    Check(WindowFromPoint(Cursor.Position)==Find(sel,"actionAsk").Handle,"wrong button");
                                    mouse_event(2,0,0,0,UIntPtr.Zero);pressed=true;break;
                                case 6: mouse_event(4,0,0,0,UIntPtr.Zero);pressed=false;break;
                                case 17: throw new Exception("overlay still open");
                            }
                        }catch(Exception ex){error=ex;sel.DialogResult=DialogResult.Cancel;}
                    };
                    timer.Start();
                    if(round==1)
                    {
                        var next=Find(Window("ScreenshotChat"),"nextCapture");
                        Cursor.Position=next.PointToScreen(new Point(next.Width/2,next.Height/2));
                        Thread.Sleep(95);
                        Check(WindowFromPoint(Cursor.Position)==next.Handle,"continue capture button covered");
                        mouse_event(2,0,0,0,UIntPtr.Zero);
                        Thread.Sleep(50);Application.DoEvents();stage("continuedown");
                        mouse_event(4,0,0,0,UIntPtr.Zero);
                    }
                    else PostMessage(handle,0x312,(IntPtr)1,(IntPtr)((121<<16)|6));
                    try {Until(()=>step!=0 && Window("Selector")==null,"capture did not complete");}
                    finally {if(pressed)mouse_event(4,0,0,0,UIntPtr.Zero);}
                }
                if(error!=null) throw error;
                var chat=Window("ScreenshotChat");
                Check(chat!=null && IsWindowVisible(chat.Handle),"chat missing");
                int count=Math.Min(round+1,2);
                Until(()=>Find(chat,"conversation").Controls.Find("answerBubble",true).Length==count &&
                    Find(chat,"send").Enabled,"answer absent");
                Thread.Sleep(250);
                stage("finished "+round);
                Check(front(),"browser lost focus or exited fullscreen; "+File.ReadAllText(log));
                Check(GetAncestor(WindowFromPoint(bottom),2)==h,"taskbar covered browser");
                Check(GetAncestor(WindowFromPoint(chat.PointToScreen(new Point(50,50))),2)==chat.Handle,"chat covered");
                Check(!app.Visible,"workbench visible");
                var received=File.ReadAllBytes(Path.Combine(output,"history-vision.png"));
                if(round==0) first=received;
                if(round==1) Check(!System.Linq.Enumerable.SequenceEqual(first,received),"second capture reused stale page");
                if(round==0)
                {
                    Cursor.Position=Offset(screen.Location,320,400);Thread.Sleep(125);
                    Check(GetAncestor(WindowFromPoint(Cursor.Position),2)==h,"page wheel covered");
                    mouse_event(0x800,0,0,-360,UIntPtr.Zero);
                    Thread.Sleep(650);stage("page scroll");
                    Check(front() && BrowserTitle(h)!=initial,"web page did not scroll or lost focus");
                }
                if(round==1)
                {
                    var list=(Panel)Find(chat,"conversation");
                    string before=BrowserTitle(h);
                    int y=list.AutoScrollPosition.Y;
                    Cursor.Position=list.PointToScreen(new Point(list.ClientSize.Width/2,list.ClientSize.Height/2));
                    Thread.Sleep(100);
                    mouse_event(0x800,0,0,360,UIntPtr.Zero);
                    Thread.Sleep(300);Application.DoEvents();Thread.Sleep(300);stage("chat scroll");
                    record("chat y="+y+" to "+list.AutoScrollPosition.Y);
                    Check(front() && BrowserTitle(h)==before && list.AutoScrollPosition.Y>y,"chat did not scroll independently");
                }
            }
            Window("ScreenshotChat").Close();
            File.WriteAllText(Path.Combine(output,"chat-test.txt"),"PASS "+browser+" "+mode+" mouse capture, automatic answer, Enter continuation, Esc cancel; browser retained focus and fullscreen.\n"+File.ReadAllText(log));
        }
        finally
        {
            Cursor.Position=old;
            if(h!=IntPtr.Zero && BrowserTitle(h).StartsWith(Path.GetFileName(output)+" "))PostMessage(h,0x10,IntPtr.Zero,IntPtr.Zero);
            if(!p.HasExited) p.WaitForExit(3000);
        }
    }
}
