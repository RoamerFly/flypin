using System;
using System.Collections.Specialized;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

internal static partial class PinSmoke
{
    static void WindowImage(Control control, string name)
    {
        using (var bmp = new Bitmap(control.Width, control.Height))
        {
            control.DrawToBitmap(bmp, new Rectangle(Point.Empty, bmp.Size));
            Check(bmp.GetPixel(bmp.Width / 2, bmp.Height / 2).ToArgb() != Color.Black.ToArgb(),
                  "empty control render: " + name);
            bmp.Save(Path.Combine(output, name), ImageFormat.Png);
        }
    }
    static string[] TestPaths()
    {
        var names = new[] { "项目时间表.csv", "参考素材",   "项目说明与文件清单（十二月修订稿）.txt",
                            "第一版.txt",     "第二版.txt", "第三版.txt",
                            "最后一页.txt",   "变更记录.md" };
        return names.Select(n => Path.Combine(output, n)).ToArray();
    }
    static Form Drop(params string[] paths)
    {
        var data = new DataObject();
        var list = new StringCollection();
        list.AddRange(paths);
        data.SetFileDropList(list);
        data.SetText("备用文本");
        return (Form)Call(app, "PinData", data);
    }
    static Form PasteText(string text)
    {
        var data = new DataObject();
        data.SetText(text);
        return (Form)Call(app, "PinData", data);
    }
    static string[] FileList(Form pin, bool all)
    {
        return ((DataObject)Call(pin, "FilePayload", all)).GetFileDropList().Cast<string>().ToArray();
    }
    static void SelectionKeys(Assembly assembly)
    {
        var area = new Rectangle(30,40,830,470);
        var selectorType = assembly.GetType("Selector");
        var actionType = assembly.GetType("CaptureAction");
        using (var frame = new Bitmap(area.Width,area.Height))
        using (var card = new Bitmap(Path.Combine(output,"files-pin.png")))
        using (var color = new Bitmap(Path.Combine(output,"color-pin.png")))
        using (var sky = assembly.GetManifestResourceStream("FlyPin.Night.jpg"))
        using (var backdrop = Image.FromStream(sky))
        using (var form = (Form)Activator.CreateInstance(selectorType,new object[] {frame,area,null,false,Enum.Parse(actionType,"Edit")}))
        {
            using (var g=Graphics.FromImage(frame))
            {
                g.DrawImage(backdrop,new Rectangle(Point.Empty,frame.Size));
                g.DrawImageUnscaled(color,15,52);
                g.DrawImageUnscaled(card,388,43);
            }
            form.Show();
            Drag(form,0x201,1,new Point(383,38),new Point(812,396));
            Key(form,Keys.Right);
            Key(form,Keys.Up);
            Key(form,Keys.Shift | Keys.Left);
            Key(form,Keys.Control | Keys.Down);
            WindowImage(form,"selection.png");
            ExerciseInkTools(form);
            var edit=(Button)form.Controls.Find("actionEdit",true).Single();
            var more=(Button)form.Controls.Find("toolbarOptions",true).Single();
            int compact=more.Parent.Width;
            Check(edit.GetType().GetField("CenterGlyph").GetValue(edit)!=null && edit.AccessibleName=="送到工作台","default icon mode");
            var pinButton=form.Controls.Find("actionPin",true).Single();
            var copyText=form.Controls.Find("actionCopyText",true).Single();
            Check(pinButton.Width==34 && pinButton.Height==34,"compact icon dimensions");
            Check(pinButton.AccessibleDescription=="固定到屏幕（Ctrl+T）" &&
                copyText.AccessibleDescription=="识别文字并复制（Shift+C）" && (bool)Field(copyText,"TextScanGlyph"),
                "icon meanings and shortcuts");
            more.PerformClick();
            Check(((ToolStripMenuItem)more.ContextMenuStrip.Items["icons"]).Checked,"icon mode checkmark");
            more.ContextMenuStrip.Items["labels"].PerformClick();
            more.ContextMenuStrip.Close();
            Check(edit.GetType().GetField("CenterGlyph").GetValue(edit)==null && more.Parent.Width>compact,"text mode layout");
            Check(pinButton.AccessibleDescription=="固定到屏幕（Ctrl+T）","text mode lost tooltip");
            WindowImage(form,"selection-text.png");
            Key(form,Keys.Control | Keys.S);
            var expected=Rectangle.FromLTRB(385,37,813,396);
            var actual=(Rectangle)selectorType.GetField("Result").GetValue(form);
            var absolute=expected;
            absolute.Offset(area.Location);
            Check(actual==absolute,"keyboard adjusted bounds " + actual + " vs " + absolute);
            Check(selectorType.GetProperty("ActionTaken",Members).GetValue(form,null).ToString()=="Save","keyboard export");
            using(var pixels=(Bitmap)Call(form,"Cut"))
            using(var source=frame.Clone(expected,frame.PixelFormat)) Match(source,pixels,"capture excludes badge, grips and toolbar");
        }
    }
    static Control ShowPinHover(Form selector, Control pinButton)
    {
        var tip=(Control)Field(selector,"toolbarTip");
        selector.Activate();
        Cursor.Position=selector.PointToScreen(new Point(1,1));
        Application.DoEvents();
        Cursor.Position=pinButton.PointToScreen(new Point(pinButton.Width/2,pinButton.Height/2));
        HistoryPump(()=>tip.Visible && tip.Text=="固定到屏幕（Ctrl+T）");
        var toolbar=pinButton.Parent;
        var area=selector.RectangleToClient(Screen.FromPoint(Cursor.Position).Bounds);
        Check(Rectangle.Intersect(selector.ClientRectangle,area).Contains(tip.Bounds) && !tip.Bounds.IntersectsWith(toolbar.Bounds),
            "hover caption is clipped or covers the toolbar");
        Check(WindowFromPoint(Cursor.Position)==pinButton.Handle,"topmost hover hint blocked mouse input");
        return tip;
    }
    static void CaptureLayerChecks()
    {
        var area=Screen.PrimaryScreen.Bounds;
        var cursor=Cursor.Position;
        var tray=(NotifyIcon)Field(app,"tray");
        Func<Form,bool> selector=f=>f.GetType().Name=="Selector";
        var phase=0;
        using(var fixture=new Form {Bounds=area,TopMost=true,ShowInTaskbar=false,BackColor=Color.SteelBlue,
            FormBorderStyle=FormBorderStyle.None,StartPosition=FormStartPosition.Manual})
        try
        {
            fixture.Show();
            fixture.Refresh();
            app.Hide();
            OnLayoutWindow(selector,f=>{
                phase=1;
                Check(!app.Visible && Field(f,"primary").ToString()=="Copy","tray click must go straight to standard capture");
                Key(f,Keys.Escape);
            });
            Call(tray,"OnMouseClick",new MouseEventArgs(MouseButtons.Left,1,0,0,0));
            HistoryPump(()=>phase==1 && Field(app,"activeSelector")==null);
            Check(!app.Visible,"tray capture cancellation reopened workbench");

            Tray("打开工作台");
            Check(app.Visible,"tray menu failed to show workbench");
            OnLayoutWindow(selector,parent=>{
                Check(!app.Visible,"capture did not hide the already open workbench");
                var monitor=parent.RectangleToClient(area);
                Call(parent,"Stage",monitor);
                var button=parent.Controls.Find("actionPin",true).Single();
                var tip=ShowPinHover(parent,button);
                var bar=button.Parent.Bounds;
                Check(tip.Bottom<=bar.Top,"bottom-edge toolbar caption should flip above the buttons");

                var crop=Rectangle.Union(tip.Bounds,bar);
                using(var expected=new Bitmap(crop.Width,crop.Height))
                {
                    using(var g=Graphics.FromImage(expected))
                        g.CopyFromScreen(parent.PointToScreen(crop.Location),Point.Empty,crop.Size);
                    expected.Save(Path.Combine(output,"toolbar-pin-tooltip.png"),ImageFormat.Png);
                    OnLayoutWindow(f=>selector(f) && f!=parent,child=>{
                        Check(parent.Visible && child.Owner==parent,"the previous capture layer should remain visible");
                        using(var snapshot=((Bitmap)Field(child,"frame")).Clone(crop,expected.PixelFormat))
                            Match(expected,snapshot,"nested snapshot included the toolbar and hover caption");
                        Key(child,Keys.Escape);
                    });
                    Key(parent,Keys.F1);
                    Check(parent.Visible && (Rectangle)Field(parent,"selected")==monitor,
                        "cancelling nested capture should restore the original selection");

                    // Exercise the registered-hotkey route via its Windows message as well as the local key handler.
                    var commands=(System.Collections.IDictionary)Field(app,"commands");
                    commands.Add(1,(Action)(()=>Call(app,"CaptureNew")));
                    OnLayoutWindow(f=>selector(f) && f!=parent,child=>{
                        bool sawThird=false;
                        OnLayoutWindow(f=>selector(f) && f!=child && f!=parent,third=>{
                            sawThird=true;
                            Key(third,Keys.Escape);
                        });
                        PostMessage(app.Handle,0x312,(IntPtr)1,IntPtr.Zero);
                        HistoryPump(()=>sawThird && Equals(Field(app,"activeSelector"),child));
                        Call(child,"Stage",crop);
                        HitButton(child,"actionEdit");
                    });
                    PostMessage(app.Handle,0x312,(IntPtr)1,IntPtr.Zero);
                    phase=2;
                }
            });
            Tray("截图");
            var review=Field(app,"review");
            Check(phase==2 && Field(app,"activeSelector")==null && !app.Visible && review!=null,
                "completing a nested capture should close its overlays and leave the workbench hidden");
            Check(Field(Field(review,"Info"),"Anchor")==null,"nested evidence has an invalid live window anchor");
            Tray("打开工作台");
            Check(app.Visible,"the explicitly requested workbench did not open after capture");
            File.WriteAllText(Path.Combine(output,"capture-layers.txt"),
                "PASS: tray left-click starts capture; cancellation and completion stay in the tray; an edge tooltip flips above the toolbar and remains clickable; nested pixels match the actual toolbar and hint; Esc restores the original selection; tray right-click reopens the workbench.");
        }
        finally { Cursor.Position=cursor; }
    }
    static void CheckCaptureMode(bool expectedText, bool? changeTo)
    {
        using(var timer=new Timer {Interval=80})
        {
            Exception failure=null;
            bool visited=false;
            timer.Tick+=(s,e)=>{
                var f=Application.OpenForms.Cast<Form>().FirstOrDefault(w=>w.GetType().Name=="Selector" && w.Visible);
                if(f==null) return;
                timer.Stop();
                try
                {
                    Drag(f,0x201,1,new Point(120,120),new Point(420,320));
                    var b=(Button)f.Controls.Find("actionEdit",true).Single();
                    bool text=b.GetType().GetField("CenterGlyph").GetValue(b)==null;
                    Check(text==expectedText,"toolbar mode at normal capture");
                    var more=(Button)f.Controls.Find("toolbarOptions",true).Single();
                    if(changeTo.HasValue)
                    {
                        more.PerformClick();
                        more.ContextMenuStrip.Items[changeTo.Value ? "labels" : "icons"].PerformClick();
                        more.ContextMenuStrip.Close();
                        string settings=File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"env/data/settings.xml"));
                        Check(settings.Contains("<CaptureTextButtons>"+(changeTo.Value ? "true" : "false")+"</CaptureTextButtons>"),"mode not written");
                        Check(settings.Contains("<Hotkeys>false</Hotkeys>"),"unrelated preference lost");
                    }
                    visited=true;
                }
                catch(Exception ex) { failure=ex; }
                finally { f.DialogResult=DialogResult.Cancel; }
            };
            timer.Start();
            Tray("截图");
            if(failure!=null) throw failure;
            Check(visited,"capture toolbar not shown");
        }
    }
    static void ChangeSettingsMode(bool expectedText, bool apply)
    {
        Exception failure=null;
        bool visited=false;
        using(var timer=new Timer { Interval=80 })
        {
            timer.Tick+=(sender,e)=>{
                var dialog=Application.OpenForms.Cast<Form>().FirstOrDefault(f=>f.GetType().Name=="SettingsWindow");
                if(dialog==null) return;
                timer.Stop();
                try
                {
                    Children(dialog).OfType<Button>().Single(b=>b.Text=="截图").PerformClick();
                    var mode=Children(dialog).OfType<Button>().Single(b=>b.AccessibleName=="选区工具栏样式");
                    Check(mode.Text==(expectedText ? "文本按钮模式" : "图标模式"),"settings mode");
                    mode.GetType().GetProperty("SelectedIndex").SetValue(mode,expectedText ? 0 : 1,null);
                    Children(dialog).OfType<Button>().Single(b=>b.Text==(apply ? "应用设置" : "取消")).PerformClick();
                    visited=true;
                }
                catch(Exception ex) { failure=ex; dialog.DialogResult=DialogResult.Cancel; }
            };
            timer.Start();
            Call(app,"Settings");
        }
        if(failure!=null) throw failure;
        Check(visited,"capture settings not shown");
    }
    static void WriteContents(Assembly assembly)
    {
        var parse = assembly.GetType("PinColor").GetMethod("TryParse", BindingFlags.Static | BindingFlags.NonPublic);
        string[] samples = {
            "#48C99C",       "#0f08", "rgb(100%, 0%, 50%)", "rgba(0,255,0,0.5)", "hsl(-120,100%,50%)", "4,133,247,128",
            "RebeccaPurple", "正文",  "rgb(999,0,0)",       "hsl(30,4,5)",       "rgba(1,2,3,8)"
        };
        string[] expected = { "FF48C99C", "8800FF00", "FFFF0080", "8000FF00", "FF0000FF", "800485F7",
                              "FF663399", null,       null,       null,       null };
        for (int i = 0; i < samples.Length; i++)
        {
            object[] args = { samples[i], Color.Empty };
            bool ok = (bool)parse.Invoke(null, args);
            Check(ok == (expected[i] != null) && (!ok || ((Color)args[1]).ToArgb().ToString("X8") == expected[i]),
                  "color parse " + samples[i]);
        }
        var color = PasteText("#48C99C");
        using (var image = Shot(color))
            Check(image.GetPixel(90, 82).ToArgb() == Color.FromArgb(72, 201, 156).ToArgb(), "swatch");
        WindowImage(color, "color-pin.png");
        var group = Find(color.ContextMenuStrip.Items, "复制色值");
        Check(group.DropDownItems.Cast<ToolStripItem>().Any(x => x.Text.Contains("rgb(72, 201, 156)")),
              "formatted RGB");
        var plain = PasteText("截图问答\r\n圈出题目后，点选区下方的问答。");
        Check(Find(plain.ContextMenuStrip.Items, "复制原文") != null, "text fallback");
        WindowImage(plain, "text-pin.png");
        var paths = TestPaths();
        Directory.CreateDirectory(paths[1]);
        foreach (string path in paths.Where(p => p != paths[1]))
            File.WriteAllText(path, "FlyPin");
        var files = Drop(paths);
        var pt = new Point(65, 58 + 48 + 20);
        Drag(files, 0x201, 1, pt, pt);
        Check(FileList(files, false).Single() == paths[1], "selected folder");
        Check(FileList(files, true).SequenceEqual(paths), "full file list and original order");
        WindowImage(files, "files-pin.png");
        SelectionKeys(assembly);
        CheckCaptureMode(false,true);
        CheckCaptureMode(true,false);
        CheckCaptureMode(false,null);
        Tray("打开工作台");
        using (var settings=(Form)Activator.CreateInstance(assembly.GetType("SettingsWindow"),
            new object[] { app.GetType().GetField("prefs",Members).GetValue(app),false }))
        {
            settings.Show();
            WindowImage(settings,"settings.png");
        }
        var tray=(ContextMenuStrip)app.GetType().GetProperty("TrayMenu",Members).GetValue(app,null);
        tray.Show(app,Point.Empty);
        var paste=Find(tray.Items,"贴出剪贴板内容");
        Check(paste!=null && paste.Enabled,"tray clipboard pin command");
        paste.Select();
        WindowImage(tray,"tray.png");
        tray.Close();
        Key(files, Keys.PageDown);
        Check(FileList(files, false).Single() == paths[6], "next page");
        Key(files, Keys.PageUp);
        Check(FileList(files, false).Single() == paths[0], "previous page");
        Key(files, Keys.PageDown);
        File.Delete(paths[7]);
        using (var source = Pattern())
        {
            string path = Path.Combine(output, "single.png");
            source.Save(path, ImageFormat.Png);
            var imagePin = Drop(path);
            File.Delete(path);
            using (var result = Shot(imagePin))
                Match(source, result, "single image file decoded without retaining handle");
            imagePin.Close();
            var data = new DataObject();
            using (var stream = new MemoryStream())
            {
                source.Save(stream, ImageFormat.Png);
                long position = stream.Position;
                data.SetData("PNG", false, stream);
                data.SetText("fallback");
                var png = (Form)Call(app, "PinData", data);
                using (var result = Shot(png)) Match(source, result, "PNG before text");
                Check(stream.Position == position, "clipboard stream position");
                png.Close();
            }
        }
        var edit = Children(app).OfType<TextBox>().First(c => c.Multiline);
        var menu = edit.ContextMenuStrip;
        Check(menu != null && menu.Renderer.GetType().Name == "JadeMenuRenderer", "edit menu renderer");
        edit.Enabled = true;
        edit.Text = "FlyPin";
        edit.SelectAll();
        menu.Show(edit, Point.Empty);
        Check(Find(menu.Items, "复制").Enabled, "text selection copy");
        WindowImage(menu, "edit-menu.png");
        Find(menu.Items, "删除").PerformClick();
        Check(edit.Text == "", "edit menu delete");
        menu.Close();
        ChangeSettingsMode(false,true);
    }
    static void ReadContents()
    {
        ChangeSettingsMode(true,false);
        CheckCaptureMode(true,null);
        File.WriteAllText(Path.Combine(output,"toolbar.txt"),
            "PASS: old settings default to icons; live menu switches both ways and preserves other preferences; " +
            "settings Apply and Cancel, relocated second process and next capture; toolbar render in both modes; exact cropped pixels.");
        var color = Pins().Single(p => p.Text.StartsWith("颜色贴图"));
        var files = Pins().Single(p => p.Text == "文件贴图");
        var plain = Pins().Single(p => p.Text == "文字贴图");
        Check(Find(color.ContextMenuStrip.Items, "复制色值") != null &&
                  Find(plain.ContextMenuStrip.Items, "复制原文") != null,
              "restored menus");
        var paths = TestPaths();
        Check(FileList(files, false).Single() == paths[6], "restored selected file and page");
        var pt = new Point(65, 58 + 48 + 20);
        Drag(files, 0x201, 1, pt, pt);
        var group = Find(files.ContextMenuStrip.Items, "文件操作");
        files.ContextMenuStrip.Show(files, Point.Empty);
        group.ShowDropDown();
        Check(!Find(group.DropDownItems, "打开选中项").Enabled && Find(group.DropDownItems, "复制选中路径").Enabled,
              "missing file affordances");
        WindowImage(group.DropDown, "file-menu.png");
        group.HideDropDown();
        files.ContextMenuStrip.Close();
        Key(files, Keys.PageUp);
        Check(FileList(files, false).Single() == paths[0], "restored navigation");
        File.WriteAllText(
            Path.Combine(output, "content.txt"),
            "PASS: 11 color inputs; swatch pixel and RGB menu; text and file routing, row selection, paging, ordered " +
            "CF_HDROP files, missing source actions, image file unlock, PNG precedence and stream position; WinForms " +
            "control renders of settings, tray, pins and menus; edit menu selection and delete; keyboard selection " +
            "move/shrink/expand, Ctrl+S and exact crop pixels; relocated second-process restoration.");
    }
}
