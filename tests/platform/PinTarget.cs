using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

internal static class PinTarget
{
    [DllImport("user32")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] static extern bool SetProcessDPIAware();

    [STAThread]
    static int Main()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true") return 2;
        SetProcessDPIAware();
        var window = new Form {
            FormBorderStyle = FormBorderStyle.None,
            StartPosition = FormStartPosition.Manual,
            Bounds = Screen.PrimaryScreen.WorkingArea,
            BackColor = Color.FromArgb(215, 35, 170),
            Text = "WinForms click receiver"
        };
        int clicks = 0;
        window.MouseDown += (sender, e) => {
            if (e.Button == MouseButtons.Left) clicks++;
        };
        window.Shown += delegate {
            window.Activate();
            var id = System.Diagnostics.Process.GetCurrentProcess().Id;
            var reader = new Thread(() => {
                string command;
                while ((command = Console.ReadLine()) != null)
                {
                    if (command != "state" && command != "green" && command != "red" && command != "blue") break;
                    window.Invoke((Action)(() => {
                        if (command != "state")
                        {
                            window.BackColor = Color.FromName(command);
                            window.Refresh();
                        }
                        Console.WriteLine("{0} {1} {2} {3}", id, window.Handle.ToInt64(), clicks,
                            GetForegroundWindow() == window.Handle ? 1 : 0);
                        Console.Out.Flush();
                    }));
                }
                window.BeginInvoke((Action)window.Close);
            });
            reader.IsBackground = true;
            reader.Start();
        };
        Application.Run(window);
        return 0;
    }
}
