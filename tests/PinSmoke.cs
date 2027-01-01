using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal static partial class PinSmoke
{
    const BindingFlags Members = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance;
    [DllImport("user32")]
    static extern IntPtr WindowFromPoint(Point p);
    [DllImport("user32")]
    static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
    static Form app;
    static string output;
    static object Call(object o, string name, params object[] args)
    {
        return o.GetType().GetMethod(name, Members).Invoke(o, args);
    }
    static Form[] Pins()
    {
        return ((IEnumerable)app.GetType().GetField("pins", Members).GetValue(app)).Cast<Form>().ToArray();
    }
    static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }
    static void Key(Form f, Keys key)
    {
        var msg = Message.Create(f.Handle, 0x100, (IntPtr)(int)(key & Keys.KeyCode), IntPtr.Zero);
        Call(f, "ProcessCmdKey", msg, key);
    }
    static void Drag(Control f, int down, int state, Point a, Point b)
    {
        SendMessage(f.Handle, down, (IntPtr)state, (IntPtr)((a.Y << 16) | (a.X & 0xffff)));
        SendMessage(f.Handle, 0x200, (IntPtr)state, (IntPtr)((b.Y << 16) | (b.X & 0xffff)));
        SendMessage(f.Handle, down + 1, IntPtr.Zero, (IntPtr)((b.Y << 16) | (b.X & 0xffff)));
    }
    static ToolStripMenuItem Find(ToolStripItemCollection items, string label)
    {
        foreach (var item in items.OfType<ToolStripMenuItem>())
        {
            if (item.Text == label)
                return item;
            var sub = Find(item.DropDownItems, label);
            if (sub != null)
                return sub;
        }
        return null;
    }
    static void Menu(Form f, string label)
    {
        var menu = f.ContextMenuStrip;
        menu.Show(f, Point.Empty);
        Application.DoEvents();
        var item = Find(menu.Items, label);
        Check(item != null && item.Enabled, "Missing pin menu " + label);
        item.PerformClick();
        menu.Close();
        Application.DoEvents();
    }
    static void Tray(string text)
    {
        var menu = (ContextMenuStrip)app.GetType().GetProperty("TrayMenu", Members).GetValue(app, null);
        Call(app, "FillMenu", menu);
        var item = Find(menu.Items, text);
        Check(item != null && item.Enabled, "Missing tray action " + text);
        item.PerformClick();
    }
    static Bitmap Pattern()
    {
        var b = new Bitmap(144, 96);
        using (var g = Graphics.FromImage(b))
        {
            g.Clear(Color.FromArgb(36, 72, 128));
            g.FillRectangle(Brushes.Red, 0, 0, 72, 48);
            g.FillRectangle(Brushes.Lime, 72, 0, 72, 48);
            g.FillRectangle(Brushes.Blue, 0, 48, 72, 48);
        }
        return b;
    }
    static Bitmap Shot(Form p)
    {
        return (Bitmap)Call(p, "Snapshot");
    }
    static void Match(Bitmap expected, Bitmap actual, string name, int tolerance = 0)
    {
        Check(expected.Size == actual.Size, name + " size " + actual.Size + " vs " + expected.Size);
        for (int y = 0; y < expected.Height; y++)
            for (int x = 0; x < expected.Width; x++)
            {
                var a = actual.GetPixel(x, y);
                var b = expected.GetPixel(x, y);
                if (Math.Abs(a.R - b.R) > tolerance || Math.Abs(a.G - b.G) > tolerance ||
                    Math.Abs(a.B - b.B) > tolerance || Math.Abs(a.A - b.A) > tolerance)
                    throw new Exception(name + " at " + x + "," + y + ": " + a + " expected " + b);
            }
    }
    delegate bool WindowVisitor(IntPtr window, IntPtr data);
    [DllImport("user32")]
    static extern bool EnumWindows(WindowVisitor visit, IntPtr data);
    [DllImport("user32")]
    static extern bool EnumChildWindows(IntPtr root, WindowVisitor visit, IntPtr data);
    [DllImport("user32", CharSet = CharSet.Unicode)]
    static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder name, int length);
    [DllImport("user32")]
    static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32")]
    static extern int GetDlgCtrlID(IntPtr hwnd);
    [DllImport("user32", CharSet = CharSet.Unicode, EntryPoint = "SendMessageW")]
    static extern IntPtr SetText(IntPtr hwnd, int message, IntPtr w, string text);
    [DllImport("user32")]
    static extern bool PostMessage(IntPtr hwnd, int message, IntPtr w, IntPtr l);
    static string WindowClass(IntPtr hwnd)
    {
        var name = new System.Text.StringBuilder(100);
        GetClassName(hwnd, name, name.Capacity);
        return name.ToString();
    }
    static void SaveWithPicker(Form pin, string action, string filename)
    {
        SaveWithPicker(() => Menu(pin,action),filename);
    }
    [DllImport("user32",CharSet=CharSet.Unicode)]
    static extern int GetWindowText(IntPtr window,System.Text.StringBuilder text,int capacity);
    static void SaveWithPicker(Action open, string filename, int polls=100,bool printOutput=false,string initialName=null)
    {
        string dest = filename==null ? null : Path.Combine(output, filename);
        int process = System.Diagnostics.Process.GetCurrentProcess().Id;
        var choose =
            System.Threading.Tasks.Task.Run(() =>
                                            {
                                                for (int i = 0; i < polls; i++)
                                                {
                                                    System.Threading.Thread.Sleep(80);
                                                    var modern=Application.OpenForms.Cast<Form>().FirstOrDefault(f=>f.GetType().Name=="ImageSaveWindow");
                                                    if(modern!=null && !printOutput){
                                                        modern.Invoke((Action)(()=>{
                                                            if(dest==null){modern.DialogResult=DialogResult.Cancel;modern.Close();return;}
                                                            ((TextBox)modern.Controls.Find("saveFolder",true).Single()).Text=Path.GetDirectoryName(dest);
                                                            ((TextBox)modern.Controls.Find("saveFilename",true).Single()).Text=Path.GetFileNameWithoutExtension(dest);
                                                            var selector=modern.GetType().GetField("format",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(modern);
                                                            string ext=Path.GetExtension(dest).ToLowerInvariant();
                                                            int index=ext==".jpg"?1:ext==".bmp"?2:ext==".tif"?3:ext==".gif"?4:ext==".pdf"?5:0;
                                                            selector.GetType().GetProperty("SelectedIndex").SetValue(selector,index,null);
                                                            ((Button)modern.Controls.Find("saveImage",true).Single()).PerformClick();
                                                        }));return;
                                                    }
                                                    IntPtr field = IntPtr.Zero, button = IntPtr.Zero;
                                                    EnumWindows(
                                                        (window, unused) =>
                                                        {
                                                            int pid;
                                                            GetWindowThreadProcessId(window, out pid);
                                                            if (pid != process || WindowClass(window) != "#32770")
                                                                return true;
                                                            if(printOutput)
                                                            {
                                                                var title=new System.Text.StringBuilder(160);
                                                                GetWindowText(window,title,title.Capacity);
                                                                if(title.ToString().IndexOf("打印输出",StringComparison.Ordinal)<0 &&
                                                                   title.ToString().IndexOf("Save Print Output",StringComparison.OrdinalIgnoreCase)<0) return true;
                                                            }
                                                            EnumChildWindows(window,
                                                                             (child, data) =>
                                                                             {
                                                                                 var kind = WindowClass(child);
                                                                                 int id = GetDlgCtrlID(child);
                                                                                 if (kind == "Edit" && id == 1001)
                                                                                 {
                                                                                     var value=new System.Text.StringBuilder(512);
                                                                                     GetWindowText(child,value,value.Capacity);
                                                                                     if(initialName==null || value.ToString().StartsWith(initialName,StringComparison.Ordinal))
                                                                                         field = child;
                                                                                 }
                                                                                 if (kind == "Button" && id == (dest==null ? 2 : 1))
                                                                                     button = child;
                                                                                 return true;
                                                                             },
                                                                             IntPtr.Zero);
                                                            return field == IntPtr.Zero || button == IntPtr.Zero;
                                                        },
                                                        IntPtr.Zero);
                                                    if (field == IntPtr.Zero || button == IntPtr.Zero)
                                                        continue;
                                                    // The shell fills in the initial filename after creating its controls.
                                                    System.Threading.Thread.Sleep(250);
                                                    if(dest!=null)
                                                    {
                                                        SetText(field, 0xC, IntPtr.Zero, dest);
                                                        if(initialName!=null)
                                                        {
                                                            SendMessage(field,0xB1,(IntPtr)(dest.Length-1),(IntPtr)dest.Length);
                                                            SendMessage(field,0x102,(IntPtr)dest[dest.Length-1],(IntPtr)1);
                                                        }
                                                        var value=new System.Text.StringBuilder(1024);
                                                        GetWindowText(field,value,value.Capacity);
                                                        if(value.ToString()!=dest)
                                                        {
                                                            // IME processing can consume a posted character in a non-interactive session.
                                                            SetText(field,0xC,IntPtr.Zero,dest);
                                                            GetWindowText(field,value,value.Capacity);
                                                        }
                                                        Check(value.ToString()==dest,"Save As filename did not take input");
                                                        System.Threading.Thread.Sleep(150);
                                                    }
                                                    PostMessage(button, 0xF5, IntPtr.Zero, IntPtr.Zero);
                                                    return;
                                                }
                                                throw new Exception("Save As controls missing");
                                            });
        open();
        choose.GetAwaiter().GetResult();
        if(dest!=null)
        {
            var wait = System.Diagnostics.Stopwatch.StartNew();
            while(!File.Exists(dest) && wait.ElapsedMilliseconds<3000)
            { Application.DoEvents(); System.Threading.Thread.Sleep(20); }
            Check(File.Exists(dest), "File not saved: " + dest + " (" + ((Control)Field(app,"status")).Text + ")");
        }
    }
    static Form CapturePin(Bitmap pattern)
    {
        using (var source = new Form {
            FormBorderStyle = FormBorderStyle.None, TopMost = true, AutoScaleMode = AutoScaleMode.None,
            StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(120, 145, 360, 210)
        }) using (var select = new Timer { Interval = 80 })
        {
            var origin = new Point(25, 25);
            var work = Screen.PrimaryScreen.WorkingArea;
            source.Location = new Point(work.Right-source.Width-10,work.Top+10);
            source.Paint += (s, e) => e.Graphics.DrawImageUnscaled(pattern, origin);
            source.Show();
            source.Refresh();
            var region = new Rectangle(source.PointToScreen(origin), pattern.Size);
            using (var sample = new Bitmap(1,1))
            using (var graphics = Graphics.FromImage(sample))
            {
                var timeout = System.Diagnostics.Stopwatch.StartNew();
                do
                {
                    Application.DoEvents();
                    graphics.CopyFromScreen(region.Location,Point.Empty,sample.Size);
                    if (sample.GetPixel(0,0).ToArgb()==pattern.GetPixel(0,0).ToArgb()) break;
                    System.Threading.Thread.Sleep(30);
                } while (timeout.ElapsedMilliseconds<3000);
                Check(sample.GetPixel(0,0).ToArgb()==pattern.GetPixel(0,0).ToArgb(),"source obscured before capture");
            }
            select.Tick += (s, e) =>
            {
                var picker = Application.OpenForms.Cast<Form>().FirstOrDefault(f => f.GetType().Name == "Selector");
                if (picker == null || !picker.Visible)
                    return;
                select.Stop();
                Drag(picker, 0x201, 1, picker.PointToClient(region.Location),
                     picker.PointToClient(new Point(region.Right, region.Bottom)));
                Key(picker, Keys.Control | Keys.T);
            };
            select.Start();
            Call(app, "CaptureNew");
            var pin = Pins().Single();
            Check(pin.Bounds == region, "selection pinned away from its original rectangle");
            using (var result = Shot(pin)) Match(pattern, result, "capture on screen");
            return pin;
        }
    }
    static void CheckPinnedCapture(Form pin)
    {
        bool hidden=false;
        EventHandler watch=(s,e)=>{ if(!pin.Visible) hidden=true; };
        pin.VisibleChanged+=watch;
        foreach(bool cancel in new[]{true,false})
        using(var timer=new Timer { Interval=140 })
        {
            bool checkedFrame=false;
            timer.Tick+=(s,e)=>{
                var picker=Application.OpenForms.Cast<Form>().FirstOrDefault(f=>f.GetType().Name=="Selector" && f.Visible);
                if(picker==null) return;
                timer.Stop();
                var frame=(Bitmap)Field(picker,"frame");
                var pos=picker.PointToClient(pin.Location);
                var pixel=frame.GetPixel(pos.X+10,pos.Y+10);
                checkedFrame=pin.Visible && pin.TopMost && pixel.R>240 && pixel.G<15 && pixel.B<15;
                if(cancel) Key(picker,Keys.Escape);
                else
                {
                    Drag(picker,0x201,1,pos,new Point(pos.X+pin.Width,pos.Y+pin.Height));
                    Key(picker,Keys.Control|Keys.C);
                }
            };
            timer.Start();
            Call(app,"CaptureNew");
            Check(checkedFrame && !hidden && pin.Visible && pin.TopMost,"pin disappeared during capture");
            if(!cancel)
            using(var image=(Bitmap)Clipboard.GetImage())
                Check(image!=null && image.Size==pin.Size && image.GetPixel(10,10).R>240 &&
                      image.GetPixel(10,10).G<15,"pin missing in copied screenshot");
        }
        pin.VisibleChanged-=watch;
    }
    static void AnswerPinDialog(string title, string value, Action open)
    {
        using(var timer=new Timer { Interval=60 })
        {
            timer.Tick+=(s,e)=>{
                var f=Application.OpenForms.Cast<Form>().FirstOrDefault(x=>x.Text==title);
                if(f==null) return;
                timer.Stop();
                if(value!=null) Children(f).OfType<TextBox>().Single().Text=value;
                ((Button)f.AcceptButton).PerformClick();
            };
            timer.Start();
            open();
            Check(!timer.Enabled,title);
        }
    }
    static void PinActions(Form pin)
    {
        var menu=pin.ContextMenuStrip;
        menu.Show(pin,Point.Empty);
        Application.DoEvents();
        Check(Find(menu.Items,"窗口阴影").Checked && Find(menu.Items,"窗口置顶").Checked &&
              pin.TopMost && Field(pin,"glow")!=null,"default shadow/top");
        using(var b=new Bitmap(menu.Width,menu.Height))
        {
            menu.DrawToBitmap(b,new Rectangle(Point.Empty,b.Size));
            b.Save(Path.Combine(output,"pin-menu.png"));
        }
        menu.Close();
        using(var background=new Form { TopMost=true, FormBorderStyle=FormBorderStyle.None,
            StartPosition=FormStartPosition.Manual, Bounds=Rectangle.Inflate(pin.Bounds,24,24),BackColor=Color.White })
        {
            background.Show();
            pin.Activate();
            pin.BringToFront();
            Application.DoEvents();
            System.Threading.Thread.Sleep(180);
            using(var b=new Bitmap(background.Width,background.Height))
            {
                using(var g=Graphics.FromImage(b)) g.CopyFromScreen(background.Location,Point.Empty,b.Size);
                b.Save(Path.Combine(output,"glow.png"));
                var inner=b.GetPixel(23,50);
                Check(inner.G>inner.R+30 && inner.G>inner.B && b.GetPixel(18,50).R>inner.R,"green falloff "+inner);
            }
            CheckPinnedCapture(pin);
        }
        Key(pin,Keys.Y);
        Key(pin,Keys.T);
        Check(!pin.TopMost && Field(pin,"glow")==null,"Y T");
        Menu(pin,"窗口置顶");
        AnswerPinDialog("设置标题","验收标题",()=>Key(pin,Keys.F2));
        AnswerPinDialog("新建贴图组","临时组",()=>Menu(pin,"新建贴图组…"));
        Menu(pin,"移出所有组");
        Check(pin.Text=="验收标题" && ((IDictionary)Field(app,"groups")).Count==0,"title and groups");
        var field=pin.GetType().GetField("Translation",Members);
        var real=field.GetValue(pin);
        var targets=new List<string>();
        field.SetValue(pin,(Action<Bitmap,string>)((b,target)=>{using(b) targets.Add(target);}));
        Key(pin,Keys.Control|Keys.Q);
        Menu(pin,"日语");
        field.SetValue(pin,real);
        Check(targets.SequenceEqual(new string[]{null,"ja"}),"translation target");
        var temp=(Form)Call(app,"PinImage",Pattern());
        AnswerPinDialog("销毁贴图",null,()=>Key(temp,Keys.Shift|Keys.Escape));
        Check(temp.IsDisposed && ((IList)Field(app,"closedPins")).Count==0,"discard");
    }
    static void Write()
    {
        using (var expected = Pattern())
        {
            var pin = CapturePin(expected);
            pin.Location = new Point(190, 145);
            PinActions(pin);
            foreach (var step in new[] { 1, 3, 1, 4, 2, 3 })
            {
                Key(pin, (Keys)((int)Keys.D0 + step));
                expected.RotateFlip(step == 1   ? RotateFlipType.Rotate90FlipNone
                                    : step == 2 ? RotateFlipType.Rotate270FlipNone
                                    : step == 3 ? RotateFlipType.RotateNoneFlipX
                                                : RotateFlipType.RotateNoneFlipY);
                using (var result = Shot(pin)) Match(expected, result, "rotation/flip " + step);
            }
            Key(pin, Keys.D0);
            Menu(pin, "黑白");
            Key(pin, Keys.NumPad6);
            Key(pin, Keys.D7);
            using (var result = Shot(pin))
            {
                var p = result.GetPixel(10, 10);
                Check(Math.Abs(p.R - 204) <= 2 && p.R == p.G && p.G == p.B,
                      "composed luminance/invert/brightness " + p);
            }
            Key(pin, Keys.D0);
            Drag(pin, 0x204, 2, new Point(20, 15), new Point(104, 79));
            Check(!pin.ContextMenuStrip.Visible, "right drag opened menu");
            using (var raw = Pattern()) using (
                var crop = raw.Clone(new Rectangle(20, 15, 84, 64), raw.PixelFormat)) using (var result = Shot(pin))
                Match(crop, result, "region thumbnail");
            var pos = pin.Location;
            Key(pin, Keys.L);
            Key(pin, Keys.Escape);
            Key(pin, Keys.Left);
            Check(pin.Visible && pin.Location == pos, "locked keyboard");
            Key(pin, Keys.L);
            Key(pin, Keys.Right);
            Check(pin.Left == pos.X + 1, "one-pixel nudge");
            using (var under = new Form { FormBorderStyle = FormBorderStyle.None, TopMost = true,
                                          StartPosition = FormStartPosition.Manual,
                                          Bounds = new Rectangle(325, 210, 210, 150), BackColor = Color.Navy })
            {
                under.Show();
                pin.Location = new Point(352, 246);
                pin.Activate();
                pin.BringToFront();
                Application.DoEvents();
                Point pt = pin.PointToScreen(new Point(32, 28));
                Check(WindowFromPoint(pt) == pin.Handle, "initial hit test");
                Menu(pin, "鼠标穿透");
                Check(pin.Opacity <= .501, "pass-through opacity");
                Check(WindowFromPoint(pt) == under.Handle, "click did not pass to lower window");
                Tray("退出全部贴图的鼠标穿透");
                Check(WindowFromPoint(pt) == pin.Handle && pin.Opacity == 1, "tray recovered mouse");
            }
            Menu(pin, "反色");
            using (var image = Shot(pin)) image.Save(Path.Combine(output, "expected.png"));
            SaveWithPicker(pin, "当前图像另存为…", "view.png");
            SaveWithPicker(pin, "原图另存为…", "original.png");
            using (var raw = Pattern()) using (var saved = new Bitmap(Path.Combine(output, "original.png")))
                Match(raw, saved, "original save");
            using (var saved = new Bitmap(Path.Combine(output, "view.png"))) using (var expectedCrop = Shot(pin))
                Match(expectedCrop, saved, "view save");
            Key(pin, Keys.L);
            using (var nameEntry = new Timer { Interval = 70 })
            {
                nameEntry.Tick += (s, e) =>
                {
                    var f = Application.OpenForms.Cast<Form>().FirstOrDefault(x => x.Text == "保存本次会话的贴图组");
                    if (f == null)
                        return;
                    nameEntry.Stop();
                    Children(f).OfType<TextBox>().Single().Text = "回归分组";
                    ((Button)f.AcceptButton).PerformClick();
                };
                nameEntry.Start();
                Tray("将可见贴图存为一组…");
            }
            var second = (Form)Call(app, "PinImage", new Bitmap(42, 31));
            Key(pin, Keys.V);
            Check(!second.Visible && pin.Visible, "solo pin");
            Key(pin, Keys.V);
            Check(second.Visible && pin.Visible, "restore solo visibility");
            second.Hide();
            var third = (Form)Call(app, "PinImage", new Bitmap(50, 34));
            third.Close();
        }
    }
    static IEnumerable<Control> Children(Control c)
    {
        foreach (Control child in c.Controls)
        {
            yield return child;
            foreach (var node in Children(child))
                yield return node;
        }
    }
    static void GroupAction(string action, string group, string newName)
    {
        var menu = (ContextMenuStrip)app.GetType().GetProperty("TrayMenu", Members).GetValue(app, null);
        Call(app, "FillMenu", menu);
        using (var dialogTimer = new Timer { Interval = 70 })
        {
            dialogTimer.Tick += (s, e) =>
            {
                var dialog = Application.OpenForms.Cast<Form>().FirstOrDefault(f => f.Text == action);
                if (dialog == null)
                    return;
                dialogTimer.Stop();
                if (newName != null)
                    Children(dialog).OfType<TextBox>().Single().Text = newName;
                ((Button)dialog.AcceptButton).PerformClick();
            };
            dialogTimer.Start();
            Find(Find(menu.Items, action).DropDownItems, group).PerformClick();
        }
    }
    static void Read()
    {
        var all = Pins();
        Check(all.Length == 2 && all.Count(p => p.Visible) == 1, "visible and hidden pins across restart");
        var pin = all.Single(p => p.Visible);
        Check(pin.Text=="验收标题" && Field(pin,"glow")==null,"restored title/shadow");
        Check(pin.Location == new Point(352, 246), "recovered screen position");
        using (var expected = new Bitmap(Path.Combine(output, "expected.png"))) using (var image = Shot(pin))
            Match(expected, image, "restored crop/filters");
        Key(pin, Keys.Escape);
        Check(pin.Visible, "restored lock");
        Key(pin, Keys.L);
        Tray("恢复上次关闭的贴图");
        Check(Pins().Length == 3 && Pins()[2].ClientSize == new Size(50, 34), "closed pin after restart");
        Tray("回归分组");
        Check(Pins().Count(p => p.Visible) == 1 && pin.Visible, "group after restart");
        GroupAction("重命名贴图组", "回归分组", "验收新名称");
        Tray("验收新名称");
        GroupAction("移除贴图组", "验收新名称", null);
        Check(Pins().Length == 3 && pin.Visible, "removed group closed a pin");
        Menu(pin, "关闭");
        Tray("恢复上次关闭的贴图");
        pin = Pins().Last();
        Key(pin, Keys.D0);
        using (var original = Pattern()) using (var image = Shot(pin))
            Match(original, image, "restored original after reset");
    }
    static void CopyChecks(Assembly asm)
    {
        using (var sample = Pattern())
        {
            sample.SetPixel(2, 3, Color.FromArgb(68, 255, 0, 0));
            var pinType = asm.GetType("Pin");
            using (var pin = (Form)Activator.CreateInstance(pinType, new object[] { (Bitmap)sample.Clone() }))
            {
                pin.Show();
                Key(pin, Keys.D1);
                using (var image = Shot(pin)) using (var png = new MemoryStream()) using (var expected =
                                                                                              (Bitmap)sample.Clone())
                {
                    var data =
                        (DataObject)pinType.GetMethod("CopyFormats", BindingFlags.NonPublic | BindingFlags.Static)
                            .Invoke(null, new object[] { image, png });
                    Check(data.GetDataPresent(DataFormats.Bitmap, false), "portable bitmap missing");
                    expected.RotateFlip(RotateFlipType.Rotate90FlipNone);
                    VerifyNativePng(data,expected);
                    using (var decoded = new Bitmap((Stream)data.GetData("PNG", false)))
                    {
                        Match(expected, decoded, "PNG clipboard payload including alpha", 1);
                    }
                }
            }
        }
    }
    [STAThread]
    static int Main(string[] args)
    {
        int code = 1;
        output = args[1];
        SmokeMetrics.Start(output, args[0]);
        try
        {

            var asm = Assembly.LoadFrom(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "FlyPin.exe"));
            AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
            {
                var file = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "env", "lib",
                                        new AssemblyName(e.Name).Name + ".dll");
                return File.Exists(file) ? Assembly.LoadFrom(file) : null;
            };
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            asm.GetType("Portable").GetMethod("Prepare",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,null);
            if(args[0].StartsWith("clip-")) return ClipboardPeer(args[0]);
            if(args[0]=="recording-target") { RunRecordingTarget(); return 0; }
            if (args[0] == "payload")
            {
                CopyChecks(asm);
                return 0;
            }
            using (app = (Form)Activator.CreateInstance(asm.GetType("Workbench"), true))
            {
                Call(app, "EnablePinSession");
                app.Shown += (s, e) => app.BeginInvoke(
                    (Action)(() =>
                             {
                                 try
                                 {
                                     if (args[0] == "write")
                                         Write();
                                     else if (args[0] == "read") Read();
                                     else if (args[0] == "content-write") WriteContents(asm);
                                     else if (args[0] == "content-read") ReadContents();
                                     else if (args[0] == "capture-ink") CaptureInkChecks();
                                     else if (args[0] == "capture-layers") CaptureLayerChecks();
                                     else if (args[0] == "refresh" || args[0]=="refresh-default") RefreshChecks(args[0]=="refresh-default");
                                     else if (args[0]=="layout-write" || args[0]=="layout-read") LayoutChecks(args[0]=="layout-read");
                                     else if(args[0]=="archive-write" || args[0]=="archive-read") ArchiveChecks(args[0]=="archive-read");
                                     else if(args[0]=="browse-write" || args[0]=="browse-read") BrowseChecks(args[0]=="browse-read");
                                     else if(args[0]=="history-write" || args[0]=="history-read") HistoryChecks(args[0]=="history-read");
                                     else if(args[0]=="recording-recovery" || args[0]=="camera-recovery" || args[0]=="encoder-recovery") RecordRecovery(args[0]);
                                     else if(args[0]=="recording-input") RecordNativeInputChecks();
                                     else if(args[0]=="recording-hardware") RecordRealHardware();
                                     else if(args[0]=="services") ServiceSettingsCheck();
                                     else if(args[0]=="table-merged") MergedTableChecks();
                                     else if(args[0]=="table-edit") RecognizedTableChecks();
                                     else if(args[0]=="edges") PinEdgeChecks();
                                     else if(args[0]=="crash-write") CrashPinWriter();
                                     else if(args[0]=="crash-read") CrashPinReader();
                                     else if(args[0]=="animated-write" || args[0]=="animated-read") AnimatedPinChecks(args[0]=="animated-read");
                                     else if(args[0]=="accessible-capture") AccessibleCaptureChecks(asm);
                                     else if(args[0]=="codes") BarcodeChecks();
                                     else if(args[0]=="ocr-denied") DeniedOcrChecks();
                                     else if(args[0]=="ocr-copy" || args[0]=="ocr-legacy") OcrCopyChecks(args[0]=="ocr-legacy");
                                     else if(args[0]=="mouse-flow") MouseFlowChecks();
                                     else if(args[0]=="guides") GuideChecks();
                                     else if(args[0]=="output") OutputChecks();
                                     else if (args[0] == "pin-ink-write") WritePinInk();
                                     else if (args[0] == "pin-ink-read") ReadPinInk();
                                     else if (args[0]=="recording-quick" || args[0]=="recording-edited")
                                         RecordWithInk(args[0]=="recording-quick");
                                     else throw new ArgumentException("Unknown phase");
                                     Tray("退出 FlyPin");
                                     code = 0;
                                 }
                                 catch (Exception ex)
                                 {
                                     File.WriteAllText(Path.Combine(output, "error.txt"), ex.ToString());
                                     Application.ExitThread();
                                 }
                             }));
                Application.Run(app);
            }
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(output, "error.txt"), ex.ToString());
        }
        return code;
    }
}
