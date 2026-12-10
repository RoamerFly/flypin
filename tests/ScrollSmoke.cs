using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

internal static class ScrollSmoke
{
    const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    [DllImport("user32")]
    static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
    delegate bool ScanWindow(IntPtr window,IntPtr state);
    [DllImport("user32")] static extern bool EnumWindows(ScanWindow scan,IntPtr state);
    [DllImport("user32")] static extern bool EnumChildWindows(IntPtr window,ScanWindow scan,IntPtr state);
    [DllImport("user32")] static extern int GetWindowThreadProcessId(IntPtr window,out int pid);
    [DllImport("user32")] static extern int GetDlgCtrlID(IntPtr window);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr window,StringBuilder text,int length);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr window,uint message,IntPtr w,string text);
    [DllImport("user32")] static extern bool PostMessage(IntPtr window,int message,IntPtr w,IntPtr l);
    static string output;
    static void Check(bool result, string text)
    {
        if (!result)
            throw new InvalidOperationException(text);
    }
    static void Pump(int ms)
    {
        var timer = Stopwatch.StartNew();
        while (timer.ElapsedMilliseconds < ms)
        {
            Application.DoEvents();
            System.Threading.Thread.Sleep(10);
        }
    }
    static void SaveFromControl(Form controller, string path, string button)
    {
        int pid=Process.GetCurrentProcess().Id;
        var watch=Stopwatch.StartNew();
        using (var timer=new Timer {Interval=90})
        {
            timer.Tick+=(s,e)=>{
                IntPtr field=IntPtr.Zero,save=IntPtr.Zero;
                EnumWindows((h,l)=>{
                    int owner;
                    GetWindowThreadProcessId(h,out owner);
                    if(owner!=pid) return true;
                    EnumChildWindows(h,(child,state)=>{
                        int id=GetDlgCtrlID(child);
                        if(id==1001)
                        {
                            var value=new StringBuilder(128);
                            GetWindowText(child,value,value.Capacity);
                            if(value.ToString().StartsWith("长截图",StringComparison.Ordinal)) field=child;
                        }
                        if(id==1) save=child;
                        return field==IntPtr.Zero || save==IntPtr.Zero;
                    },IntPtr.Zero);
                    if(field!=IntPtr.Zero && save!=IntPtr.Zero) return false;
                    field=save=IntPtr.Zero;
                    return true;
                },IntPtr.Zero);
                Check(watch.ElapsedMilliseconds<4000,"long capture saved-file dialog missing");
                if(field==IntPtr.Zero || save==IntPtr.Zero) return;
                timer.Stop();
                SendMessage(field,0xC,IntPtr.Zero,path);
                SendMessage(field,0xB1,(IntPtr)(path.Length-1),(IntPtr)path.Length);
                SendMessage(field,0x102,(IntPtr)path[path.Length-1],(IntPtr)1);
                PostMessage(save,0xF5,IntPtr.Zero,IntPtr.Zero);
            };
            timer.Start();
            ((Button)controller.Controls.Find(button,true).Single()).PerformClick();
        }
        Check(File.Exists(path),"long capture file was not saved");
        if(button=="splitPdf") Check(controller.Visible,"PDF closed the long capture controller");
    }
    // A real window scrolls a document behind leading and trailing fixed bands.
    // The source bitmap is the independent oracle for every output pixel.
    sealed class Document : Control
    {
        internal readonly bool Horizontal;
        internal readonly Bitmap Expected;
        internal readonly ScrollBar Bar;
        internal int Wheels;
        internal Action Report;
        internal const int Extra = 167, Front = 25, Back = 17;
        internal Document(bool horizontal)
        {
            Horizontal = horizontal;
            Size = new Size(330, 194);
            DoubleBuffered = true;
            Bar = horizontal ? (ScrollBar) new HScrollBar() : new VScrollBar();
            Bar.Minimum = 0;
            Bar.LargeChange = 40;
            Bar.Maximum = Extra + Bar.LargeChange - 1;
            Bar.ValueChanged += (s, e) => Refresh();
            Expected = new Bitmap(Width + (horizontal ? Extra : 0), Height + (horizontal ? 0 : Extra));
            using (var g = Graphics.FromImage(Expected))
            {
                var random = new Random(32);
                g.Clear(Color.FromArgb(243, 246, 238));
                int length = horizontal ? Expected.Width : Expected.Height;
                for (int n = Front; n < length - Back; n++)
                {
                    using (var pen = new Pen(
                               Color.FromArgb(random.Next(180), random.Next(200), random.Next(174)))) if (horizontal)
                        g.DrawLine(pen, n, 10, n, 65);
                    else g.DrawLine(pen, 12, n, 112, n);
                }
                for (int n = Front + 3; n < length - Back; n += 56)
                    g.DrawString(n.ToString(), SystemFonts.MessageBoxFont, Brushes.DarkSlateGray, horizontal ? n : 140,
                                 horizontal ? 90 : n);
                g.FillRectangle(Brushes.DarkSlateBlue,
                                horizontal ? new Rectangle(0, 0, Front, Height) : new Rectangle(0, 0, Width, Front));
                g.FillRectangle(Brushes.DarkCyan, horizontal ? new Rectangle(length - Back, 0, Back, Height)
                                                             : new Rectangle(0, length - Back, Width, Back));
            }
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.DrawImageUnscaled(Expected, 0, 0);
            var middle = Horizontal ? new Rectangle(Front, 0, Width - Front - Back, Height)
                                    : new Rectangle(0, Front, Width, Height - Front - Back);
            g.SetClip(middle);
            g.DrawImageUnscaled(Expected, Horizontal ? -Bar.Value : 0, Horizontal ? 0 : -Bar.Value);
            g.ResetClip();
            g.SetClip(Horizontal ? new Rectangle(Width - Back, 0, Back, Height)
                                 : new Rectangle(0, Height - Back, Width, Back));
            g.DrawImageUnscaled(Expected, Horizontal ? -Extra : 0, Horizontal ? 0 : -Extra);
        }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == (Horizontal ? 0x20e : 0x20a))
            {
                int delta = (short)(m.WParam.ToInt64() >> 16);
                Wheels++;
                int step = Math.Sign(delta) * (Horizontal ? 37 : -37);
                Bar.Value = Math.Max(0, Math.Min(Extra, Bar.Value + step));
                if (Report != null)
                    Report();
                return;
            }
            base.WndProc(ref m);
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing)
                Expected.Dispose();
            base.Dispose(disposing);
        }
    }
    static IntPtr Coordinates(Point p)
    {
        return (IntPtr)((p.X & 65535) | (p.Y << 16));
    }
    static string Artifact(bool horizontal, string suffix)
    {
        return Path.Combine(output, (horizontal ? "horizontal" : "vertical") + suffix);
    }
    static void Fixture(bool horizontal, int driverId)
    {
        using (var target = new Form { FormBorderStyle = FormBorderStyle.None, TopMost = true,
                                       StartPosition = FormStartPosition.Manual, AutoScaleMode = AutoScaleMode.None,
                                       ClientSize = new Size(358, 221),
                                       Text = "FlyPin scroll test document" }) using (var supervisor = new Timer {
            Interval = 500
        }) using (var parent = Process.GetProcessById(driverId)) using (var page = new Document(horizontal))
        {
            var work = Screen.PrimaryScreen.WorkingArea;
            target.Location = new Point(work.Right - target.Width - 70, work.Bottom - target.Height - 80);
            page.Location = new Point(3, 3);
            page.Bar.Bounds = horizontal ? new Rectangle(3, 201, 330, 16) : new Rectangle(337, 3, 16, 194);
            target.Controls.AddRange(new Control[] { page, page.Bar });
            page.Report = () =>
                File.WriteAllText(Artifact(horizontal, "-events.txt"), page.Bar.Value + " " + page.Wheels);
            target.Shown += (s, e) =>
            {
                var area = page.RectangleToScreen(page.ClientRectangle);
                page.Expected.Save(Artifact(horizontal, "-expected.png"), ImageFormat.Png);
                page.Report();
                File.WriteAllText(Artifact(horizontal, "-region.txt"), area.X + " " + area.Y + " " + area.Width + " " +
                                                                           area.Height + " " + page.Handle.ToInt64());
            };
            supervisor.Tick += (s, e) =>
            {
                if (parent.HasExited)
                    target.Close();
            };
            supervisor.Start();
            Application.Run(target);
        }
    }
    static void Run(Form app, bool horizontal, bool trim = false)
    {
        string name = horizontal ? "horizontal" : "vertical";
        string directFile=Path.Combine(output,"vertical-direct.png");
        using (var target = Process.Start(Application.ExecutablePath,
                                          "fixture " + name + " " + Process.GetCurrentProcess().Id + " \"" + output +
                                              "\"")) using (var driver = new Timer { Interval = 75 })
        try
        {
            string ready = Artifact(horizontal, "-region.txt");
            var startup = Stopwatch.StartNew();
            while (!File.Exists(ready) && !target.HasExited && startup.ElapsedMilliseconds < 5000)
                Pump(30);
            Pump(180);
            var values = File.ReadAllText(ready).Split(' ').Select(long.Parse).ToArray();
            var area = new Rectangle((int)values[0], (int)values[1], (int)values[2], (int)values[3]);
            var docWindow = new IntPtr(values[4]);
            int wheels = 0;
            int state = 0;
            var elapsed = Stopwatch.StartNew();
            driver.Tick += (s, e) =>
            {
                var form = Application.OpenForms.Cast<Form>().FirstOrDefault(
                    f => f.Visible && (f.GetType().Name == "Selector" || f.Text == "FlyPin · 长截图"));
                Check(elapsed.ElapsedMilliseconds < 18000, "UI timeout " + name + " stage " + state);
                if (form == null)
                    return;
                if (state == 0 && form.GetType().Name == "Selector")
                {
                    state++;
                    var a = Coordinates(form.PointToClient(area.Location));
                    var b = Coordinates(form.PointToClient(new Point(area.Right, area.Bottom)));
                    SendMessage(form.Handle, 0x201, (IntPtr)1, a);
                    SendMessage(form.Handle, 0x200, (IntPtr)1, b);
                    SendMessage(form.Handle, 0x202, IntPtr.Zero, b);
                    if (horizontal)
                        ((Button)form.Controls.Find("actionLong", true).Single()).PerformClick();
                    else
                    {
                        var msg = Message.Create(form.Handle, 0x100, (IntPtr)Keys.L, IntPtr.Zero);
                        form.GetType().GetMethod("ProcessCmdKey", Members).Invoke(form, new object[] { msg, Keys.L });
                    }
                    return;
                }
                if (form.Text != "FlyPin · 长截图")
                    return;
                var auto = (CheckBox)form.Controls.Find("auto", true).Single();
                if (state == 1)
                {
                    state++;
                    if (horizontal)
                    {
                        var select = form.Controls.Find("direction", true).Single();
                        var index = select.GetType().GetProperty("SelectedIndex");
                        if (trim)
                            Check((int)index.GetValue(select, null) == 1, "configured default direction");
                        else
                            index.SetValue(select, 1, null);
                    }
                    Check(auto.Enabled, "auto unavailable");
                    auto.Checked = true;
                }
                if (state == 2 && !auto.Checked)
                {
                    var status = form.Controls.Find("progress", true).Single();
                    var events =
                        File.ReadAllText(Artifact(horizontal, "-events.txt")).Split(' ').Select(int.Parse).ToArray();
                    wheels = events[1];
                    Check(events[0] == Document.Extra && wheels >= 7 && status.Text.Contains("连续未变"),
                          name + " stopped at " + events[0] + " after " + wheels + " wheel events: " + status.Text);
                    var preview = (PictureBox)form.Controls.Find("preview", true).Single();
                    Check(preview.Image != null, "missing preview");
                    using (var screen = new Bitmap(form.Width, form.Height))
                    {
                        form.DrawToBitmap(screen, new Rectangle(Point.Empty, screen.Size));
                        screen.Save(Path.Combine(output, name + "-controller.png"));
                    }
                    if (trim)
                    {
                        state = 4;
                        SendMessage(docWindow, 0x20e, (IntPtr)(-120 << 16), Coordinates(area.Location));
                        return;
                    }
                    state++;
                    driver.Stop();
                    if(!horizontal)
                    {
                        SaveFromControl(form,Path.Combine(output,"vertical-controller.pdf"),"splitPdf");
                        SaveFromControl(form,directFile,"saveLong");
                    }
                    else ((Button)form.Controls.Find("copyLong", true).Single()).PerformClick();
                }
                if (state == 4 && form.Controls.Find("progress", true)
                                      .Single()
                                      .Text.Contains((area.Width + Document.Extra - 37) + " ×"))
                {
                    state = 3;
                    driver.Stop();
                    ((Button)form.Controls.Find("pinLong", true).Single()).PerformClick();
                }
            };
            driver.Start();
            app.GetType().GetMethod("CaptureNew", Members).Invoke(app, null);
            driver.Stop();
            Check(state == 3, "incomplete " + name);
            Check(!app.Visible,"direct long capture showed the workbench");
            var pin=trim ? Application.OpenForms.Cast<Form>().Single(f=>f.GetType().Name=="Pin") : null;
            using(var actual=!horizontal ? new Bitmap(directFile) : trim ?
                (Bitmap)pin.GetType().GetMethod("Snapshot",Members).Invoke(pin,null) : (Bitmap)Clipboard.GetImage())
            {
                Check(actual!=null,"direct long capture did not deliver output");
                actual.Save(Path.Combine(output, name + ".png"), ImageFormat.Png);
                var backup=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"env/data/archives",actual.Width+"x"+actual.Height+".png");
                using(var archived=new Bitmap(backup))
                {
                    Check(archived.Size==actual.Size,"archive size");
                    for(int y=0;y<actual.Height;y++) for(int x=0;x<actual.Width;x++)
                        Check(archived.GetPixel(x,y).ToArgb()==actual.GetPixel(x,y).ToArgb(),"long archive differs");
                }
                using (var expected = new Bitmap(Artifact(horizontal, "-expected.png")))
                {
                    Check(actual.Size == new Size(expected.Width - (trim ? 37 : 0), expected.Height),
                          "size " + actual.Size + " vs " + expected.Size);
                    for (int y = 0; y < actual.Height; y++)
                        for (int x = 0; x < actual.Width; x++)
                            Check(actual.GetPixel(x, y).ToArgb() ==
                                      expected.GetPixel(trim && x >= actual.Width - Document.Back ? x + 37 : x, y).ToArgb(),
                                  "pixel mismatch " + name + " at " + x + "," + y);
                }
                File.AppendAllText(Path.Combine(output, "scroll.txt"),
                                   name + " PASS: " + actual.Width + " x " + actual.Height + ", " +
                                       (actual.Width * actual.Height) + " pixels, " + wheels +
                                       " forward wheel events to automatic stop, fixed bands" +
                                       (trim ? ", then manual reverse by 37 px and direct pin.\r\n" :
                                        horizontal ? ", direct clipboard image.\r\n" : ", direct PNG and paged PDF.\r\n"));
            }
            if(pin!=null) pin.Close();
        }
        finally
        {
            if (!target.HasExited)
            {
                target.CloseMainWindow();
                if (!target.WaitForExit(1500))
                    target.Kill();
            }
        }
    }
    static System.Collections.Generic.IEnumerable<Control> Children(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            yield return child;
            foreach (var node in Children(child))
                yield return node;
        }
    }
    static void ConfigureReverse(Form app)
    {
        using (var driver = new Timer { Interval = 80 })
        {
            driver.Tick += (s, e) =>
            {
                var dialog =
                    Application.OpenForms.Cast<Form>().FirstOrDefault(f => f.GetType().Name == "SettingsWindow");
                if (dialog == null)
                    return;
                driver.Stop();
                Children(dialog).OfType<Button>().Single(b => b.Text == "截图").PerformClick();
                var toggle = Children(dialog).OfType<CheckBox>().Single(c => c.AccessibleName == "反向滚动时裁去末端");
                var axis = Children(dialog).Single(c => c.AccessibleName == "默认拼接方向");
                Check(!toggle.Checked, "default trim unexpectedly enabled");
                toggle.Checked = true;
                axis.GetType().GetProperty("SelectedIndex").SetValue(axis, 1, null);
                Children(dialog).OfType<Button>().Single(b => b.Text == "应用设置").PerformClick();
            };
            driver.Start();
            app.GetType().GetMethod("Settings", Members).Invoke(app, null);
        }
        var prefs = Preferences.Read(Preferences.FilePath);
        Check(prefs.LongHorizontal && prefs.LongTrimReverse, "saved settings");
    }
    static void MatchChecks()
    {
        const int w = 180, h = 120, delta = 43;
        using (var document = new Bitmap(w, h + delta))
        {
            var random = new Random(721);
            for (int y = 0; y < document.Height; y++)
                for (int x = 0; x < w; x++)
                    document.SetPixel(x, y,
                                      random.Next(2) == 0 ? Color.FromArgb(120, 0, 0) : Color.FromArgb(0, 140, 0));
            using (var first = document.Clone(new Rectangle(0, 0, w, h), document.PixelFormat)) using (
                var next = document.Clone(new Rectangle(0, delta, w, h),
                                          document.PixelFormat)) using (var unrelated = new Bitmap(w, h))
            {
                using (var g = Graphics.FromImage(first)) g.FillRectangle(Brushes.Black, 0, 0, 32, h);
                using (var g = Graphics.FromImage(next)) g.FillRectangle(Brushes.White, 0, 0, 32, h);
                using (var g = Graphics.FromImage(unrelated)) g.Clear(Color.SlateBlue);
                var type = typeof(Review).Assembly.GetType("LongCapture");
                var append = type.GetMethod("Append", new[] { typeof(Bitmap) });
                using (var capture = (IDisposable)Activator.CreateInstance(type, first))
                {
                    Check((int)append.Invoke(capture, new object[] { unrelated }) == -1, "accepted unrelated screen");
                    Check((int)append.Invoke(capture, new object[] { next }) == delta,
                          "independent bands did not recover exact shift");
                    Check((int)append.Invoke(capture, new object[] { next }) == 0, "duplicate accepted");
                    using (var result = (Bitmap)type.GetMethod("Finish").Invoke(capture, null))
                    {
                        Check(result.Size == document.Size, "dynamic output size");
                        for (int y = 0; y < document.Height; y++)
                            for (int x = 32; x < w; x++)
                                Check(result.GetPixel(x, y).ToArgb() == document.GetPixel(x, y).ToArgb(),
                                      "dynamic fixture lost body pixels");
                    }
                }
            }
        }
        File.WriteAllText(Path.Combine(output, "matching.txt"),
                          "PASS: rejected unrelated frame, recovered last good alignment, matched equal-luminance " +
                          "red/green content with a changing 32-pixel sidebar, checked all 24,124 unaffected pixels, " +
                          "duplicate did not grow output.");
    }
    [STAThread]
    static int Main(string[] args)
    {
        output = args[args.Length - 1];
        try
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) =>
            {
                File.WriteAllText(Path.Combine(args[args.Length - 1], "error.txt"), e.Exception.ToString());
                Environment.Exit(1);
            };
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (args[0] == "fixture")
            {
                Fixture(args[1] == "horizontal", int.Parse(args[2]));
                return 0;
            }
            MatchChecks();
            using (var app = (Form)Activator.CreateInstance(typeof(Review).Assembly.GetType("Workbench"), true))
            {
                app.Show();
                Pump(100);
                Run(app, false);
                Run(app, true);
                output = Path.Combine(output, "trim");
                Directory.CreateDirectory(output);
                ConfigureReverse(app);
                Run(app, true, true);
            }
            return 0;
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(args[args.Length - 1], "error.txt"), ex.ToString());
            return 1;
        }
    }
}
