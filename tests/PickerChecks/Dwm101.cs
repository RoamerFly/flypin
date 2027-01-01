using System;
using System.Drawing;
using System.Windows.Forms;
using System.Threading;
using System.Runtime.InteropServices;

static class Dwm101
{
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    static void Settle()
    {
        for (int i = 0; i < 40; ++i) { Application.DoEvents(); Thread.Sleep(20); }
    }
    static Color Measure(Form pin, string phase)
    {
        Settle();
        using (var b = new Bitmap(32, 32))
        using (var g = Graphics.FromImage(b))
        {
            g.CopyFromScreen(pin.PointToScreen(new Point(80, 39)), Point.Empty, b.Size);
            Color c = b.GetPixel(0, 0);
            for (int x=0;x<32;x++) for (int y=0;y<32;y++)
                if (b.GetPixel(x,y)!=c) throw new Exception("Nonuniform patch " + phase);
            Console.WriteLine("::notice title=DWM baseline::" + phase + " 1024 pixels " + c);
            return c;
        }
    }
    static Form Window(int x, Color color)
    {
        return new Form { StartPosition=FormStartPosition.Manual, FormBorderStyle=FormBorderStyle.None,
            Bounds=new Rectangle(x,100,192,110), BackColor=color, AutoScaleMode=AutoScaleMode.None };
    }
    [STAThread] static void Main()
    {
        if (Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true") throw new Exception("Hosted desktop only");
        SetProcessDPIAware();
        using (var src=Window(50,Color.Lime))
        using (var pin=Window(350,Color.Magenta))
        {
            src.Show(); pin.Show(); Settle();
            var anchor=Anchor.Create(src.Bounds,src.Handle);
            using (var live=new LivePin(pin.Handle,anchor,pin.ClientSize))
            {
                if (Measure(pin,"before").G!=255) throw new Exception("No green");
                src.WindowState=FormWindowState.Minimized;
                Color held=Measure(pin,"minimized");
                if (!Desktop.IsIconic(src.Handle)) throw new Exception("Not minimized");
                try { using (live.CaptureFrame()) throw new Exception("Unexpected freeze"); }
                catch (InvalidOperationException e) { Console.WriteLine("::notice title=DWM manual freeze minimized::"+e.Message); }
                src.WindowState=FormWindowState.Normal;
                src.BackColor=Color.Blue;
                src.Refresh();
                if (Measure(pin,"restored").ToArgb()!=Color.Blue.ToArgb()) throw new Exception("No blue");
                using (var still=live.CaptureFrame())
                {
                    live.Dispose();
                    pin.BackgroundImage=still;
                    src.BackColor=Color.Red;
                    if (Measure(pin,"manual freeze").ToArgb()!=Color.Blue.ToArgb()) throw new Exception("Freeze failed");
                    pin.BackgroundImage=null;
                }
                if (held.ToArgb()!=Color.Lime.ToArgb()) throw new Exception("Minimized image changed");
            }
        }
    }
}
