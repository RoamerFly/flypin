using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal static class AnnotationSmoke
{
    const BindingFlags Members = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    [DllImport("user32")]
    static extern IntPtr SendMessage(IntPtr handle, int message, IntPtr w, IntPtr l);
    [DllImport("user32", CharSet = CharSet.Unicode)]
    static extern uint PrivateExtractIcons(string file, int index, int width, int height, IntPtr[] icons, uint[] ids,
                                           uint count, uint flags);
    [DllImport("user32")]
    static extern bool DestroyIcon(IntPtr icon);
    static Form app;
    static Control canvas;
    static string output;
    static object Field(object owner, string name)
    {
        return owner.GetType().GetField(name, Members).GetValue(owner);
    }
    static object Call(object owner, string name, params object[] args)
    {
        return owner.GetType().GetMethod(name, Members).Invoke(owner, args);
    }
    static Review Model
    {
        get {
            return (Review)Field(app, "review");
        }
    }
    static IEnumerable<Control> Children(Control parent)
    {
        foreach (Control c in parent.Controls)
        {
            yield return c;
            foreach (var child in Children(c))
                yield return child;
        }
    }
    static void Check(bool condition, string issue)
    {
        if (!condition)
            throw new Exception(issue);
    }
    static Button Button(string name)
    {
        return Children(app).OfType<Button>().First(b => b.Visible && b.Text == name);
    }
    static void Press(string name)
    {
        var b = Button(name);
        Check(b.Enabled, "disabled " + name);
        b.PerformClick();
        Application.DoEvents();
    }
    static void Key(Keys key)
    {
        var msg = Message.Create(app.Handle, 0x100, (IntPtr)(key & Keys.KeyCode), IntPtr.Zero);
        Check((bool)Call(app, "ProcessCmdKey", msg, key), "unhandled key " + key);
    }
    static void Mouse(int message, int x, int y)
    {
        canvas.Refresh();
        var r = (Rectangle)Field(canvas, "area");
        int px = r.X + (int)Math.Ceiling((double)x * r.Width / Model.Before.Width);
        int py = r.Y + (int)Math.Ceiling((double)y * r.Height / Model.Before.Height);
        SendMessage(canvas.Handle, message, message == 0x202 || message == 0x205 ? IntPtr.Zero : (IntPtr)1,
                    (IntPtr)(px | (py << 16)));
    }
    static void Click(int x, int y)
    {
        Mouse(0x201, x, y);
        Mouse(0x202, x, y);
    }
    static void Drag(int x, int y, int endX, int endY)
    {
        Mouse(0x201, x, y);
        Mouse(0x200, endX, endY);
        Mouse(0x202, endX, endY);
    }
    static void Render(Control c, string file)
    {
        using (var shot = new Bitmap(c.Width, c.Height))
        {
            c.DrawToBitmap(shot, new Rectangle(Point.Empty, shot.Size));
            shot.Save(Path.Combine(output, file), ImageFormat.Png);
        }
    }
    static void AssertSame(Bitmap a, Bitmap b)
    {
        Check(a.Size == b.Size, "output size " + a.Size + " vs " + b.Size);
        for (int y = 0; y < a.Height; y++)
            for (int x = 0; x < a.Width; x++)
                Check(a.GetPixel(x, y).ToArgb() == b.GetPixel(x, y).ToArgb(), "pixels differ at " + x + "," + y);
    }
    static void BrandChecks()
    {
        string reference = Path.Combine(output, "expected.ico"), exe = typeof(Review).Assembly.Location;
        foreach (int n in new[] { 16, 20, 24, 32, 40, 48, 64, 96, 128, 256 })
        {
            var extracted = new IntPtr[1];
            var referenceHandle = new IntPtr[1];
            Check(PrivateExtractIcons(exe, 0, n, n, extracted, new uint[1], 1, 0) == 1 && extracted[0] != IntPtr.Zero,
                  "exe icon " + n);
            Check(PrivateExtractIcons(reference, 0, n, n, referenceHandle, new uint[1], 1, 0) == 1 &&
                      referenceHandle[0] != IntPtr.Zero,
                  "reference icon " + n);
            try
            {
                using (var shell = Icon.FromHandle(extracted[0])) using (
                    var expected = Icon.FromHandle(
                        referenceHandle[0])) using (var a = shell.ToBitmap()) using (var b = expected.ToBitmap())
                {
                    Check(a.Width == n && a.Height == n, "shell did not return requested dimensions " + n);
                    AssertSame(a, b);
                }
            }
            finally
            {
                DestroyIcon(extracted[0]);
                DestroyIcon(referenceHandle[0]);
            }
        }
        var big = SendMessage(app.Handle, 0x7F, (IntPtr)1, IntPtr.Zero);
        Check(big != IntPtr.Zero, "missing native window icon");
        using (var native = Icon.FromHandle(big)) using (var expect = new Icon(reference, native.Size)) using (
            var a = native.ToBitmap()) using (var b = expect.ToBitmap()) AssertSame(a, b);
        var tray = (NotifyIcon)Field(app, "tray");
        Check(tray.Visible, "tray not installed");
        using (var expected = new Icon(reference, SystemInformation.SmallIconSize)) using (
            var a = tray.Icon.ToBitmap()) using (var b = expected.ToBitmap()) AssertSame(a, b);
        File.WriteAllText(
            Path.Combine(output, "icon.txt"),
            "PASS: Windows extracted and pixel-checked all 10 executable icon sizes. The HWND large icon and " +
            "installed NotifyIcon bitmap match the branded ICO in a separately named host executable.");
    }
    static void CheckSpotlightTransparency()
    {
        using (var image = new Review {Before = new Bitmap(32,24,PixelFormat.Format32bppArgb)})
        {
            image.Before.SetPixel(6,8,Color.FromArgb(128,200,100,80));
            image.Before.SetPixel(26,8,Color.FromArgb(128,200,100,80));
            image.Info.Marks.Add(new Mark {Kind="spotlight", A=new Point(4,4), B=new Point(16,16)});
            using (var output = image.Image(false))
            {
                Check(output.GetPixel(6,8).A==128 && Math.Abs(output.GetPixel(6,8).R-200)<=1,"bright alpha changed");
                Check(output.GetPixel(26,8).A==128 && output.GetPixel(26,8).R>=82 && output.GetPixel(26,8).R<=85,
                      "dimmed alpha changed");
                Check(output.GetPixel(21,8).A==0 && output.GetPixel(8,8).A==0,"spotlight added opacity");
            }
        }
    }
    static void CheckMaskedLens()
    {
        using (var review = new Review {Before=new Bitmap(40,30,PixelFormat.Format32bppArgb)})
        using (var output = new Bitmap(40,30,PixelFormat.Format32bppArgb))
        using (var graphics = Graphics.FromImage(output))
        using (var mask = new Region(new Rectangle(0,0,20,30)))
        {
            review.Before.SetPixel(19,12,Color.Gold);
            review.Before.SetPixel(20,12,Color.Magenta);
            review.Info.Marks.Add(new Mark { Kind="magnify", A=new Point(6,5), B=new Point(34,25), Width=1 });
            review.DrawMarks(graphics,sourceMask:mask);
            Check(output.GetPixel(18,9).ToArgb()==Color.Gold.ToArgb(),"magnified source pixel missing");
            Check(output.GetPixel(20,9).A==0,"magnifier drew pixels from outside the selection shape");
        }
    }

    static void EditMarkNumber(string text, decimal value)
    {
        using (var timer=new Timer {Interval=60})
        {
            timer.Tick += (s,e) => {
                var editor=Application.OpenForms.Cast<Form>().FirstOrDefault(f => f.Text=="编辑标注");
                if (editor==null) return;
                timer.Stop();
                Children(editor).OfType<NumericUpDown>().Single(field=>field.AccessibleName==text).Value=value;
                ((Button)editor.AcceptButton).PerformClick();
            };
            timer.Start();
            Press("编辑样式");
        }
    }
    static void Write()
    {
        CheckSpotlightTransparency();
        CheckMaskedLens();
        var source = new Bitmap(320, 180);
        using (var g = Graphics.FromImage(source)) g.Clear(Color.FromArgb(238, 243, 240));
        Call(app, "OpenImage", source, "测试图");
        canvas.Refresh();
        Press("曲线");
        Click(32,80);Click(106,40);Click(162,114);
        Key(Keys.Enter);
        Check(Model.Info.Marks.Single().Kind=="curve","curve signoff");
        Press("选择");
        Click(106,40);Drag(106,40,106,65);
        Check(Model.Info.Marks.Single().Stroke[1]==new Point(106,65),"editable curve node");
        Key(Keys.Control|Keys.Z);Key(Keys.Control|Keys.Z);
        Press("箭头");
        Drag(30,68,108,68);
        Press("选择");Click(65,68);
        using(var solid=Model.Image(false))
        using(var timer=new Timer {Interval=60})
        {
            timer.Tick+=(s,e)=>{
                var editor=Application.OpenForms.Cast<Form>().FirstOrDefault(f=>f.Text=="编辑标注");
                if(editor==null) return;
                timer.Stop();
                var choice=Children(editor).Single(c=>c.AccessibleName=="箭头样式");
                choice.GetType().GetProperty("SelectedIndex").SetValue(choice,2,null);
                ((Button)editor.AcceptButton).PerformClick();
            };
            timer.Start();
            Press("编辑样式");
            Check(Model.Info.Marks.Single().ArrowStyle==2,"double-ended arrow style");
            using(var both=Model.Image(false))
            {
                int differences=0;
                for(int y=50;y<85;y++) for(int x=15;x<52;x++)
                    if(both.GetPixel(x,y).ToArgb()!=solid.GetPixel(x,y).ToArgb()) differences++;
                Check(differences>10,"second arrowhead did not render");
                both.Save(Path.Combine(output,"arrow-style.png"),ImageFormat.Png);
            }
        }
        Key(Keys.Control|Keys.Z);Key(Keys.Control|Keys.Z);
        Press("折线");
        Click(30, 40);
        Click(100, 75);
        Click(150, 30);
        Key(Keys.Enter);
        var line = Model.Info.Marks.Single();
        Check(line.Kind == "polyline" &&
                  line.Stroke.SequenceEqual(new[] { new Point(30, 40), new Point(100, 75), new Point(150, 30) }),
              "polyline vertices");
        Press("选择");
        Click(100, 75);
        Drag(100, 75, 100, 110);
        Check(Model.Info.Marks[0].Stroke[1] == new Point(100, 110), "editable vertex");
        Key(Keys.Control | Keys.Z);
        Check(Model.Info.Marks[0].Stroke[1] == new Point(100, 75), "undo vertex");
        Key(Keys.Control | Keys.Y);
        Check(Model.Info.Marks[0].Stroke[1] == new Point(100, 110), "redo vertex");
        Click(65, 75);
        Drag(65, 75, 85, 85);
        var moved = Model.Info.Marks[0];
        Check(moved.Stroke.SequenceEqual(new[] { new Point(50, 50), new Point(120, 120), new Point(170, 40) }),
              "translate polyline");
        Render(canvas, "selected-line.png");
        using (var timer = new Timer { Interval = 60 })
        {
            timer.Tick += (s, e) =>
            {
                var dialog = Application.OpenForms.Cast<Form>().FirstOrDefault(f => f.Text == "编辑标注");
                if (dialog == null)
                    return;
                timer.Stop();
                Children(dialog).OfType<NumericUpDown>().Single().Value = 12;
                Render(dialog, "style.png");
                ((Button)dialog.AcceptButton).PerformClick();
            };
            timer.Start();
            Press("编辑样式");
        }
        Check(Model.Info.Marks[0].Width == 12, "style apply");
        Press("序号");
        Click(50, 150);
        Click(110, 150);
        Click(170, 150);
        Press("选择");
        Click(110, 150);
        Key(Keys.Delete);
        Check(Model.Info.Marks.Count == 3 && Model.Info.Marks[2].A.X == 170 && Model.Info.Marks[2].Text == "2",
              "delete and renumber");
        Press("撤销标注");
        Check(Model.Info.Marks.Count == 4 && Model.Info.Marks[3].Text == "3", "undo numbering");
        Press("重做");
        Press("橡皮擦");
        Click(120, 120);
        Check(Model.Info.Marks.All(mark => mark.Kind == "number"),"workbench eraser missed the resized line");
        Key(Keys.Control | Keys.Z);
        Check(Model.Info.Marks[0].Kind == "polyline" && Model.Info.Marks[0].Width == 12,"undo workbench erasure");
        Press("聚光灯");
        Drag(200,30,275,102);
        Check(Model.Info.Marks.Last().Kind=="spotlight","workbench spotlight gesture");
        using (var spot = Model.Image(false))
        {
            Check(source.GetPixel(225,46).ToArgb()==spot.GetPixel(225,46).ToArgb() && spot.GetPixel(226,129).G<130,
                "workbench spotlight export pixels");
        }
        Key(Keys.Control | Keys.Z);
        using (var before = Model.Image(true))
        {
            var pixel = before.GetPixel(120, 120);
            Check(pixel.R > pixel.G && pixel.R > pixel.B, "polyline bend pixel");
            Key(Keys.Control | Keys.Shift | Keys.Z);
            using (var cleared = Model.Image(true)) AssertSame(source, cleared);
            Key(Keys.Control | Keys.Z);
            using (var restored = Model.Image(true)) AssertSame(before, restored);
            before.Save(Path.Combine(output, "annotated.png"), ImageFormat.Png);
        }
        Press("保存为基准");
        Key(Keys.Control | Keys.Z);
        Press("矩形");
        Drag(210, 50, 270, 90);
        Check(!Button("重做").Enabled, "new edit kept redo branch");
        Key(Keys.Control | Keys.Z);
        // The stored baseline is autosaved after each edit; remove the middle number again.
        Press("选择");
        Click(110, 150);
        Key(Keys.Delete);
        using (var expected = new Bitmap(Path.Combine(output, "annotated.png"))) using (var actual = Model.Image(true))
            AssertSame(expected, actual);
        var retake = new Bitmap(source);
        retake.SetPixel(3, 4, Color.MidnightBlue);
        Call(app, "FinishRetake", retake);
        for (int n = 0; n < 3; n++)
        {
            canvas.Invalidate();
            Press("保存为基准");
            canvas.Refresh();
        }
        Press("聚光灯");
        Drag(200,30,275,102);
        Press("局部放大");
        Drag(202,56,270,106);
        Press("选择");
        Click(220,65);
        EditMarkNumber("放大倍率",3);
        Press("水印");
        using (var timer=new Timer {Interval=60})
        {
            timer.Tick += (s,e) => {
                var dialog=Application.OpenForms.Cast<Form>().FirstOrDefault(f => f.Text=="添加水印");
                if (dialog==null) return;
                timer.Stop();
                Children(dialog).OfType<TextBox>().Single().Text="FlyPin";
                ((Button)dialog.AcceptButton).PerformClick();
            };
            timer.Start();
            Click(10,15);
        }
        Press("选择");
        Click(23,27);
        EditMarkNumber("不透明度（%）",65);
        Check(Model.Info.Marks[4].Magnification==3 && Model.Info.Marks[5].OpacityPercent==65,
            "workbench lens or watermark style was not applied");
        using (var expected = Model.Image(false)) expected.Save(Path.Combine(output,"effects-baseline.png"),ImageFormat.Png);
    }
    static void Read()
    {
        var opener = Children(app).OfType<Button>().First(b => b.Visible && b.Text == "打开上次基准");
        opener.PerformClick();
        Check(Model.Info.Marks.Count==6 && Model.Info.Marks[3].Kind=="spotlight" &&
            Model.Info.Marks[4].Kind=="magnify" && Model.Info.Marks[4].Magnification==3 &&
            Model.Info.Marks[5].Kind=="watermark" && Model.Info.Marks[5].OpacityPercent==65,"relocated mark styles missing");
        using (var expected = new Bitmap(Path.Combine(output,"effects-baseline.png")))
        using (var actual = Model.Image(false)) AssertSame(expected,actual);
        for(int i=0;i<3;i++) Press("撤销标注");
        Check(Model.Info.Marks.Count == 3 && Model.Info.Marks[0].Stroke[1] == new Point(120, 120) &&
                  Model.Info.Marks[0].Width == 12,
              "relocated stored annotations");
        Check(Model.After != null && Model.After.GetPixel(3, 4).ToArgb() == Color.MidnightBlue.ToArgb(),
              "retake PNG round trip");
        using (var expected = new Bitmap(Path.Combine(output, "annotated.png"))) using (var actual = Model.Image(false))
            AssertSame(expected, actual);
        Press("撤销标注");
        Check(Model.Info.Marks.Count == 2, "undo existing document");
        Press("重做");
        Check(Model.Info.Marks.Count == 3, "redo existing document");
        Press("清空标注");
        Check(Model.Info.Marks.Count == 0, "toolbar clear");
        Press("打开上次基准");
        Check(Model.Info.Marks.Count == 0 && !Button("撤销标注").Enabled, "replaced document history");
        File.WriteAllText(Path.Combine(output, "annotation.txt"),
                          "PASS: canvas pointer input; three-point polyline, node and object move, width dialog, " +
                          "deletion and contiguous numbering, undo/redo, reversible clear, redo invalidation on new " +
                          "edit, PNG pixel equality, spotlight alpha and brightness, baseline autosave and " +
                          "relocated second-process reopening with identical spotlight, watermark and magnifier pixels; " +
                          "edited watermark opacity and magnification, with shaped-source sampling clipped; " +
                          "created and moved a curve node and verified the second arrowhead pixels.");
    }
    [STAThread]
    public static int Main(string[] args)
    {
        output = args[1];
        try
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) =>
            {
                File.WriteAllText(Path.Combine(output, "error.txt"),
                                  e.Exception + Environment.NewLine + Environment.StackTrace);
                Environment.Exit(1);
            };
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (app = (Form)Activator.CreateInstance(typeof(Review).Assembly.GetType("Workbench"), true))
            {
                app.Show();
                Application.DoEvents();
                canvas = (Control)Field(app, "canvas");
                BrandChecks();
                if (args[0] == "write")
                    Write();
                else
                    Read();
            }
            return 0;
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(output, "error.txt"), ex.ToString());
            return 1;
        }
    }
}
