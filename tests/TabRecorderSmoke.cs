using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal static class TabRecorderSmoke
{
    [DllImport("user32")] static extern IntPtr WindowFromPoint(Point p);

    [STAThread]
    static int Main(string[] args)
    {
        var root = AppDomain.CurrentDomain.BaseDirectory;
        var app = Assembly.LoadFrom(Path.Combine(root,"FlyPin.exe"));
        var prepare = app.GetType("Workbench").GetMethod("PrepareTabRecorder",BindingFlags.NonPublic|BindingFlags.Static);
        string path = (string)prepare.Invoke(null,null);
        if (path!=Path.Combine(root,"env","tools","recorder.html") || !File.Exists(path)) return 1;
        if (args.Length==0) return 0;
        Application.EnableVisualStyles();
        var mark=new Bitmap(320,160);
        using(var g=Graphics.FromImage(mark))
        {
            g.Clear(Color.Magenta);
            g.DrawString("FlyPin   /   overlay test",SystemFonts.CaptionFont,Brushes.Black,16,16);
        }
        using(var pin=(Form)Activator.CreateInstance(app.GetType("Pin"),new object[]{mark}))
        using(var timer=new Timer {Interval=100})
        {
            pin.StartPosition=FormStartPosition.Manual;
            pin.Location=new Point(320,300);
            int seen=0, ticks=0;
            timer.Tick+=(s,e)=>{
                if (WindowFromPoint(new Point(450,390))==pin.Handle) seen++;
                if (seen==4) File.WriteAllText(Path.Combine(root,"visible.txt"),"visible");
                if (++ticks>=120 || File.Exists(Path.Combine(root,"stop.txt")))pin.Close();
            };
            timer.Start();
            Application.Run(pin);
            File.WriteAllText(Path.Combine(root,"samples.txt"),seen.ToString());
            return seen>=8?0:2;
        }
    }
}
