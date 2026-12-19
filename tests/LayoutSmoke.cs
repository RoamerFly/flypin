using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

internal static partial class PinSmoke
{
    static void OnLayoutWindow(Func<Form,bool> match,Action<Form> action)
    {
        var timer=new Timer {Interval=55};
        timer.Tick+=(s,e)=>{
            var form=Application.OpenForms.Cast<Form>().FirstOrDefault(f=>f.Visible && match(f));
            if(form==null) return;
            timer.Stop();timer.Dispose();
            try {action(form);}
            catch(Exception ex){File.WriteAllText(Path.Combine(output,"error.txt"),ex.ToString());Environment.Exit(1);}
        };
        timer.Start();
    }
    static void CheckTranslationPin(Point origin,Size size)
    {
        var watch=System.Diagnostics.Stopwatch.StartNew();
        while(watch.ElapsedMilliseconds<10000)
        {
            Application.DoEvents();
            var windows=Application.OpenForms.Cast<Form>().ToArray();
            Check(!windows.Any(w=>w.Visible && w.Text=="翻译"),"manual dialog appeared");
            var pin=windows.FirstOrDefault(w=>w.Visible && w.Name=="translationPin");
            if(pin==null){System.Threading.Thread.Sleep(20);continue;}
            Check(pin.TopMost && pin.Location==origin && pin.Width==size.Width && pin.Height>=size.Height,"pin bounds " + pin.Bounds);
            var text=(string)Field(pin,"plainText");
            Check(text.Contains("第二段译文"),"missing translation");
            WindowImage(pin,"translation-pin.png");
            Key(pin,Keys.Control|Keys.C);
            Check(Clipboard.GetText()==text,"translation clipboard");
            Key(pin,Keys.Escape);
            Check(!pin.Visible,"translation pin remained visible");
            return;
        }
        throw new Exception("no translation pin");
    }
    static void EditLayout(Form editor)
    {
        var list=(ListBox)editor.Controls["actions"];
        var first=list.GetItemRectangle(0);
        Drag(list,0x201,1,new Point(25,first.Height*2+10),new Point(25,10));
        Check(list.Items[0].ToString()=="画笔","drag did not reorder");
        list.SelectedIndex=0;
        HitButton(editor,"down");HitButton(editor,"up");
        foreach(var label in new[]{"标注工具","录屏","翻译","识字","撤销","贴图","长截图","取消"})
        {
            list.SelectedIndex=list.FindStringExact(label);
            Check(list.SelectedIndex>=0,label);
            var field=editor.Controls["placement"];
            field.GetType().GetProperty("SelectedIndex").SetValue(field,label=="取消"?2:1,null);
        }
        list.SelectedIndex=list.FindStringExact("录屏");
        WindowImage(editor,"toolbar-editor.png");
        HitButton(editor,"apply");
    }
    static ContextMenuStrip LayoutMenu(Form selector)
    {
        var more=(Button)selector.Controls.Find("toolbarOptions",true).Single();
        more.PerformClick();return more.ContextMenuStrip;
    }
    static void RunOverflow(Form selector,string id)
    {
        var menu=LayoutMenu(selector);
        var item=(ToolStripMenuItem)menu.Items[id];
        Check(item!=null && item.Enabled,"overflow availability: "+id);
        item.PerformClick();menu.Close();Application.DoEvents();
    }
    static void LayoutChecks(bool relocated)
    {
        var area=Screen.PrimaryScreen.WorkingArea;
        using(var fixture=new Form {Bounds=new Rectangle(area.Right-460,area.Top+65,380,175),TopMost=true,StartPosition=FormStartPosition.Manual,
            FormBorderStyle=FormBorderStyle.None,BackColor=Color.White})
        using(var font=new Font("Arial",25,FontStyle.Bold))
        {
            fixture.Paint+=(s,e)=>e.Graphics.DrawString("FLYPIN 6789",font,Brushes.Black,16,27);
            fixture.Show(); fixture.Refresh();
            Action<Form> select=f=>{
                var a=f.PointToClient(fixture.PointToScreen(new Point(4,5)));
                Drag(f,0x201,1,a,new Point(a.X+348,a.Y+110));
            };
            Action<Action<Form>> capture=step=>{
                OnLayoutWindow(f=>f.GetType().Name=="Selector",f=>{select(f);step(f);});
                Call(app,"CaptureNew");
            };
            if(!relocated)
            {
                capture(f=>{
                    var region=(Rectangle)Field(f,"selected");
                    OnLayoutWindow(w=>w.GetType().Name=="CaptureLayoutEditor",EditLayout);
                    RunOverflow(f,"customize");
                    Check(((Control)f.Controls.Find("ink-pen",true).Single()).Left==5,"first visible button");
                    Check(!f.Controls.Find("cancel",true).Single().Visible,"hidden button");
                    var menu=LayoutMenu(f);
                    Check(menu.Items["cancel"]==null && menu.Items["actionCopyText"]!=null,"visible vs hidden vs menu");
                    Check(!menu.Items["undoInk"].Enabled,"empty undo enabled");
                    ((ToolStripMenuItem)menu.Items.Cast<ToolStripItem>().First(i=>i.Text=="文本按钮模式")).PerformClick();menu.Close();
                    Check((Rectangle)Field(f,"selected")==region,"layout changed selection");
                    RunOverflow(f,"inkOptions");
                    var ink=(ContextMenuStrip)Field(f,"inkMenu");
                    Check(ink.Visible,"overflow tools did not open");
                    ink.Items.Cast<ToolStripItem>().First(i=>i.Text=="矩形").PerformClick();ink.Close();
                    var layer=f.Controls.Find("captureInkCanvas",true).Single();
                    Drag(layer,0x201,1,new Point(250,35),new Point(290,80));
                    RunOverflow(f,"undoInk");
                    menu=LayoutMenu(f);Check(!menu.Items["undoInk"].Enabled,"overflow undo failed");menu.Close();
                    RunOverflow(f,"actionPin");
                });
                var pin=Pins().Single();
                using(var png=Shot(pin))
                {Check(png.Size==new Size(348,110) && png.GetPixel(250,55).ToArgb()==Color.White.ToArgb(),"undo / pin pixels");}
                pin.Close();
            }
            else
            {
                // Reset inside the editor, then cancel the outer settings window.
                OnLayoutWindow(f=>f.GetType().Name=="SettingsWindow",settings=>{
                    Children(settings).OfType<Button>().Single(b=>b.Text=="截图").PerformClick();
                    OnLayoutWindow(f=>f.GetType().Name=="CaptureLayoutEditor",editor=>{HitButton(editor,"defaults");HitButton(editor,"apply");});
                    HitButton(settings,"customizeLayout");
                    Children(settings).OfType<Button>().Single(b=>b.Text=="取消").PerformClick();
                });
                Call(app,"Settings");
                var prefs=Field(app,"prefs");
                prefs.GetType().GetField("OcrDirectCopy").SetValue(prefs,true);
                capture(f=>{
                    var pen=(Button)f.Controls.Find("ink-pen",true).Single();
                    Check(pen.Left==5 && Field(pen,"CenterGlyph")==null,"relocated order/text mode");
                    RunOverflow(f,"actionCopyText");
                });
                var recognized=Clipboard.GetText();
                var status=((Control)Field(app,"status")).Text;
                Check(recognized.Trim()=="FLYPIN 6789","OCR state: "+status+"; clipboard length="+recognized.Length);
                Clipboard.SetText("等待第二次识别");
                capture(f=>Key(f,Keys.Shift|Keys.C));
                Check(Clipboard.GetText().Trim()=="FLYPIN 6789","Shift+C after selection");
                InstallYoudaoFixture();
                using(var expected=new Bitmap(348,110))
                {
                    capture(f=>{
                        var selected=(Rectangle)Field(f,"selected");
                        Check(selected.Size==expected.Size,"translation selection size");
                        var frame=(Bitmap)Field(f,"frame");
                        // A flat screenshot compresses too well to exercise large form values.
                        var random = new Random(351);
                        for(int y=selected.Top; y<selected.Bottom; y++)
                            for(int x=selected.Left; x<selected.Right; x++)
                                frame.SetPixel(x,y,Color.FromArgb(random.Next(256),random.Next(256),random.Next(256)));
                        using(var pixels=frame.Clone(selected,frame.PixelFormat))
                        using(var g=Graphics.FromImage(expected)) g.DrawImageUnscaled(pixels,Point.Empty);
                        RunOverflow(f,"actionTranslate");
                    });
                    CheckTranslationPin(fixture.PointToScreen(new Point(4,5)),expected.Size);
                    var sent=Path.Combine(output,"translation-input.png");
                    Check(new FileInfo(sent).Length>65536,"large form fixture too small");
                    using(var png=new Bitmap(sent)) Match(expected,png,"selected translation input");
                    var settings=Field(app,"prefs");
                    Call(settings,"SaveYoudaoKey","");
                    bool reached=false;
                    OnLayoutWindow(w=>w.Text=="截图翻译",w=>{
                        OnLayoutWindow(f=>f.GetType().Name=="SettingsWindow",f=>{
                            var rows=(FlowLayoutPanel)Field(f,"rows");
                            var group=rows.Controls.Cast<Control>().Single(c=>c.Text=="截图翻译");
                            Check(f.TopMost && group.Top>=0 && group.Bottom<=rows.ClientSize.Height,"translation section not visible");
                            reached=true;
                            f.Close();
                        });
                        Children(w).OfType<Button>().Single(b=>b.Text=="是").PerformClick();
                    });
                    capture(f=>RunOverflow(f,"actionTranslate"));
                    var wait=System.Diagnostics.Stopwatch.StartNew();
                    while(!reached && wait.ElapsedMilliseconds<5000){Application.DoEvents();System.Threading.Thread.Sleep(15);}
                    Check(reached,"translation settings not opened");
                    InstallYoudaoFixture();
                }
                OnLayoutWindow(f=>f.GetType().Name=="Selector",f=>{
                    SendMessage(f.Handle,0x100,(IntPtr)Keys.Tab,IntPtr.Zero); select(f);
                    var menu=LayoutMenu(f);Check(!menu.Items["actionRecord"].Enabled && !menu.Items["actionLong"].Enabled,"masked recording/long overflow");
                    menu.Close(); f.DialogResult=DialogResult.Cancel;
                });
                Call(app,"CaptureNew");
                capture(f=>{
                    OnLayoutWindow(w=>w.GetType().Name=="CaptureLayoutEditor",editor=>{
                        var list=(ListBox)editor.Controls["actions"];
                        var place=editor.Controls["placement"];
                        for(int i=0;i<list.Items.Count;i++)
                        {
                            list.SelectedIndex=i;
                            place.GetType().GetProperty("SelectedIndex").SetValue(place,2,null);
                        }
                        HitButton(editor,"apply");
                    });
                    RunOverflow(f,"customize");
                    var more=f.Controls.Find("toolbarOptions",true).Single();
                    Check(more.Parent.Controls.Cast<Control>().Count(c=>c.Visible)==1 && more.Visible,"all hidden recovery entry");
                    OnLayoutWindow(w=>w.GetType().Name=="CaptureLayoutEditor",editor=>{HitButton(editor,"defaults");HitButton(editor,"cancel");});
                    RunOverflow(f,"customize");
                    Check(more.Parent.Controls.Cast<Control>().Count(c=>c.Visible)==1,"editor cancel lost layout");
                    OnLayoutWindow(w=>w.GetType().Name=="CaptureLayoutEditor",editor=>{HitButton(editor,"defaults");HitButton(editor,"apply");});
                    RunOverflow(f,"customize");
                    Check(more.Parent.Controls.Cast<Control>().All(c=>c.Visible==(c.Name!="actionQuickSave" && c.Name!="actionPrint")),"restore default layout");
                    f.DialogResult=DialogResult.Cancel;
                });
            }
        }
        File.WriteAllText(Path.Combine(output,relocated?"layout-read.txt":"layout-write.txt"),relocated?
            "PASS: relocated preferences and outer settings cancel; real OCR clipboard text FLYPIN 6789 from overflow and Shift+C; large POST verified pixel-for-pixel; translation pin and error-to-settings navigation; ellipse disables recording and long capture; all-hidden layout, cancel and restore defaults.":
            "PASS: actual drag reordering, up/down, hidden and overflow placement, live text mode, selection unchanged, nested annotation menu, undo and pin pixels.");
    }
}
