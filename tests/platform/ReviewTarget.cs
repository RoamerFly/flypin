using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

// A private, non-activating WinForms target controlled only by its parent test.
internal sealed class ReviewTarget : Form
{
    [DllImport("user32")] static extern bool SetProcessDPIAware();
    protected override bool ShowWithoutActivation { get { return true; } }

    [STAThread]
    static int Main(string[] args)
    {
        Guid id;
        if (args.Length != 1 || !Guid.TryParseExact(args[0],"N",out id) || !Console.IsInputRedirected) return 2;
        SetProcessDPIAware();
        var target = new ReviewTarget {
            FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false,
            StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(35,40,320,200),
            BackColor = Color.Lime, Text = "FlyPin review " + args[0]
        };
        var cover = new ReviewTarget {
            FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false,
            StartPosition = FormStartPosition.Manual, BackColor = Color.Yellow
        };
        target.Shown += delegate {
            var reader = new Thread(() => {
                Console.WriteLine("ready");
                string command;
                while ((command = Console.ReadLine()) != null && command != "end")
                {
                    target.Invoke((Action)(() => {
                        if (command == "move")
                        {
                            target.Location = new Point(140,120);
                            target.BackColor = Color.Blue;
                            cover.Bounds = target.Bounds;
                            cover.Show(target);
                        }
                        else if (command == "resize")
                        {
                            target.Size = new Size(640,400);
                            target.BackColor = Color.Magenta;
                            cover.Bounds = target.Bounds;
                        }
                        else if (command == "minimize") target.WindowState = FormWindowState.Minimized;
                        target.Refresh();
                        Console.WriteLine("done");
                    }));
                }
                target.BeginInvoke((Action)target.Close);
            });
            reader.IsBackground = true;
            reader.Start();
        };
        Application.Run(target);
        return 0;
    }
}
