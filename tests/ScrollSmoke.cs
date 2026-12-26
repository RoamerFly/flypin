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
    [DllImport("dwmapi.dll")] static extern int DwmFlush();
    [StructLayout(LayoutKind.Sequential)]
    struct CursorInfo
    {
        public int Size, Flags;
        public IntPtr Handle;
        public Point Position;
    }
    [DllImport("user32")] static extern bool GetCursorInfo(ref CursorInfo info);
    static void RecordPointer(string phase, Rectangle area)
    {
        var info = new CursorInfo { Size = Marshal.SizeOf(typeof(CursorInfo)) };
        Check(GetCursorInfo(ref info), "Cannot read pointer state");
        var relative = new Point(info.Position.X - area.X, info.Position.Y - area.Y);
        File.AppendAllText(Path.Combine(output, "pointer.txt"),
            phase + " relative=" + relative + " flags=" + info.Flags + " handle=" + info.Handle +
            " size=" + SystemInformation.CursorSize + Environment.NewLine);
    }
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
                var modern=Application.OpenForms.Cast<Form>().FirstOrDefault(f=>f.GetType().Name=="ImageSaveWindow");
                if(modern!=null){
                    timer.Stop();
                    ((TextBox)modern.Controls.Find("saveFolder",true).Single()).Text=Path.GetDirectoryName(path);
                    ((TextBox)modern.Controls.Find("saveFilename",true).Single()).Text=Path.GetFileNameWithoutExtension(path);
                    var selector=modern.GetType().GetField("format",Members).GetValue(modern);
                    selector.GetType().GetProperty("SelectedIndex").SetValue(selector,0,null);
                    ((Button)modern.Controls.Find("saveImage",true).Single()).PerformClick();
                    return;
                }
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
                SendMessage(field,0xB1,IntPtr.Zero,new IntPtr(-1)); // Select the existing filename.
                SendMessage(field,0xC2,(IntPtr)1,"\""+path+"\""); // Replace it in one edit notification.
                PostMessage(save,0xF5,IntPtr.Zero,IntPtr.Zero);
            };
            timer.Start();
            var control = (Button)controller.Controls.Find(button,true).Single();
            control.PerformClick();
            while (!File.Exists(path) && watch.ElapsedMilliseconds < 9000)
                Pump(50);

            while (button == "splitPdf" && !control.Enabled && watch.ElapsedMilliseconds < 9000)
                Pump(50);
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
        internal Document(bool horizontal, Size? viewport = null)
        {
            Horizontal = horizontal;
            Size = viewport ?? new Size(330, 194);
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
                    else g.DrawLine(pen, 12, n, viewport.HasValue ? Width - 12 : 112, n);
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
    static void SelectRegion(Form selector, Rectangle area)
    {
        var a = Coordinates(selector.PointToClient(area.Location));
        var b = Coordinates(selector.PointToClient(new Point(area.Right, area.Bottom)));
        SendMessage(selector.Handle, 0x201, (IntPtr)1, a);
        SendMessage(selector.Handle, 0x200, (IntPtr)1, b);
        SendMessage(selector.Handle, 0x202, IntPtr.Zero, b);
    }
    static void TrayCommand(Form app, string name)
    {
        var menu = (ContextMenuStrip)app.GetType().GetProperty("TrayMenu", Members).GetValue(app, null);
        app.GetType().GetMethod("FillMenu", Members).Invoke(app, new object[] { menu });
        menu.Items.OfType<ToolStripMenuItem>().Single(item => item.Text == name).PerformClick();
    }
    static void WaitForLongClose()
    {
        var elapsed = Stopwatch.StartNew();
        while (Application.OpenForms.Cast<Form>().Any(f => f.Text == "FlyPin · 长截图"))
        {
            Check(elapsed.ElapsedMilliseconds < 30000, "modeless long capture did not close");
            Pump(25);
        }
        Pump(25);
    }
    static void CloseFromTray(Form app, Rectangle area)
    {
        using (var driver = new Timer { Interval = 70 })
        {
            var elapsed = Stopwatch.StartNew();
            int stage = 0;
            driver.Tick += (s, e) =>
            {
                Check(elapsed.ElapsedMilliseconds < 6000, "tray cancellation/reopen timeout");
                var forms = Application.OpenForms.Cast<Form>().Where(f => f.Visible).ToArray();
                var picker = forms.FirstOrDefault(f => f.GetType().Name == "Selector");
                if (stage == 0 && picker != null)
                {
                    SelectRegion(picker, area);
                    stage = 1;
                    ((Button)picker.Controls.Find("actionLong", true).Single()).PerformClick();
                }
                else if (stage == 1 && forms.Any(f => f.Text == "FlyPin · 长截图"))
                {
                    stage = 2;
                    TrayCommand(app, "结束长截图");
                }
                else if (stage == 2 && picker != null)
                {
                    stage = 3;
                    driver.Stop();
                    picker.DialogResult = DialogResult.Cancel;
                }
            };
            driver.Start();
            var capture = app.GetType().GetMethod("CaptureNew", Members);
            capture.Invoke(app, null);
            WaitForLongClose();
            Check(stage == 2, "tray command did not end the long screenshot");
            capture.Invoke(app, null);
            Check(stage == 3, "ordinary capture did not reopen after long capture cancellation");
        }
    }
    static string Artifact(bool horizontal, string suffix)
    {
        return Path.Combine(output, (horizontal ? "horizontal" : "vertical") + suffix);
    }
    sealed class PointerHighlight : Form
    {
        internal PointerHighlight()
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.DeepSkyBlue;
            Opacity = .65;
            TopMost = true;
            ShowInTaskbar = false;
        }
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get { var p = base.CreateParams; p.ExStyle |= 0x08000020; return p; }
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            Cursors.Arrow.Draw(e.Graphics,new Rectangle(6,4,32,32));
        }
    }
    static void Fixture(bool horizontal, int driverId, bool large, bool presentation, bool upward)
    {
        var work = Screen.PrimaryScreen.WorkingArea;
        using (var highlight = new PointerHighlight())
        using (var target = new Form { FormBorderStyle = FormBorderStyle.None, TopMost = true,
                                       StartPosition = FormStartPosition.Manual, AutoScaleMode = AutoScaleMode.None,
                                       ClientSize = large || presentation ? work.Size : new Size(358, 221),
                                       BackColor = Color.FromArgb(209, 227, 224),
                                       Text = "FlyPin scroll test document" }) using (var supervisor = new Timer {
            Interval = 500
        }) using (var parent = Process.GetProcessById(driverId)) using (
            var page = new Document(horizontal, large ? new Size(work.Width - 25, work.Height - 10) : (Size?)null))
        {
            target.Location = large || presentation ? work.Location : new Point(work.Right - target.Width - 70, work.Bottom - target.Height - 80);
            page.Location = presentation ? new Point(work.Width / 2 - 180, work.Height / 2 - 125) : new Point(3, 3);
            page.Bar.Bounds = horizontal ? new Rectangle(page.Left, page.Bottom + 4, page.Width, 16) :
                                           new Rectangle(page.Right + 4, page.Top, 16, page.Height);
            target.Controls.AddRange(new Control[] { page, page.Bar });
            page.Report = () =>
                File.WriteAllText(Artifact(horizontal, "-events.txt"), page.Bar.Value + " " + page.Wheels);
            target.Shown += (s, e) =>
            {
                var area = page.RectangleToScreen(page.ClientRectangle);
                if (presentation)
                {
                    // Windows runners without a physical mouse can start with a hidden cursor.
                    // Show it on the owning UI thread and restore the display count on exit.
                    Cursor.Show();
                    target.FormClosed += (sender, args) => Cursor.Hide();
                    page.Cursor = Cursors.Hand;
                    highlight.Bounds = new Rectangle(area.X + area.Width / 2 - 27, area.Y + area.Height / 2 - 19, 54, 38);
                    highlight.Show(target);
                }
                if (upward) page.Bar.Value = Document.Extra;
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
    static void RecordPresentation(Form toolbar, Form preview, Rectangle area)
    {
        var composed = Rectangle.Union(area, Rectangle.Union(toolbar.Bounds, preview.Bounds));
        composed.Inflate(18, 18);
        composed.Intersect(Screen.FromRectangle(area).WorkingArea);
        DwmFlush();
        using (var frame = new Bitmap(composed.Width, composed.Height))
        using (var graphics = Graphics.FromImage(frame))
        {
            graphics.CopyFromScreen(composed.Location, Point.Empty, composed.Size);
            frame.Save(Path.Combine(output, "long-capture-live.png"), ImageFormat.Png);
        }
    }

    static void Run(Form app, bool horizontal, bool trim = false, bool large = false, bool quick = false, bool presentation = false, bool upward = false)
    {
        var initialPointer = Cursor.Position;
        string name = horizontal ? "horizontal" : "vertical";
        string directFile = quick ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"env/data/quicks/long-330x361.png")
                                  : Path.Combine(output,"vertical-direct.png");
        using (var target = Process.Start(Application.ExecutablePath,
                                          "fixture " + (large ? "large" : presentation ? "layout" : upward ? "up" : name) + " " + Process.GetCurrentProcess().Id + " \"" + output +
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
            Cursor.Position = new Point(area.Right + 2, area.Bottom + 2);
            var docWindow = new IntPtr(values[4]);
            int wheels = 0;
            int state = 0;
            var elapsed = Stopwatch.StartNew();
            driver.Tick += (s, e) =>
            {
                var form = Application.OpenForms.Cast<Form>().FirstOrDefault(
                    f => f.Visible && (f.GetType().Name == "Selector" || f.Text == "FlyPin · 长截图"));
                Check(elapsed.ElapsedMilliseconds < 18000, "UI timeout " + name + " stage " + state + " " + (form == null ? "no panel; status="+((Control)app.GetType().GetField("status",Members).GetValue(app)).Text+"; forms="+string.Join(" / ",Application.OpenForms.Cast<Form>().Select(f=>f.Text)) : form.Text + " " + string.Join(",", form.Controls.Find("progress", true).Select(c=>c.Text))));
                if (form == null)
                    return;
                if (state == 0 && form.GetType().Name == "Selector")
                {
                    state++;
                    SelectRegion(form, area);
                    if (horizontal || large)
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
                    if (!auto.Enabled)
                        return;
                    var shade = Application.OpenForms.Cast<Form>().Single(f => f.Name == "longCaptureShade");
                    Check(!form.Modal && app.Enabled && shade.Bounds == SystemInformation.VirtualScreen && form.Owner == shade,
                          "long capture disabled the workbench or covered the desktop");
                    var view = shade.PointToClient(new Point(area.Left + area.Width / 2, area.Top + area.Height / 2));
                    Check(shade.Visible && shade.Region != null && !shade.Region.IsVisible(view),
                          "the dimming layer covered the live selection");
                    Check(form.Height < 70 && (large || !form.Bounds.IntersectsWith(area)),
                          "the toolbar did not dock near the selection");
                    var panel = form.OwnedForms.Single(f => f.Name == "longPreviewWindow");
                    if (!large)
                        Check(panel.Visible && !panel.Bounds.IntersectsWith(area) && !panel.Bounds.IntersectsWith(form.Bounds),
                              "the preview did not dock independently");
                    if (large)
                    {
                        var commands = (System.Collections.IDictionary)app.GetType().GetField("commands", Members).GetValue(app);
                        Check(commands.Contains(1), "isolated capture hotkey was not registered");
                        form.Location = new Point(SystemInformation.VirtualScreen.Right + 50, form.Top);
                        state = 6;
                        SendMessage(app.Handle, 0x0312, (IntPtr)1, (IntPtr)(((int)Keys.F10 << 16) | 6));
                        return;
                    }
                    state = 5;
                    if (horizontal)
                    {
                        var select = form.Controls.Find("direction", true).Single();
                        var index = select.GetType().GetProperty("SelectedIndex");
                        if (trim)
                            Check((int)index.GetValue(select, null) == 1, "configured default direction");
                        else
                            index.SetValue(select, 1, null);
                    }
                }
                if (state == 6 && Screen.AllScreens.Any(screen => screen.WorkingArea.Contains(form.Bounds)))
                {
                    state = 7;
                    TrayCommand(app, "配置…");
                }
                if (state == 7)
                {
                    var settings = Application.OpenForms.Cast<Form>().FirstOrDefault(f => f.Visible && f.GetType().Name == "SettingsWindow");
                    if (settings == null)
                        return;
                    settings.Close();
                    if (Screen.AllScreens.Length == 1)
                    {
                        var panel = form.OwnedForms.Single(f => f.Name == "longPreviewWindow");
                        Check(!panel.Visible, "large selection preview should start collapsed on a single screen");
                        ((Button)form.Controls.Find("toggleLongPreview", true).Single()).PerformClick();
                        state = 8;
                    }
                    else state = 5;
                }
                if (state == 8 && form.OwnedForms.Any(f => f.Name == "longPreviewWindow" && f.Visible))
                    state = 5;
                if (state == 5 && auto.Enabled)
                {
                    if (upward)
                    {
                        state = 9;
                        SendMessage(docWindow, 0x20a, (IntPtr)(120 << 16), Coordinates(area.Location));
                        return;
                    }
                    if (presentation)
                    {
                        Cursor.Position = new Point(area.Left + 142, area.Top + 75);
                        RecordPointer("start", area);
                    }
                    state = 2;
                    auto.Checked = true;
                }
                if (state == 9 && form.Controls.Find("dimensions",true).Single().Text == "330 × 231")
                {
                    state = 2;
                    auto.Checked = true;
                }
                if (presentation && state == 2) RecordPointer(auto.Checked ? "scroll" : "stop", area);
                if (state == 2 && !auto.Checked)
                {
                    var status = form.Controls.Find("progress", true).Single();
                    var events =
                        File.ReadAllText(Artifact(horizontal, "-events.txt")).Split(' ').Select(int.Parse).ToArray();
                    wheels = events[1];
                    Check(events[0] == (upward ? 0 : Document.Extra) && wheels >= 7 && status.Text.Contains("连续未变"),
                          name + " stopped at " + events[0] + " after " + wheels + " wheel events: " + status.Text);
                    var panel = form.OwnedForms.Single(f => f.Name == "longPreviewWindow");
                    var preview = (PictureBox)panel.Controls.Find("preview", true).Single();
                    Check(preview.Image != null, "missing preview");
                    using (var screen = new Bitmap(form.Width, form.Height))
                    {
                        form.DrawToBitmap(screen, new Rectangle(Point.Empty, screen.Size));
                        screen.Save(Path.Combine(output, name + "-controller.png"));
                    }
                    if (panel.Visible)
                        using (var screen = new Bitmap(panel.Width, panel.Height))
                        {
                            panel.DrawToBitmap(screen, new Rectangle(Point.Empty, screen.Size));
                            screen.Save(Path.Combine(output, name + "-preview.png"));
                        }
                    if (presentation) RecordPresentation(form, panel, area);
                    if (trim)
                    {
                        state = 4;
                        SendMessage(docWindow, 0x20e, (IntPtr)(-120 << 16), Coordinates(area.Location));
                        return;
                    }
                    state++;
                    driver.Stop();
                    if(!horizontal && !upward)
                    {
                        if (quick)
                        {
                            var action = (Button)form.Controls.Find("ocrLong", true).Single();
                            var quickSave = (Button)form.Controls.Find("quickLong", true).Single();
                            bool observed = false;
                            using (var observer = new Timer { Interval = 50 })
                            {
                                observer.Tick += (sender, args) =>
                                {
                                    var dialog = Application.OpenForms.Cast<Form>().FirstOrDefault(f => f.Visible && f.Name == "ocrResult");
                                    if (dialog == null) return;
                                    observer.Stop();
                                    var source = (PictureBox)dialog.Controls.Find("ocrSource", true).Single();
                                    Check(source.Image.Size == new Size(330,361), "OCR did not receive the composed long image");
                                    observed = true;
                                    dialog.Close();
                                };
                                observer.Start();
                                action.PerformClick();
                                var waiting = Stopwatch.StartNew();
                                while (!quickSave.Enabled && waiting.ElapsedMilliseconds < 15000) Pump(40);
                            }
                            Check(observed && quickSave.Enabled, "long capture did not resume after closing the OCR dialog");
                            quickSave.PerformClick();
                        }
                        else
                        {
                            SaveFromControl(form,Path.Combine(output,"vertical-controller.pdf"),"splitPdf");
                            SaveFromControl(form,directFile,"saveLong");
                        }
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
            WaitForLongClose();
            driver.Stop();
            Check(state == 3, "incomplete " + name);
            Check(!app.Visible,"direct long capture showed the workbench");
            var pin=trim ? Application.OpenForms.Cast<Form>().Single(f=>f.GetType().Name=="Pin") : null;
            using(var actual=!horizontal && !upward ? new Bitmap(directFile) : trim ?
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
                    var finalCursor = new Rectangle(119, 58 + Document.Extra, 62, 62);
                    int cursorPixels = 0;
                    for (int y = 0; y < actual.Height; y++)
                        for (int x = 0; x < actual.Width; x++)
                        {
                            if (actual.GetPixel(x, y).ToArgb() ==
                                expected.GetPixel(trim && x >= actual.Width - Document.Back ? x + 37 : x, y).ToArgb()) continue;
                            Check(presentation && finalCursor.Contains(x, y), "pixel mismatch " + name + " at " + x + "," + y);
                            cursorPixels++;
                        }
                    if (presentation)
                    {
                        if (cursorPixels <= 12)
                        {
                            var samples = File.ReadAllLines(Path.Combine(output,"pointer.txt"));
                            throw new InvalidOperationException("missing final pointer: " + samples.First() + " / " + samples.Last());
                        }
                        File.AppendAllText(Path.Combine(output, "scroll.txt"),
                            "PASS: external blue pointer overlay removed; all " + cursorPixels +
                            " changed pixels confined to the single pointer at its final document position.\r\n");
                    }
                }
                File.AppendAllText(Path.Combine(output, "scroll.txt"),
                                   (upward ? "upward manual and automatic" : name) + " PASS: " + actual.Width + " x " + actual.Height + ", " +
                                       (actual.Width * actual.Height) + " pixels, " + wheels +
                                       " forward wheel events to automatic stop, fixed bands" +
                                       (trim ? ", then manual reverse by 37 px and direct pin.\r\n" :
                                       horizontal || upward ? ", direct clipboard image.\r\n" : quick ?
                                       ", quick save and original-image OCR preview.\r\n" : ", direct PNG and paged PDF.\r\n"));
            }
            if(pin!=null) pin.Close();
            if (large)
            {
                CloseFromTray(app, area);
                File.AppendAllText(Path.Combine(output, "scroll.txt"),
                    "PASS: the regular capture hotkey retrieved the off-screen long-capture panel, tray settings opened during the session, and tray cancel released ordinary capture.\r\n");
            }
        }
        finally
        {
            Cursor.Position = initialPointer;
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
    static void BidirectionalChecks()
    {
        var type = typeof(Review).Assembly.GetType("LongCapture");
        var append = type.GetMethod("Append", new[] { typeof(Bitmap) });
        using (var doc = new Document(false))
        using (var frame = new Bitmap(doc.Width, doc.Height))
        {
            int low = 78, high = 78, previous = 78;
            Action<int> render = offset => {
                using (var g = Graphics.FromImage(frame))
                {
                    g.DrawImageUnscaled(doc.Expected, 0, -offset);
                    g.SetClip(new Rectangle(0, 0, frame.Width, Document.Front));
                    g.DrawImageUnscaled(doc.Expected, 0, 0);
                    g.SetClip(new Rectangle(0, frame.Height - Document.Back, frame.Width, Document.Back));
                    g.DrawImageUnscaled(doc.Expected, 0, -Document.Extra);
                }
            };
            render(previous);
            using (var capture = (IDisposable)Activator.CreateInstance(type, frame))
            {
                foreach (int offset in new[] { 24, 78, 129, 91, 16, 0, 74, 142, 167, 83, 0, 78 })
                {
                    render(offset);
                    Check((int)append.Invoke(capture, new object[] { frame }) == Math.Abs(offset - previous), "wrong movement");
                    low = Math.Min(low, offset);
                    high = Math.Max(high, offset);
                    Check((int)type.GetProperty("TotalHeight").GetValue(capture, null) == frame.Height + high - low, "duplicate growth");
                    Check((int)type.GetProperty("ViewStart", Members).GetValue(capture, null) == offset - low, "viewport drift");
                    previous = offset;
                }
                using (var result = (Bitmap)type.GetMethod("Finish").Invoke(capture, null))
                    for (int y = 0; y < result.Height; y++)
                        for (int x = 0; x < result.Width; x++)
                            Check(result.GetPixel(x,y) == doc.Expected.GetPixel(x,y), "bidirectional seam " + x + "," + y);
            }
        }
        File.AppendAllText(Path.Combine(output, "matching.txt"), "\r\nPASS: 12 bidirectional steps, viewport, fixed headers and 119130 output pixels.");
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
                Fixture(args[1] == "horizontal", int.Parse(args[2]), args[1] == "large", args[1] == "layout", args[1] == "up");
                return 0;
            }
            MatchChecks();
            BidirectionalChecks();
            using (var app = (Form)Activator.CreateInstance(typeof(Review).Assembly.GetType("Workbench"), true))
            {
                var handle = app.Handle;
                app.BeginInvoke((Action)(() =>
                {
                    try
                    {
                        app.Show();
                        Pump(100);
                        if (args[0] == "large") Run(app, false, large: true);
                        else if (args[0] == "up")
                        {
                            using (var pin = (Form)app.GetType().GetMethod("PinImage", Members)
                                .Invoke(app, new object[] { new Bitmap(80,60) }))
                            {
                                var work = Screen.PrimaryScreen.WorkingArea;
                                pin.Location = new Point(work.Left+25, work.Top+25);
                                bool hidden = false;
                                pin.VisibleChanged += (s,e) => { if (!pin.Visible) hidden = true; };
                                Run(app, false, upward: true);
                                Check(!hidden && pin.Visible && pin.TopMost, "pin hidden during long capture");
                            }
                        }
                        else if (args[0] == "quick") Run(app, false, quick: true);
                        else if (args[0] == "layout") Run(app, false, presentation: true);
                        else
                        {
                            Run(app, false);
                            Run(app, true);
                            output = Path.Combine(output, "trim");
                            Directory.CreateDirectory(output);
                            ConfigureReverse(app);
                            Run(app, true, true);
                        }
                    }
                    finally { Application.ExitThread(); }
                }));
                Application.Run();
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
