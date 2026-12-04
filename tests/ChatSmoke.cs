using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

// Exercises the shipped binary in a fresh portable installation against a local fixture.
static class ChatSmoke
{
    [DllImport("user32")]
    static extern IntPtr SendMessage(IntPtr h, int message, IntPtr w, IntPtr l);
    static string output;
    static Control Find(Control c, string id)
    {
        return c.Controls.Find(id, true).Single();
    }
    static Form Window(string name)
    {
        return Application.OpenForms.Cast<Form>().SingleOrDefault(f => f.GetType().Name == name);
    }
    static void Check(bool ok, string why)
    {
        if (!ok)
            throw new Exception(why);
    }
    static void Until(Func<bool> ready, string why)
    {
        var clock = Stopwatch.StartNew();
        while (!ready() && clock.ElapsedMilliseconds < 12000)
        {
            Application.DoEvents();
            Thread.Sleep(12);
        }
        if (!ready())
        {
            var chat = Window("ScreenshotChat");
            if (chat != null)
                File.WriteAllText(Path.Combine(output, "diagnostic.txt"),
                                  Find(chat, "conversation").Text + " / " + Find(chat, "state").Text);
            throw new Exception(why);
        }
    }
    static void Mouse(Form f, int msg, Point screen)
    {
        var p = f.PointToClient(screen);
        SendMessage(f.Handle, msg, new IntPtr(msg == 0x202 ? 0 : 1), new IntPtr((p.Y << 16) | (p.X & 65535)));
    }
    static void Drag(Form f, Point a, Point b)
    {
        Mouse(f, 0x201, a);
        Mouse(f, 0x200, b);
        Mouse(f, 0x202, b);
    }
    static Point Offset(Point p, int x, int y)
    {
        return new Point(p.X + x, p.Y + y);
    }
    static void Select(Action start, Form target, Form chat, int n, bool cancel)
    {
        Exception failure = null;
        using (var timer = new System.Windows.Forms.Timer { Interval = 60 })
        {
            timer.Tick += (s, e) =>
            {
                var f = Window("Selector");
                if (f == null || !f.Visible)
                    return;
                timer.Stop();
                try
                {
                    if (chat != null)
                        Check(!chat.Visible, "chat must be hidden while acquiring the screen");
                    var a = target.PointToScreen(new Point(315, 60));
                    var b = Offset(a, 150, 78);
                    Drag(f, a, b);
                    Check(f.DialogResult == DialogResult.None, "selection closed on mouse release");
                    Drag(f, b, Offset(b, 22, 16));                 // bottom right corner
                    Drag(f, Offset(a, 0, 47), Offset(a, -12, 47)); // left edge
                    Drag(f, Offset(a, 50, 25), Offset(a, 58, 35)); // translate
                    if (cancel)
                    {
                        f.DialogResult = DialogResult.Cancel;
                        return;
                    }
                    var button = (Button)Find(f, "actionAsk");
                    Check(button.Visible, "question button missing");
                    if (n == 0)
                    {
                        ((Button)Find(f,"ink-box")).PerformClick();
                        var surface=Find(f,"captureInkCanvas");
                        foreach(int message in new[] {0x201,0x200,0x202})
                        {
                            var p=message==0x201 ? new Point(12,12) : new Point(48,42);
                            SendMessage(surface.Handle,message,(IntPtr)(message==0x202 ? 0 : 1),(IntPtr)((p.Y<<16)|p.X));
                        }
                        // Save only the test window's own pixels and the toolbar drawn over that window.
                        var crop = target.RectangleToScreen(target.ClientRectangle);
                        f.Update();
                        using (var bmp = new Bitmap(crop.Width, crop.Height)) using (var g = Graphics.FromImage(bmp))
                        {
                            g.CopyFromScreen(crop.Location, Point.Empty, crop.Size);
                            bmp.Save(Path.Combine(output, "selection.png"));
                        }
                    }
                    button.PerformClick();
                }
                catch (Exception ex)
                {
                    failure = ex;
                    f.DialogResult = DialogResult.Cancel;
                }
            };
            timer.Start();
            start();
            timer.Stop();
            if (failure != null)
                throw failure;
        }
    }
    [STAThread]
    public static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        int code = 1;
        EventHandler run = null;
        run = (s, e) =>
        {
            Application.Idle -= run;
            try
            {
                code = Run(args);
            }
            finally
            {
                Application.ExitThread();
            }
        };
        Application.Idle += run;
        Application.Run();
        return code;
    }
    static int Run(string[] args)
    {
        output = args[0];
        try
        {
            var assembly = Assembly.LoadFrom(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "FlyPin.exe"));
            var work = assembly.GetType("Workbench", true);
            using (var app = (Form)Activator.CreateInstance(work, true)) using (
                var target =
                    new Form { Text = "FlyPin 测试练习", StartPosition = FormStartPosition.CenterScreen,
                               ClientSize = new Size(660, 320), TopMost = true, BackColor = Color.FromArgb(40, 98, 120),
                               AutoScaleMode = AutoScaleMode.None }) using (var question = new Label {
                AutoSize = true, Location = new Point(336, 91), ForeColor = Color.White, Text = "6 × 7 = ?"
            })
            {
                target.Controls.Add(question);
                target.Show();
                target.Activate();
                target.Refresh();
                Application.DoEvents();
                Thread.Sleep(200);
                Select(
                    () =>
                        work.GetMethod("CaptureNew", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(app, null),
                    target, null, 0, false);
                var chat = Window("ScreenshotChat");
                Check(chat != null && chat.Visible, "question did not open");
                using (var configure = new System.Windows.Forms.Timer { Interval = 60 })
                {
                    configure.Tick += (sender, evt) =>
                    {
                        var dialog = Application.OpenForms.Cast<Form>().FirstOrDefault(f => f.Text == "问答模型连接");
                        if (dialog == null)
                            return;
                        configure.Stop();
                        Find(dialog, "key").Text = "fixture-only";
                        ((Button)dialog.AcceptButton).PerformClick();
                    };
                    configure.Start();
                    ((Button)Find(chat, "connection")).PerformClick();
                }
                ((TextBox)Find(chat, "rules")).Text = "只给出答案";
                ((Button)Find(chat, "send")).PerformClick();
                string file = Path.Combine(output, "received-0.png");
                Until(() => File.Exists(file), "first screenshot not sent");
                question.Text = "9 + 6 = ?";
                target.BackColor = Color.FromArgb(119, 75, 54);
                target.Refresh();
                chat.Location = target.PointToScreen(new Point(90, 50));
                chat.Activate();
                Application.DoEvents();
                Select(() => ((Button)Find(chat, "nextCapture")).PerformClick(), target, chat, 1, false);
                Check(Object.ReferenceEquals(chat, Window("ScreenshotChat")), "second screenshot opened another chat");
                var transcript = (RichTextBox)Find(chat, "conversation");
                Until(() => transcript.Text.Contains("15"), "missing second answer: " + transcript.Text);
                var box = (TextBox)Find(chat, "question");
                box.Text = "把两次答案相加";
                ((Button)Find(chat, "send")).PerformClick();
                Until(() => transcript.Text.Contains("503"), "HTTP failure not displayed");
                ((Button)Find(chat, "send")).PerformClick();
                Until(() => transcript.Text.Contains("57"), "follow-up lost during retry");
                Select(() => ((Button)Find(chat, "nextCapture")).PerformClick(), target, chat, 2, true);
                Check(chat.Visible && transcript.Text.Contains("42"), "cancel lost conversation");
                chat.Location = Screen.PrimaryScreen.WorkingArea.Location + new Size(20, 20);
                chat.Activate();
                chat.Refresh();
                Application.DoEvents();
                Thread.Sleep(150);
                var client = chat.RectangleToScreen(chat.ClientRectangle);
                using (var shot = new Bitmap(client.Width, client.Height)) using (var g = Graphics.FromImage(shot))
                {
                    g.CopyFromScreen(client.Location, Point.Empty, client.Size);
                    shot.Save(Path.Combine(output, "chat.png"));
                }
                Check(File.ReadAllText(Path.Combine(output, "count.txt")) == "4", "cancel sent request");
                box.Text = "稍后回答";
                ((Button)Find(chat, "send")).PerformClick();
                Until(() => File.Exists(Path.Combine(output, "last-request.txt")), "final request not started");
                chat.Close();
                Until(() => File.Exists(Path.Combine(output, "aborted.txt")),
                      "closing the chat did not cancel the request");
                for (int i = 0; i < 2; i++)
                    using (var img = new Bitmap(Path.Combine(output, "received-" + i + ".png")))
                    {
                        Check(img.Size == new Size(184, 94), "wrong adjusted size: " + img.Size);
                        if(i==0) Check(img.GetPixel(30,12).ToArgb()==Color.FromArgb(216,74,47).ToArgb(),
                                      "received screenshot lost inline annotation");
                        Color expected = i == 0 ? Color.FromArgb(40, 98, 120) : Color.FromArgb(119, 75, 54);
                        var actual = img.GetPixel(2, 2);
                        Check(actual.ToArgb() == expected.ToArgb(), "incorrect crop/overlay present: " + actual);
                    }
                Check(File.ReadAllText(Path.Combine(output, "count.txt")) == "5", "unexpected network request");
                Check(File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "env/data/settings.xml"))
                          .Contains("只给出答案"),
                      "prompt not saved");
                Check(!File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "env/data/settings.xml"))
                           .Contains("fixture-only"),
                      "secret persisted");
            }
            File.WriteAllText(Path.Combine(output, "chat-test.txt"),
                              "PASS: resize corner, edge, move, toolbar, chat excluded from captures, queue, two " +
                                  "images, pixel-checked inline rectangle in received PNG, history, shared prompt, follow-up, retry and cancellation.");
            return 0;
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(output, "chat-test.txt"), ex.ToString());
            return 1;
        }
    }
}
