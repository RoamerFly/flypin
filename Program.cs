using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

internal static class Program
{
    // A browser download can mark extracted DLLs as remote. Use the exact
    // assemblies verified by build.ps1, including after an EXE-only upgrade.
    static readonly Lazy<Assembly> audioCore = new Lazy<Assembly>(() => LoadBundled("NAudio.Core"));
    static readonly Lazy<Assembly> wasapi = new Lazy<Assembly>(() => LoadBundled("NAudio.Wasapi"));
    static readonly Lazy<Assembly> barcode = new Lazy<Assembly>(() => LoadBundled("zxing"));

    static Assembly LoadBundled(string name)
    {
        using (var stream = typeof(Program).Assembly.GetManifestResourceStream("FlyPin." + name + ".dll"))
        {
            if (stream == null) throw new FileNotFoundException("缺少内置组件 " + name);
            using (var reader = new BinaryReader(stream))
                return Assembly.Load(reader.ReadBytes(checked((int)stream.Length)));
        }
    }

    static Assembly ResolveBundled(object sender, ResolveEventArgs args)
    {
        switch (new AssemblyName(args.Name).Name)
        {
            case "NAudio.Core": return audioCore.Value;
            case "NAudio.Wasapi": return wasapi.Value;
            case "zxing": return barcode.Value;
            default: return null;
        }
    }

    [STAThread]
    static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += ResolveBundled;
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        CapturePrivacy.InstallForCurrentThread();
        if (args.Length > 0 && args[0] == "--apply-update")
            return UpdateInstaller.Apply(args);
        string updateToken = args.Length == 2 && args[0] == "--update-ready" ? args[1] : null;
        try
        {
            Portable.Prepare();
            // Honor the saved choice even for startup/duplicate-instance dialogs.
            try {
                if (File.Exists(Preferences.FilePath))
                    CapturePrivacy.Enabled = Preferences.Read(Preferences.FilePath).HideFromCapture;
            }
            catch (Exception) { /* Workbench reports invalid settings on normal startup. */ }
        }
        catch (Exception ex)
        {
            JadeDialog.Show("无法创建 FlyPin 的 env 目录，请放到可写目录。\n" + ex.Message);
            return 1;
        }
        if (args.Length == 2 && (args[0] == "--media-test" || args[0] == "--recording-test" || args[0] == "--component-test"))
        {
            var folder = Path.GetFullPath(args[1]);
            Directory.CreateDirectory(folder);
            try
            {
                if (args[0] == "--recording-test")
                {
                    MediaChecks.Recording(folder);
                    File.WriteAllText(Path.Combine(folder, "recording.txt"),
                                      "PASS: WASAPI loopback, four camera positions, pause/resume/restart, trimmed and retimed audio/video, timers, progress overlay and quick MP4.");
                    return 0;
                }
                if (args[0] == "--component-test")
                {
                    MediaChecks.Components(folder);
                    File.WriteAllText(Path.Combine(folder, "result.txt"),
                        "PASS: embedded NAudio PCM round trip, embedded ZXing QR, offline Chinese OCR and six numeric cells.");
                    return 0;
                }
                MediaChecks.Run(folder);
                File.WriteAllText(Path.Combine(folder, "result.txt"),
                                  "PASS: NAudio, QR, live pin window and verified frozen frame, offline Chinese OCR, six numeric table cells, Word, " +
                                      "down-scroll pixel comparison, MP4/GIF/WebP capture.");
                return 0;
            }
            catch (Exception ex)
            {
                File.WriteAllText(Path.Combine(folder, args[0] == "--recording-test" ? "recording.txt" : "result.txt"),
                                  ex.ToString());
                return 1;
            }
        }
        if ((args.Length == 2 || args.Length == 3) && args[0] == "--self-test")
        {
            try
            {
                SelfTest(args.Length == 3 ? args[2] : null);
                File.WriteAllText(args[1], "PASS: capture, moved window, retake, delta, ignore, feedback formats, " +
                                               "persistence, pin, resized-window guard, settings and tray menu.");
                return 0;
            }
            catch (Exception error)
            {
                File.WriteAllText(args[1], error.ToString());
                return 1;
            }
        }
        bool first;
        string pinFile = args.Length==2 && args[0]=="--pin-file" ? args[1] : null;
        using (var mutex = new Mutex(true, "Local\\FlyPin.Desktop", out first))
        {
            if (!first)
            {
                if (updateToken != null)
                    return 1;
                if(pinFile!=null)
                {
                    if(PinFileReceiver.Forward(pinFile)) return 0;
                    JadeDialog.Show("未能将图片发送给正在运行的 FlyPin。","FlyPin 图片贴图");
                    return 1;
                }
                JadeDialog.Show("FlyPin 已在运行，可单击托盘图标截图。", "FlyPin");
                return 0;
            }
            using (var app = new Workbench())
            using (var context = new ApplicationContext())
            {
                app.EnablePinSession();
                app.FormClosed+=(s,e)=>context.ExitThread();
                if (!PortableLaunch.Enter()) return 1;
                var handle=app.Handle;
                using(var receiver=new PinFileReceiver(app.QueueImageFile))
                {
                    app.BeginInvoke((Action)(()=>{
                        app.StartDesktop();
                        if (!PortableLaunch.Confirm()) { context.ExitThread(); return; }
                        if(updateToken!=null) UpdateInstaller.ConfirmReady(updateToken);
                        if(pinFile!=null) app.QueueImageFile(pinFile);
                    }));
                    Application.Run(context);
                }
            }
        }
        return 0;
    }
    static void Require(bool ok, string name)
    {
        if (!ok)
            throw new Exception("Check failed: " + name);
    }
    [DllImport("user32")]
    static extern IntPtr SendMessage(IntPtr window, int message, IntPtr key, IntPtr point);
    static Rectangle SelectWithMouse(Bitmap frame, Rectangle desktop, Point from, Point to, Anchor previous,
                                     bool ellipse = false, bool element = false)
    {
        using (var picker = new Selector(frame, desktop, previous, previous != null))
        {
            picker.Shown += (s, e) => picker.BeginInvoke(
                (Action)(() =>
                         {
                             var a = picker.PointToClient(from);
                             var b = picker.PointToClient(to);
                             var first = new IntPtr((a.Y << 16) | (a.X & 65535));
                             var last = new IntPtr((b.Y << 16) | (b.X & 65535));
                             if (element)
                                 SendMessage(picker.Handle, 0x100, new IntPtr((int)Keys.F2), IntPtr.Zero);
                             if (ellipse)
                                 SendMessage(picker.Handle, 0x100, new IntPtr((int)Keys.Tab), IntPtr.Zero);
                             SendMessage(picker.Handle, 0x201, new IntPtr(1), first);
                             SendMessage(picker.Handle, 0x200, new IntPtr(1), last);
                             SendMessage(picker.Handle, 0x202, IntPtr.Zero, last);
                             if (picker.DialogResult == DialogResult.None)
                                 ((Button)picker.Controls.Find("actionEdit", true)[0]).PerformClick();
                         }));
            Require(picker.ShowDialog() == DialogResult.OK, "region picker");
            if (ellipse)
                using (var cut = picker.Cut()) Require(
                    cut.GetPixel(0, 0).A == 0 && cut.GetPixel(cut.Width / 2, cut.Height / 2).A == 255, "ellipse mask");
            return picker.Result;
        }
    }
    static void SelfTest(string previewDirectory)
    {
        string folder = Path.Combine(Portable.Temp, "FlyPin-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "test.flypin");
        try
        {
            using (var target = new Form { Text = "FlyPin verification", StartPosition = FormStartPosition.Manual,
                                           Location = new Point(80, 100), ClientSize = new Size(360, 220),
                                           TopMost = true, BackColor = Color.Navy }) using (var sample = new Panel {
                Bounds = new Rectangle(20, 20, 110, 75), BackColor = Color.DarkOrange
            }) using (var r = new Review())
            {
                target.Controls.Add(sample);
                target.Show();
                target.Refresh();
                Application.DoEvents();
                Thread.Sleep(150);
                var region = target.RectangleToScreen(new Rectangle(10, 10, 180, 120));
                var desktop = SystemInformation.VirtualScreen;
                using (var frame = Desktop.Grab(desktop))
                {
                    Require(SelectWithMouse(frame, desktop, region.Location, new Point(region.Right, region.Bottom),
                                            null) == region,
                            "drag selection");
                    SelectWithMouse(frame, desktop, region.Location, new Point(region.Right, region.Bottom), null,
                                    true);
                    var point = Desktop.Center(region);
                    Require(SelectWithMouse(frame, desktop, point, point, null) == Desktop.Bounds(target.Handle),
                            "window selection");
                    var nested = sample.RectangleToScreen(sample.ClientRectangle);
                    var inside = Desktop.Center(nested);
                    Require(SelectWithMouse(frame, desktop, inside, inside, null, false, true) == nested,
                            "element selection");
                }
                r.Info.Anchor = Anchor.Create(region, target.Handle);
                r.Before = Desktop.Grab(region);
                Require(r.Before.GetPixel(25, 25).ToArgb() == Color.DarkOrange.ToArgb(), "baseline");
                r.Info.Captured = DateTime.Now;
                target.Left += 75;
                target.Top += 27;
                sample.BackColor = Color.Cyan;
                target.Refresh();
                Application.DoEvents();
                r.After = Workbench.GrabAgain(r.Info.Anchor);
                Require(r.After.GetPixel(25, 25).ToArgb() == Color.Cyan.ToArgb(), "anchored retake");
                using (var frame = Desktop.Grab(desktop))
                {
                    var moved = r.Info.Anchor.Resolve();
                    var point = Desktop.Center(moved);
                    Require(SelectWithMouse(frame, desktop, point, point, r.Info.Anchor) == moved, "manual rebind");
                }
                r.Compare();
                Require(r.Changes.Count > 0, "diff");
                r.Info.Marks.Add(new Mark { Kind = "ignore", A = new Point(0, 0), B = new Point(125, 95) });
                r.Compare();
                Require(r.Changes.Count == 0, "ignored region");
                r.Info.Marks.Clear();
                r.Compare();
                r.Info.Note = "按钮颜色已更新";
                r.Info.Repeated = DateTime.Now;
                r.Save(path);
                r.Save(path);
                using (var loaded = Review.Load(path))
                {
                    Require(loaded.Changes.Count == r.Changes.Count && loaded.Info.Note == r.Info.Note, "reload");
                    var data = loaded.Feedback();
                    Require(loaded.Feedback(2).GetText().Contains(r.Info.Note) && !loaded.Feedback(2).ContainsImage(),
                            "text-only payload");
                    var imageOnly = loaded.Feedback(1);
                    using (var picture = imageOnly.GetImage())
                        Require(picture != null && !imageOnly.ContainsText(), "image-only payload");
                    using (var image = data.GetImage())
                    {
                        Require(image != null && data.GetText().Contains(r.Info.Note), "feedback");
                    }
                }
                using (var pin = new Pin(r.Image(false)))
                {
                    pin.Show();
                    Application.DoEvents();
                    Require(pin.Visible && pin.TopMost, "pin");
                    pin.Close();
                }
                target.Width += 50;
                bool rejected = false;
                try
                {
                    r.Info.Anchor.Resolve();
                }
                catch
                {
                    rejected = true;
                }
                Require(rejected, "resize guard");
                target.Hide();
                using (var editor = new Workbench())
                {
                    editor.Show();
                    editor.Replace(Review.Load(path), false);
                    Application.DoEvents();
                    Require(editor.Visible && editor.ClientSize.Width > 0, "comparison workbench");
                    editor.Refresh();
                    TestSettingsAndTray(editor, folder, previewDirectory);
                }
            }
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
            Directory.Delete(folder);
        }
    }
    static void Preview(Control c, string folder, string file)
    {
        if (folder == null)
            return;
        Directory.CreateDirectory(folder);
        c.Update();
        Application.DoEvents();
        using (var bmp = new Bitmap(c.Width, c.Height))
        {
            c.DrawToBitmap(bmp, new Rectangle(Point.Empty, bmp.Size));
            bmp.Save(Path.Combine(folder, file), System.Drawing.Imaging.ImageFormat.Png);
        }
    }
    static void TestSettingsAndTray(Workbench editor, string temp, string previews)
    {
        var original = new Preferences();
        var path = Path.Combine(temp, "prefs.xml");
        try
        {
            using (var dlg = new SettingsWindow(original, false))
            {
                dlg.Show(editor);
                Application.DoEvents();
                Preview(dlg, previews, "settings.png");
                var children = new System.Collections.Generic.List<Control>();
                Action<Control> visit = null;
                visit = c =>
                {
                    children.Add(c);
                    foreach (Control sub in c.Controls)
                        visit(sub);
                };
                visit(dlg);
                var select = children.Find(c => c is JadeSelect) as JadeSelect;
                Require(select != null, "themed feedback selector");
                select.Focus();
                var down = Message.Create(select.Handle, 0x100, new IntPtr((int)Keys.Down), IntPtr.Zero);
                select.PreProcessMessage(ref down);
                Require(dlg.Draft.FeedbackFormat == 1, "keyboard selects image");
                var popup = select.OpenOptions();
                Application.DoEvents();
                Require(popup.Visible && ((ToolStripMenuItem)popup.Items[1]).Checked, "expanded selection");
                if (previews != null)
                {
                    using (var shot = new Bitmap(select.Width + 16, select.Height + popup.Height + 20)) using (
                        var g = Graphics.FromImage(shot))
                    {
                        g.Clear(Aurora.Panel);
                        select.DrawToBitmap(shot, new Rectangle(new Point(8, 6), select.Size));
                        popup.DrawToBitmap(shot, new Rectangle(new Point(8, select.Height + 10), popup.Size));
                        shot.Save(Path.Combine(previews, "dropdown.png"), System.Drawing.Imaging.ImageFormat.Png);
                    }
                }
                var esc = Message.Create(popup.Handle, 0x100, new IntPtr((int)Keys.Escape), IntPtr.Zero);
                popup.PreProcessMessage(ref esc);
                Application.DoEvents();
                Require(!popup.Visible && select.SelectedIndex == 1, "escape cancels menu");
                popup = select.OpenOptions();
                Application.DoEvents();
                ((ToolStripMenuItem)popup.Items[2]).PerformClick();
                popup.Close();
                Require(dlg.Draft.FeedbackFormat == 2 && original.FeedbackFormat == 0, "popup selection");
                var animation = children.Find(c => c is SoftButton && c.Text == "外观") as Button;
                Require(animation != null, "appearance category");
                animation.PerformClick();
                children.Clear();
                visit(dlg);
                var toggle =
                    children.Find(c => c is ToggleSwitch && c.AccessibleName == "按钮悬停动画") as ToggleSwitch;
                Require(toggle != null, "motion setting");
                toggle.Checked = false;
                Require(!dlg.Draft.Animations && original.Animations, "settings draft isolation");
                dlg.Draft.Write(path);
                var reloaded = Preferences.Read(path);
                Require(!reloaded.Animations && reloaded.FeedbackFormat == 2, "settings roundtrip");
                dlg.Close();
            }
            editor.Activate();
            Application.DoEvents();
            var menu = editor.TrayMenu;
            {
                menu.Show(editor, new Point(110, 70));
                Require(menu.Visible && menu.Items.Count >= 15, "tray opening");
                Application.DoEvents();
                Preview(menu, previews, "tray-menu.png");
                menu.Close();
                editor.PinImage(new Bitmap(40, 30));
                editor.FillMenu(menu);
                Func<string, ToolStripMenuItem> action = text =>
                {
                    foreach (ToolStripItem item in menu.Items)
                        if (item.Text == text)
                            return (ToolStripMenuItem)item;
                    throw new Exception("Missing tray item: " + text);
                };
                action("隐藏全部贴图").PerformClick();
                editor.FillMenu(menu);
                action("显示全部贴图").PerformClick();
                editor.FillMenu(menu);
                action("关闭全部贴图").PerformClick();
                editor.FillMenu(menu);
                Require(action("当前贴图（0）") != null && action("恢复上次关闭的贴图").Enabled, "close pin from menu");
                action("恢复上次关闭的贴图").PerformClick();
                editor.FillMenu(menu);
                Require(action("当前贴图（1）").Enabled, "restore pin from menu");
            }
            var bad = original.Copy();
            bad.CopyKey = bad.CaptureKey;
            bool rejected = false;
            try
            {
                bad.Validate();
            }
            catch (InvalidDataException)
            {
                rejected = true;
            }
            Require(rejected, "duplicate binding guard");
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }
}
