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
            Check(pinButton.AccessibleDescription=="贴图（Ctrl+T）" &&
                copyText.AccessibleDescription=="识字（Shift+C）" && (bool)Field(copyText,"TextScanGlyph"),
                "icon meanings and shortcuts");
            var copy=form.Controls.Find("actionCopy",true).Single();
            var cancel=form.Controls.Find("cancel",true).Single();
            Check(copy.Right+2==cancel.Left && copy.Top==cancel.Top,"copy should be immediately left of cancel");
            Check(form.Controls.Find("actionTranslate",true).Single().AccessibleDescription=="翻译","translation tooltip names a provider");
            more.PerformClick();
            Check(((ToolStripMenuItem)more.ContextMenuStrip.Items["icons"]).Checked,"icon mode checkmark");
            more.ContextMenuStrip.Items["labels"].PerformClick();
            more.ContextMenuStrip.Close();
            Check(edit.GetType().GetField("CenterGlyph").GetValue(edit)==null && more.Parent.Width>compact,"text mode layout");
            Check(pinButton.AccessibleDescription=="贴图（Ctrl+T）","text mode lost tooltip");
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
        HistoryPump(()=>tip.Visible && tip.Text=="贴图（Ctrl+T）");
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
                    DesktopPointer.MoveTo(Cursor.Position);
                    Key(parent,Keys.F1);
                    var child=(Form)Field(app,"activeSelector");
                    Check(parent.Visible && child!=parent && child.Owner==parent,"the previous capture layer should remain visible");
                    var clean=(Bitmap)Field(child,"cleanFrame");
                    var stamped=(Bitmap)Field(child,"frame");
                    using(var snapshot=clean.Clone(crop,expected.PixelFormat))
                        Match(expected,snapshot,"nested snapshot included the toolbar and hover caption");
                    Check((bool)Field(child,"includeCursor") && !ReferenceEquals(clean,stamped),"nested cursor was not sampled");
                    var pointer=child.PointToClient(Cursor.Position);
                    bool changed=false;
                    var around=Rectangle.Intersect(new Rectangle(Point.Empty,clean.Size),new Rectangle(pointer.X-12,pointer.Y-12,36,36));
                    for(int y=around.Top;y<around.Bottom;y++) for(int x=around.Left;x<around.Right;x++)
                        if(clean.GetPixel(x,y)!=stamped.GetPixel(x,y)) changed=true;
                    Check(changed,"nested screenshot did not contain pointer pixels at trigger position");
                    Key(child,Keys.Escape);
                    Check(parent.Visible && parent.Enabled && (Rectangle)Field(parent,"selected")==monitor,
                        "cancelling nested capture should restore the original selection");

                    var commands=(System.Collections.IDictionary)Field(app,"commands");
                    commands.Add(1,(Action)(()=>Call(app,"CaptureNew")));
                    var stack=new System.Collections.Generic.List<Form> { parent };
                    for(int i=0;i<7;i++)
                    {
                        var previous=stack.Last();
                        var settings=Field(app,"prefs");
                        if(i==0) settings.GetType().GetField("NestedCaptureCursor").SetValue(settings,false);
                        PostMessage(app.Handle,0x312,(IntPtr)1,IntPtr.Zero);
                        HistoryPump(()=>!Equals(Field(app,"activeSelector"),previous));
                        var next=(Form)Field(app,"activeSelector");
                        Check(next.Owner==previous && next.Visible && !previous.Enabled,"capture stack failed at layer "+(i+2));
                        if(i==0)
                        {
                            Check(!(bool)Field(next,"includeCursor") && ReferenceEquals(Field(next,"cleanFrame"),Field(next,"frame")),
                                "the nested cursor remained enabled after opting out");
                            settings.GetType().GetField("NestedCaptureCursor").SetValue(settings,true);
                        }
                        Call(next,"Stage",crop);
                        stack.Add(next);
                    }
                    for(int i=stack.Count-1;i>1;i--)
                    {
                        Key(stack[i],Keys.Escape);
                        Check(Equals(Field(app,"activeSelector"),stack[i-1]) && stack[i-1].Enabled,
                            "Escape did not unwind layer "+(i+1));
                    }
                    HitButton(stack[1],"actionEdit");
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
            app.Hide();
            OnLayoutWindow(f=>f.GetType().Name=="HistoryWindow",history=>{
                Check((bool)Field(app,"busy"),"history did not hold the workbench command lock");
                int visits=0;
                Action dismiss=()=>OnLayoutWindow(selector,capture=>{
                    Check(history.Visible && !app.Visible,"capture hid the history or showed the workbench");
                    visits++;
                    Key(capture,Keys.Escape);
                });
                dismiss();
                PostMessage(app.Handle,0x312,(IntPtr)1,IntPtr.Zero);
                HistoryPump(()=>visits==1 && Field(app,"activeSelector")==null);
                dismiss();
                Call(tray,"OnMouseClick",new MouseEventArgs(MouseButtons.Left,1,0,0,0));
                HistoryPump(()=>visits==2 && Field(app,"activeSelector")==null);
                dismiss();
                Tray("截图");
                Check(visits==3 && history.Visible && Field(app,"activeSelector")==null,"history was lost after capture");
                bool customOpened=false;
                OnLayoutWindow(w=>w.Text=="自定义截图",w=>{customOpened=true;w.Close();});
                Tray("自定义 / 延时截图");
                Check(customOpened && history.Visible,"history blocked custom capture");
                history.Close();
            });
            Tray("截图历史…");
            fixture.Hide();
            CaptureErrorDialog(selector);
            fixture.Show();
            fixture.Refresh();
            ThemeChecks();
            CustomRegionChecks(area);
            File.WriteAllText(Path.Combine(output,"capture-layers.txt"),
                "PASS: eight capture layers through the hotkey, Escape unwinds each layer; nested pixels match the toolbar and caption; with modal history open, global capture hotkey, tray left click and tray capture menu all open the capture selector without losing history; a failed quick save can be captured and copied while its error dialog stays open.");
        }
        finally { Cursor.Position=cursor; }
    }
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    static extern int DwmFlush();

    static void CaptureErrorDialog(Func<Form,bool> selector)
    {
        var prefs = Field(app,"prefs");
        var folder = prefs.GetType().GetField("QuickFolder");
        var original = folder.GetValue(prefs);
        var blocked = Path.Combine(output,"file-as-directory.txt");
        File.WriteAllText(blocked,"This file cannot be a save directory.");
        bool copied = false;
        try
        {
            folder.SetValue(prefs,blocked);
            OnLayoutWindow(selector, first => {
                Call(first,"Stage",new Rectangle(30,30,180,100));
                Key(first,Keys.Control | Keys.Shift | Keys.S);
            });
            OnLayoutWindow(f=>f.Text=="截图" && f.Modal, dialog => {
                Check(!(bool)Field(app,"capturing"),"error dialog held capture lock");
                dialog.Activate();
                // Visible is set before the desktop has presented the modal transition.
                var shown = System.Diagnostics.Stopwatch.StartNew();
                HistoryPump(()=>shown.ElapsedMilliseconds >= 300 && dialog.ContainsFocus);
                dialog.Refresh();
                DwmFlush();
                var bounds = dialog.RectangleToScreen(dialog.ClientRectangle);
                using (var expected = new Bitmap(bounds.Width,bounds.Height))
                {
                    using (var graphics = Graphics.FromImage(expected))
                        graphics.CopyFromScreen(bounds.Location,Point.Empty,bounds.Size);
                    bool selected = false;
                    OnLayoutWindow(selector, next => {
                        selected = true;
                        Call(next,"Stage",next.RectangleToClient(bounds));
                        Key(next,Keys.Control | Keys.C);
                    });
                    PostMessage(app.Handle,0x312,(IntPtr)1,IntPtr.Zero);
                    HistoryPump(()=>selected && Field(app,"activeSelector")==null);
                    using (var image = (Bitmap)Clipboard.GetImage())
                    {
                        Check(image.Size == bounds.Size && dialog.Visible,"error window copy or return failed");
                        Match(expected,image,"copied error dialog");
                        image.Save(Path.Combine(output,"captured-error.png"));
                    }
                }
                copied = true;
                ((Button)dialog.AcceptButton).PerformClick();
            });
            Call(app,"CaptureNew");
            Check(copied,"capture error was not copied");
        }
        finally { folder.SetValue(prefs,original); }
    }

    static void CustomRegionChecks(Rectangle monitor)
    {
        var request=new Rectangle(monitor.Left+100,monitor.Top+120,320,160);
        bool configured=false, staged=false;
        OnLayoutWindow(f=>f.GetType().Name=="CaptureSetupWindow",setup=>{
            var placement=setup.Controls.Find("capturePlacement",true).Single();
            var index=placement.GetType().GetProperty("SelectedIndex");
            Check(!setup.Controls.Find("copyCustomCapture",true).Single().Enabled,"direct copy available without a region");
            index.SetValue(placement,2,null);
            ((NumericUpDown)setup.Controls.Find("captureX",true).Single()).Value=request.X;
            ((NumericUpDown)setup.Controls.Find("captureY",true).Single()).Value=request.Y;
            ((NumericUpDown)setup.Controls.Find("captureWidth",true).Single()).Value=request.Width;
            ((NumericUpDown)setup.Controls.Find("captureHeight",true).Single()).Value=request.Height;
            ((NumericUpDown)setup.Controls.Find("captureDelay",true).Single()).Value=.2m;
            ((CheckBox)setup.Controls.Find("captureRatio",true).Single()).Checked=true;
            configured=true;
            WindowImage(setup,"custom-region-settings.png");
            HitButton(setup,"beginCustomCapture");
        });
        OnLayoutWindow(f=>f.GetType().Name=="Selector",selector=>{
            var initial=selector.RectangleToClient(request);
            Check((Rectangle)Field(selector,"selected")==initial,"selector changed the requested pixel rectangle");
            var corner=new Point(initial.Right,initial.Bottom);
            Drag(selector,0x201,1,corner,new Point(corner.X+72,corner.Y+10));
            var resized=(Rectangle)Field(selector,"selected");
            Check(resized.Location==initial.Location && resized.Size==new Size(392,196),"drag did not retain exact 2:1 ratio");
            Key(selector,Keys.Control|Keys.Down);
            var nudged=(Rectangle)Field(selector,"selected");
            Check(nudged.Size==new Size(394,197),"keyboard resize did not retain exact 2:1 ratio");
            staged=true;
            Key(selector,Keys.Escape);
        });
        Tray("自定义 / 延时截图");
        Check(configured && staged && !app.Visible,"custom capture start did not return to the tray");

        var settings=Field(app,"prefs");
        var read=settings.GetType().GetMethod("Read",BindingFlags.Public|BindingFlags.Static);
        var file=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"env/data/settings.xml");
        var last=Field(read.Invoke(null,new object[]{file}),"CaptureSetup");
        Check((decimal)Field(last,"DelaySeconds")==.2m && (int)Field(last,"Width")==320,"custom setup was not persisted");
        OnLayoutWindow(f=>f.GetType().Name=="CaptureSetupWindow",setup=>{
            Check(((NumericUpDown)setup.Controls.Find("captureWidth",true).Single()).Value==320,"custom size was not recalled");
            HitButton(setup,"copyCustomCapture");
        });
        Tray("自定义 / 延时截图");
        Check(Field(app,"activeSelector")==null && !app.Visible,"direct copy opened a selector or workbench");
        using(var bitmap=Clipboard.GetImage())
            Check(bitmap!=null && bitmap.Size==request.Size && ((Bitmap)bitmap).GetPixel(10,10).ToArgb()==Color.SteelBlue.ToArgb(),
                "direct copy did not use exact screen pixels");
        File.WriteAllText(Path.Combine(output,"custom-region.txt"),
            "PASS: exact 320 x 160 region, 0.2-second delay persisted, side/corner keyboard and drag resize retained 2:1, direct clipboard output matched actual screen color and dimensions.");
    }
    static void ThemeChecks()
    {
        var assembly=app.GetType().Assembly;
        var palette=assembly.GetType("Aurora");
        var systemDark=(bool)palette.GetMethod("SystemDark",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,null);
        var active=palette.GetProperty("IsDark",BindingFlags.Static|BindingFlags.NonPublic);
        Check((bool)active.GetValue(null,null)==systemDark,"launch appearance does not follow Windows");
        foreach(int expected in new[]{1,2,0})
        {
            OnLayoutWindow(f=>f.GetType().Name=="SettingsWindow",settings=>{
                Children(settings).OfType<Button>().Single(b=>b.Text=="外观").PerformClick();
                var theme=Children(settings).Single(c=>c.AccessibleName=="界面主题");
                theme.GetType().GetProperty("SelectedIndex").SetValue(theme,expected,null);
                Children(settings).OfType<Button>().Single(b=>b.Text=="应用设置").PerformClick();
            });
            Tray("配置…");
            bool dark=expected==2 || expected==0 && systemDark;
            Check((bool)active.GetValue(null,null)==dark,"theme override was not applied");
            Check((int)Field(Field(app,"prefs"),"Theme")==expected,"theme choice did not persist");
            OnLayoutWindow(f=>f.GetType().Name=="HistoryWindow",history=>{
                var open=history.Controls.Find("open",true).Single();
                Check((history.BackColor.GetBrightness()<.5f)==dark && open.Region==null,"history surface or antialiased button");
                if(expected!=0) WindowImage(history,dark ? "history-dark.png" : "history-light.png");
                history.Close();
            });
            Tray("截图历史…");
        }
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
