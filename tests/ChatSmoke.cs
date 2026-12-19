using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

// Exercises the shipped binary in a fresh portable installation against a local fixture.
static partial class ChatSmoke
{
    [DllImport("user32")]
    static extern IntPtr SendMessage(IntPtr h, int message, IntPtr w, IntPtr l);
    [DllImport("user32")]
    static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32")]
    static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32")]
    static extern IntPtr GetAncestor(IntPtr window, uint flag);
    const BindingFlags Methods = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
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
    static void Mouse(Control f, int msg, Point screen)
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
    static void Command(Control window, Keys keys)
    {
        var message = Message.Create(window.Handle,0x100,(IntPtr)(keys & Keys.KeyCode),IntPtr.Zero);
        Check((bool)window.GetType().GetMethod("ProcessCmdKey",Methods).Invoke(window,new object[]{message,keys}),
            "keyboard command was not handled");
    }
    static void PasteFromComposer(Form chat)
    {
        chat.Activate();
        var input = Find(chat,"question");
        input.Focus();
        Command(input, Keys.Control | Keys.V);
        Until(() => Find(chat,"removePasted").Visible,"Ctrl+V did not attach clipboard picture");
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
                    {
                        Check(chat.Visible && chat.TopMost, "chat disappeared during capture");
                        var frame=(Bitmap)f.GetType().GetField("frame",Methods).GetValue(f);
                        var point=f.PointToClient(chat.PointToScreen(new Point(10,122)));
                        var color=frame.GetPixel(point.X,point.Y);
                        Check(color.ToArgb()==chat.BackColor.ToArgb(),"frozen desktop lost chat: "+color+" vs "+chat.BackColor);
                    }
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
                    if(n == 1) Command(f, Keys.Enter);
                    else if(n == 3) Command(f, Keys.Control | Keys.C);
                    else button.PerformClick();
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
    static void CopyLong(Form app, Assembly assembly, bool horizontal)
    {
        const int width=305, length=4480, frame=640, shift=480;
        using(var expected=new Bitmap(width,length))
        {
            using(var g=Graphics.FromImage(expected))
            {
                g.Clear(Color.White);
                var random=new Random(55);
                for(int y=0;y<length;y++)
                {
                    using(var ink=new Pen(Color.FromArgb(random.Next(256),random.Next(256),random.Next(256))))
                        g.DrawLine(ink,0,y,215,y);
                    if(y%135==8)g.DrawString(y.ToString(),SystemFonts.DefaultFont,Brushes.Black,235,y);
                }
            }
            var type=assembly.GetType("LongCapture",true);
            using(var first=expected.Clone(new Rectangle(0,0,width,frame),expected.PixelFormat))
            using(var stitch=(IDisposable)Activator.CreateInstance(type,new object[]{first}))
            {
                for(int offset=shift;offset<=length-frame;offset+=shift)
                    using(var next=expected.Clone(new Rectangle(0,offset,width,frame),expected.PixelFormat))
                        Check((int)type.GetMethod("Append",new[]{typeof(Bitmap)}).Invoke(stitch,new object[]{next})==shift,
                            "long screenshot could not stitch expected offset");
                var anchor=app.GetType().GetMethod("FinishLongResult",Methods);
                var image=(Bitmap)anchor.Invoke(app,new object[]{stitch,horizontal,true,true});
                if(horizontal) expected.RotateFlip(RotateFlipType.Rotate270FlipNone);
                Check(image.Size==expected.Size,"wrong stitched dimensions");
                expected.Save(Path.Combine(output,horizontal?"wide-source.png":"long-source.png"),ImageFormat.Png);
                app.GetType().GetMethod("OpenImage",Methods).Invoke(app,new object[]{image,"长截图"});
                app.GetType().GetMethod("CopyImage",Methods).Invoke(app,null);
            }
        }
    }
    static void VerifyParts(string prefix, bool horizontal)
    {
        using(var source=new Bitmap(Path.Combine(output,prefix+"-source.png")))
        {
            int last=0;
            for(int index=0;index<3;index++)
                using(var tile=new Bitmap(Path.Combine(output,prefix+"-"+index+".png")))
                {
                    int start=index*(2048-96);
                    int available=(horizontal?source.Width:source.Height)-start;
                    int size=Math.Min(available,2048);
                    Check(tile.Size==(horizontal?new Size(size,source.Height):new Size(source.Width,size)),"tile dimensions");
                    for(int y=0;y<tile.Height;y++) for(int x=0;x<tile.Width;x++)
                        Check(tile.GetPixel(x,y).ToArgb()==source.GetPixel(horizontal?x+start:x,horizontal?y:y+start).ToArgb(),
                            "tile pixel mismatch "+prefix+" "+index+" "+x+","+y);
                    last=start+size;
                }
            Check(last==(horizontal?source.Width:source.Height),"tail missing");
        }
    }
    [STAThread]
    public static int Main(string[] args)
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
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
    static void StartFromTray(Form app)
    {
        var work=app.GetType();
        var handle=app.Handle;
        work.GetMethod("EnablePinSession",Methods).Invoke(app,null);
        work.GetMethod("StartDesktop",Methods).Invoke(app,null);
        var bounds=Screen.PrimaryScreen.WorkingArea;
        using(var surface=new Form { FormBorderStyle=FormBorderStyle.None,StartPosition=FormStartPosition.Manual,
            Bounds=bounds,TopMost=true,ShowInTaskbar=false })
        using(var sample=new Bitmap(bounds.Width,bounds.Height,PixelFormat.Format32bppRgb))
        {
            var pixels=sample.LockBits(new Rectangle(Point.Empty,sample.Size),ImageLockMode.WriteOnly,sample.PixelFormat);
            var bytes=new byte[pixels.Stride*sample.Height];
            new Random(41).NextBytes(bytes);
            Marshal.Copy(bytes,0,pixels.Scan0,bytes.Length);
            sample.UnlockBits(pixels);
            surface.BackgroundImage=sample;
            surface.Show();
            surface.Refresh();
            Application.DoEvents();
            Check(IsWindowVisible(surface.Handle),"test surface is hidden");
            var report=new System.Text.StringBuilder();
            var history=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"env/data/history");
            var shell=(Form)work.GetField("preparedChat",Methods).GetValue(app);
            Check(shell!=null && shell.IsHandleCreated && !shell.Visible,"chat was not prepared invisibly");
            for(int round=0;round<5;round++)
            {
                if(round==2) Window("ScreenshotChat").WindowState=FormWindowState.Minimized;
                if(round==3) Window("ScreenshotChat").Location=new Point(SystemInformation.VirtualScreen.Right+120,bounds.Top);
                if(round==4)
                {
                    Until(()=>Directory.Exists(history) && Directory.GetFiles(history,"*.flypin").Length==4,"missing history");
                    Window("ScreenshotChat").Close();
                    Check(Path.GetFullPath(history).StartsWith(Path.GetFullPath(output)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),"isolated history only");
                    Directory.Move(history,Path.Combine(output,"saved-history"));
                    File.WriteAllText(history,"simulate a history folder blocked by a file");
                }
                var clock=new Stopwatch();
                Exception error=null;
                var area=new Size(Math.Min(1006,bounds.Width-75),Math.Min(393,bounds.Height-150));
                using(var tick=new System.Windows.Forms.Timer {Interval=45})
                {
                    tick.Tick+=(s,e)=>{
                        var selector=Window("Selector");
                        if(selector==null || !selector.Visible) return;
                        tick.Stop();
                        try
                        {
                            var a=Offset(bounds.Location,32,48);
                            Drag(selector,a,Offset(a,area.Width,area.Height));
                            var ask=(Button)Find(selector,"actionAsk");
                            Check(ask.Visible,"missing ask");
                            Application.DoEvents();
                            var center=ask.PointToScreen(new Point(ask.Width/2,ask.Height/2));
                            Check(WindowFromPoint(center)==ask.Handle,"ask is covered");
                            clock.Start();
                            Mouse(ask,0x201,center);
                            Mouse(ask,0x202,center);
                            if(selector.DialogResult!=DialogResult.OK) throw new Exception("first click ignored");
                        }
                        catch(Exception ex){error=ex;selector.DialogResult=DialogResult.Cancel;}
                    };
                    tick.Start();
                    SendMessage(handle,0x0312,(IntPtr)1,(IntPtr)(((int)Keys.F10 << 16) | 6));
                    Until(()=>error!=null || clock.IsRunning,"hotkey did not reach selector");
                    if(error!=null) throw error;
                }
                var chat=Window("ScreenshotChat");
                Check(chat!=null && chat.Visible && !app.Visible,"no chat on click "+round);
                Check(IsWindowVisible(chat.Handle),"WinForms Visible is true but Windows hid the chat on click "+(round+1));
                var elapsed=clock.ElapsedMilliseconds;
                var preview=(PictureBox)Find(chat,"lastImage");
                report.AppendLine("click "+(round+1)+" to UI "+elapsed+"ms; state "+chat.WindowState+"; topmost "+chat.TopMost);
                File.WriteAllText(Path.Combine(output,"chat-test.txt"),report.ToString());
                Check(chat.TopMost && chat.WindowState!=FormWindowState.Minimized && Screen.AllScreens.Any(m=>m.WorkingArea.IntersectsWith(chat.Bounds)),"chat not visible on screen, click "+(round+1)+" "+report);
                Until(()=>preview.Image!=null && Find(chat,"state").Text.Contains((round==4 ? 1 : round+1)+" 条"),"attachment not ready");
                var point=preview.PointToScreen(new Point(preview.Width/2,preview.Height/2));
                Until(()=>GetAncestor(WindowFromPoint(point),2)==chat.Handle,"another window covered the chat");
                if(round==4) Until(()=>((Control)work.GetField("status",Methods).GetValue(app)).Text.Contains("历史保存失败"),"history write failure not observed");
                report.AppendLine("ready "+clock.ElapsedMilliseconds+"ms");
            }
            Window("ScreenshotChat").Close();
            File.WriteAllText(Path.Combine(output,"chat-test.txt"),report+"PASS: hidden workbench, first click, repeat, minimized and offscreen recovery, 4 saved, fresh window with blocked history.");
        }
    }

    static int Run(string[] args)
    {
        output = args[0];
        try
        {
            var assembly = Assembly.LoadFrom(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "FlyPin.exe"));
            var work = assembly.GetType("Workbench", true);
            if(args.Length==4 && args[1]=="fullscreen")
            {
                using(var app=(Form)Activator.CreateInstance(work,true)) FullscreenTest(app,args[2],args[3]);
                return 0;
            }
            if(args.Length==2 && args[1]=="startup")
            {
                using(var app=(Form)Activator.CreateInstance(work,true)) StartFromTray(app);
                return 0;
            }
            if (args.Length == 2)
            {
                using (var live = (Form)Activator.CreateInstance(work,true)) LiveDeepSeek(live,args[1]);
                return 0;
            }
            if (args.Length == 3 && args[1] == "youdao")
            {
                using (var live = (Form)Activator.CreateInstance(work,true)) LiveYoudao(live,args[2]);
                return 0;
            }
            using (var app = (Form)Activator.CreateInstance(work, true)) using (
                var target =
                    new Form { Text = "FlyPin 测试练习", StartPosition = FormStartPosition.CenterScreen,
                               ClientSize = new Size(660, 320), TopMost = true, BackColor = Color.FromArgb(40, 98, 120),
                               AutoScaleMode = AutoScaleMode.None }) using (var question = new Label {
                AutoSize = true, Location = new Point(336, 91), ForeColor = Color.White, Text = "6 × 7 = ?"
            })
            {
                var prefs=work.GetField("prefs",Methods).GetValue(app);
                prefs.GetType().GetMethod("SaveVisionKey",Methods).Invoke(prefs,new object[]{"fixture-only"});
                app.Show();
                var commands=(System.Collections.IDictionary)work.GetField("commands",Methods).GetValue(app);
                Until(() => commands.Contains(1),"capture shortcut did not register");
                app.Hide();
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
                Check(!Find(chat,"send").Enabled,"first click did not start the request");
                string file = Path.Combine(output, "received-0.png");
                Until(() => File.Exists(file), "first screenshot not sent");
                var early=Find(chat,"conversation");
                Until(()=>early.Text.Contains("\n4\n"),"first token was not drawn");
                var active=early.Controls.Find("answerBubble",true).Single();
                Check(!File.Exists(Path.Combine(output,"first-finished.txt")) && !early.Text.Contains("hidden") &&
                      active.Top>=0 && active.Bottom<=early.ClientSize.Height,"first token hidden or late");
                var box = (TextBox)Find(chat, "question");
                using(var draft=new Bitmap(32,24)) Clipboard.SetImage(draft);
                PasteFromComposer(chat);
                box.Text = "把两次答案相加";
                question.Text = "9 + 6 = ?";
                target.BackColor = Color.FromArgb(119, 75, 54);
                target.Refresh();
                var workArea=Screen.FromControl(target).WorkingArea;
                target.Location=new Point(workArea.Left+15,workArea.Top+50);
                chat.Location=new Point(workArea.Right-chat.Width-12,workArea.Top+12);
                chat.Activate();
                Application.DoEvents();
                Select(() => {
                    // Deliver the same WM_HOTKEY used by the successfully registered screenshot key.
                    SendMessage(app.Handle,0x0312,(IntPtr)1,(IntPtr)(((int)Keys.F10 << 16) | 6));
                    Until(() => chat.Visible && Window("Selector")==null &&
                          File.Exists(Path.Combine(output,"received-1.png")),"regular shortcut did not continue chat");
                }, target, chat, 1, false);
                Check(Object.ReferenceEquals(chat, Window("ScreenshotChat")), "second screenshot opened another chat");
                var transcript = Find(chat, "conversation");
                Until(() => transcript.Text.Contains("15"), "missing second answer: " + transcript.Text);
                var newest=transcript.Controls.Find("answerBubble",true).Last();
                Check(newest.Top>=0 && newest.Bottom<=transcript.ClientSize.Height,"latest answer offscreen "+newest.Bounds+" viewport "+transcript.ClientSize+" pos "+((Panel)transcript).AutoScrollPosition+" min "+((Panel)transcript).AutoScrollMinSize+" display "+transcript.DisplayRectangle+" children "+string.Join(",",transcript.Controls.Cast<Control>().Select(c=>c.Top.ToString())));
                ((Panel)transcript).AutoScrollPosition=Point.Empty;
                ((Button)Find(chat,"latestAnswer")).PerformClick();
                Check(newest.Top>=0 && newest.Bottom<=transcript.ClientSize.Height,"latest answer button failed");
                var firstQuestion = transcript.Controls.Find("questionBubble",true).First();
                var firstAnswer = transcript.Controls.Find("answerBubble",true).First();
                Check(firstQuestion.Right > firstAnswer.Right && firstQuestion.Left > firstAnswer.Left,
                    "bubble sides are not separated");
                Check(transcript.Controls.Find("screenshotThumbnail",true).Length==2, "screenshot history thumbnails");
                Size normal = chat.Size;
                chat.Width = chat.MinimumSize.Width;
                Application.DoEvents();
                Check(transcript.Controls.Cast<Control>().All(c => c.Left >= 0 && c.Right <= transcript.ClientSize.Width),
                    "narrow bubble layout clips columns");
                chat.Size = normal;
                chat.Location = Screen.PrimaryScreen.WorkingArea.Location + new Size(20,20);
                chat.Activate();
                chat.Refresh();
                Application.DoEvents();
                var bubbleArea = chat.RectangleToScreen(chat.ClientRectangle);
                using (var shot=new Bitmap(bubbleArea.Width,bubbleArea.Height))
                using (var g=Graphics.FromImage(shot))
                {
                    g.CopyFromScreen(bubbleArea.Location,Point.Empty,bubbleArea.Size);
                    shot.Save(Path.Combine(output,"bubble-chat.png"),ImageFormat.Png);
                }
                Check(Find(chat,"removePasted").Visible,"capture consumed a pasted draft");
                ((Button)Find(chat,"removePasted")).PerformClick();
                Check(box.Text=="把两次答案相加" && !transcript.Text.Contains(box.Text),"capture consumed a manual draft");
                ((Button)Find(chat, "send")).PerformClick();
                Until(() => transcript.Text.Contains("503"), "HTTP failure not displayed");
                Check(!transcript.Text.Contains("正在等待模型回复"),"failed placeholder remained");
                ((Button)Find(chat, "send")).PerformClick();
                Until(() => transcript.Text.Contains("57"), "follow-up lost during retry");
                Select(() => ((Button)Find(chat, "nextCapture")).PerformClick(), target, chat, 2, true);
                Check(chat.Visible && transcript.Text.Contains("42"), "cancel lost conversation");
                chat.Location = new Point(workArea.Right-chat.Width-12,workArea.Top+12);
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
                // The ordinary screenshot shortcut still exposes Ctrl+C even with a chat open.
                Select(() => work.GetMethod("CaptureNew",Methods).Invoke(app,null),target,chat,3,false);
                PasteFromComposer(chat);
                Check(File.ReadAllText(Path.Combine(output,"count.txt"))=="4","paste auto-sent an image");
                ((Button)Find(chat,"removePasted")).PerformClick();
                Check(!Find(chat,"removePasted").Visible,"remove left a draft image");
                PasteFromComposer(chat);
                box.Text="粘贴截图";
                ((Button)Find(chat,"send")).PerformClick();
                Until(() => transcript.Text.Contains("已收到粘贴截图"),"clipboard screenshot missing");
                Check(!Find(chat,"send").Enabled && !transcript.Text.Contains("第20行回复"),"partial text was not live");
                Until(()=>Find(chat,"send").Enabled && transcript.Text.Contains("第20行回复"),"incomplete long stream");
                var longAnswer=transcript.Controls.Find("answerBubble",true).Last();
                Check(longAnswer.Top>=0 && longAnswer.Top<16 && longAnswer.Bottom>transcript.ClientSize.Height,
                      "long answer did not align to its beginning "+longAnswer.Bounds);

                foreach (bool horizontal in new[]{false,true})
                {
                    CopyLong(app, assembly, horizontal);
                    PasteFromComposer(chat);
                    if (!horizontal)
                    {
                        chat.Update();
                        var area = chat.RectangleToScreen(chat.ClientRectangle);
                        using(var snapshot = new Bitmap(area.Width, area.Height))
                        using(var image = Graphics.FromImage(snapshot))
                        {
                            image.CopyFromScreen(area.Location, Point.Empty, area.Size);
                            snapshot.Save(Path.Combine(output,"pasted-chat.png"),ImageFormat.Png);
                        }
                    }
                    box.Text=horizontal?"读横向长图":"读纵向长图";
                    ((Button)Find(chat,"send")).PerformClick();
                    string proof=horizontal?"已收到横向长图":"已收到纵向长图";
                    Until(() => transcript.Text.Contains(proof),"long image parts missing: "+proof);
                    VerifyParts(horizontal?"wide":"long",horizontal);
                }
                var clip = assembly.GetType("OcrClipboard").GetMethod("Copy",BindingFlags.Static|BindingFlags.NonPublic);
                var seeded = (Task<string>)clip.Invoke(null,new object[]{chat,"文本仍可粘贴"});
                Until(() => seeded.IsCompleted,"text clipboard seed timed out");
                Check(seeded.Result == null,"text clipboard seed failed: " + seeded.Result);
                box.Focus();
                SendMessage(box.Handle,0x0302,IntPtr.Zero,IntPtr.Zero);
                Check(box.Text=="文本仍可粘贴" && !Find(chat,"removePasted").Visible,"plain text paste: "+box.Text);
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
                Check(File.ReadAllText(Path.Combine(output, "count.txt")) == "8", "unexpected network request");
                Check(File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "env/data/settings.xml"))
                          .Contains("只给出答案"),
                      "prompt not saved");
                Check(!File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "env/data/settings.xml"))
                           .Contains("fixture-only"),
                      "secret persisted");
                CustomTranslation(app,assembly);

                // A missing model holds the image locally until the connection is accepted.
                prefs=work.GetField("prefs",Methods).GetValue(app);
                prefs.GetType().GetField("VisionModel").SetValue(prefs,"");
                prefs.GetType().GetMethod("SaveVisionKey",Methods).Invoke(prefs,new object[]{""});
                using(var sample=new Bitmap(31,35))
                    work.GetMethod("AskScreenshot",Methods).Invoke(app,new object[]{sample});
                chat=Window("ScreenshotChat");
                Check(Find(chat,"state").Text.Contains("待发送"),"missing connection did not hold screenshot");
                Find(chat,"rules").Text="只核对截图";
                using (var configure = new System.Windows.Forms.Timer { Interval = 60 })
                {
                    configure.Tick += (sender, evt) =>
                    {
                        var dialog = Application.OpenForms.Cast<Form>().FirstOrDefault(f => f.Text == "问答模型连接");
                        if (dialog == null)
                            return;
                        configure.Stop();
                        Check(Find(dialog,"endpoint").Visible && Find(dialog,"model").Text=="","custom preset reload");
                        Find(dialog,"model").Text = "history-vision";
                        using(var b=new Bitmap(dialog.Width,dialog.Height))
                        {
                            dialog.DrawToBitmap(b,new Rectangle(Point.Empty,b.Size));
                            b.Save(Path.Combine(output,"custom-connection.png"));
                        }
                        ((Button)dialog.AcceptButton).PerformClick();
                    };
                    configure.Start();
                    ((Button)Find(chat, "connection")).PerformClick();
                }
                Until(()=>Find(chat,"conversation").Text.Contains("已收到历史截图"),"setup did not resume first screenshot");
                chat.Close();
            }
            File.WriteAllText(Path.Combine(output, "chat-test.txt"),
                              "PASS: automatic first capture, manual draft retained, automatic send after connection setup, visible SSE tokens before completion, split UTF-8, JSON compatibility, visible chat through capture, answer scroll and jump. Configured global capture hotkey continued the existing chat; Enter asked, Ctrl+C copied. " +
                              "Actual clipboard Ctrl+V staged an image, removal and original text paste worked. Native pixels across all vertical and horizontal " +
                              "long screenshot tiles matched the source, including overlap and tail. Shared rules, resize/move/queue, annotation, retry and cancellation passed. " +
                              "Custom screenshot translation sent the screenshot and configured credential to its fixture endpoint and displayed the returned text.");
            return 0;
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(output, "chat-test.txt"), ex.ToString());
            return 1;
        }
    }

    static void CustomTranslation(Form app,System.Reflection.Assembly assembly)
    {
        var work=app.GetType();
        var prefs=work.GetField("prefs",Methods).GetValue(app);
        var type=prefs.GetType();
        type.GetField("CustomTranslation").SetValue(prefs,true);
        type.GetField("TranslationAddress").SetValue(prefs,type.GetField("VisionEndpoint").GetValue(prefs));
        type.GetField("TranslationModel").SetValue(prefs,"custom-translation-fixture");
        type.GetMethod("SaveTranslationKey",Methods).Invoke(prefs,new object[]{"translation-fixture"});
        using(var review=(IDisposable)Activator.CreateInstance(assembly.GetType("Review")))
        using(var timer=new System.Windows.Forms.Timer { Interval=50 })
        {
            var image=new Bitmap(204,83);
            using(var g=Graphics.FromImage(image)) g.Clear(Color.CadetBlue);
            review.GetType().GetField("Before").SetValue(review,image);
            Form dialog=null;
            string result=null;
            var deadline=System.Diagnostics.Stopwatch.StartNew();
            timer.Tick+=(s,e)=>{
                if(dialog==null)
                {
                    dialog=Application.OpenForms.Cast<Form>().FirstOrDefault(f=>f.Visible && f.Text=="翻译");
                    if(dialog!=null) ((Button)Find(dialog,"sendTranslation")).PerformClick();
                    return;
                }
                if(!Find(dialog,"copyTranslation").Enabled && deadline.ElapsedMilliseconds<5500) return;
                result=Find(dialog,"translationResult").Text;
                timer.Stop(); dialog.Close();
            };
            timer.Start();
            work.GetMethod("TranslateImage",Methods).Invoke(app,new object[]{review});
            Check(result=="自定义译文","custom translation response: "+result);
            using(var sent=new Bitmap(Path.Combine(output,"custom-translation-input.png")))
                Check(sent.Size==image.Size && sent.GetPixel(0,0).ToArgb()==Color.CadetBlue.ToArgb(),"custom translation input changed");
        }
    }

    static void LiveDeepSeek(Form app,string path)
    {
        var work=app.GetType();
        var prefs=work.GetField("prefs",Methods).GetValue(app);
        var type=prefs.GetType();
        type.GetField("ChatInstructions").SetValue(prefs,"只返回数字，不要输出其它文字。");
        Action<string> ask=question=>{
            using(var image=new Bitmap(1006,393))
            using(var g=Graphics.FromImage(image))
            using(var font=new Font("Arial",48,FontStyle.Bold))
            {
                g.Clear(Color.White);
                g.DrawString(question,font,Brushes.Black,280,140);
                work.GetMethod("AskScreenshot",Methods).Invoke(app,new object[]{image});
            }
        };
        ask("38 + 47 = ?");
        var chat=Window("ScreenshotChat");
        Exception failure=null;
        using(var timer=new System.Windows.Forms.Timer {Interval=100})
        {
            timer.Tick+=(s,e)=>{
                var f=Application.OpenForms.Cast<Form>().FirstOrDefault(w=>w.Text=="问答模型连接");
                if(f==null) return;
                timer.Stop();
                try
                {
                    Check(Find(f,"visionProvider").Text=="DeepSeek" && Find(f,"visionModels").Text=="deepseek-flash","wrong preset");
                    Check(!Find(f,"endpoint").Visible && ((TextBox)Find(f,"key")).UseSystemPasswordChar,"unexpected address or unmasked key");
                    Find(f,"key").Text=File.ReadAllText(path).Trim();
                    var verify=(Button)Find(f,"verifyVision");
                    verify.PerformClick();
                    Until(()=>verify.Enabled,"DeepSeek probe timeout");
                    Check(verify.Text=="验证通过","DeepSeek image validation");
                    using(var b=new Bitmap(f.Width,f.Height))
                    {
                        f.DrawToBitmap(b,new Rectangle(Point.Empty,b.Size));
                        b.Save(Path.Combine(output,"deepseek-connection.png"));
                    }
                    ((Button)f.AcceptButton).PerformClick();
                }
                catch(Exception ex) {failure=ex;f.Close();}
            };
            timer.Start();
            ((Button)Find(chat,"connection")).PerformClick();
        }
        if(failure!=null) throw failure;
        var transcript=Find(chat,"conversation");
        Until(() => transcript.Text.Contains("\n85\n"),"DeepSeek did not return the first expected answer");
        Until(()=>Find(chat,"send").Enabled,"first reply still pending");
        Action<string> checkAnswer=name=>{
            Application.DoEvents();
            var last=transcript.Controls.Find("answerBubble",true).Last();
            Check(last.Top>=0 && last.Bottom<=transcript.ClientSize.Height,"DeepSeek answer offscreen "+last.Bounds);
            using(var snap=new Bitmap(chat.Width,chat.Height))
            {
                chat.DrawToBitmap(snap,new Rectangle(Point.Empty,snap.Size));
                snap.Save(Path.Combine(output,name+".png"));
            }
        };
        var preview=transcript.Controls.Find("screenshotThumbnail",true).First();
        checkAnswer("first-reply");
        Check(preview.Width==256 && preview.Height==100,"wide preview cropped "+preview.Size);
        Find(chat,"rules").Text="把当前图片里的算式结果加上上一题的答案。只返回数字。";
        ask("17 x 4 = ?");
        Until(() => transcript.Text.Contains("\n153\n"),"DeepSeek did not return the contextual answer");
        Until(()=>Find(chat,"send").Enabled,"second reply still pending");
        checkAnswer("second-reply");
        chat.Close();
        File.WriteAllText(Path.Combine(output,"chat-test.txt"),
            "PASS: 1006 x 393, visible replies and uncropped preview. Actual DeepSeek deepseek-flash via FlyPin screenshot chat. Input 38 + 47 returned 85. Second image 17 x 4 with previous-answer context returned 153. Test used synthetic images.");
    }

    static void LiveYoudao(Form app,string path)
    {
        var fields = File.ReadAllLines(path).Where(line => !string.IsNullOrWhiteSpace(line))
            .Select(line => line.Split(new[]{':','：','='},2).Last().Trim()).ToArray();
        Check(fields.Length==2 && fields.All(value => value.Length > 0),"Expected two Youdao credential fields");
        var prefs=app.GetType().GetField("prefs",Methods).GetValue(app);
        prefs.GetType().GetField("YoudaoAppId").SetValue(prefs,fields[0]);
        prefs.GetType().GetMethod("SaveYoudaoKey",Methods).Invoke(prefs,new object[]{fields[1]});
        var review=Activator.CreateInstance(app.GetType().Assembly.GetType("Review"));
        var bitmap=new Bitmap(680,160);
        using(var g=Graphics.FromImage(bitmap))
        using(var font=new Font("Arial",25))
        {
            g.Clear(Color.White);
            g.DrawString("The museum opens at 9 a.m.",font,Brushes.Black,14,18);
            g.DrawString("Please bring your ticket.",font,Brushes.Black,14,80);
        }
        review.GetType().GetField("Before").SetValue(review,bitmap);
        Exception failure=null;
        using((IDisposable)review)
        using(var timer=new System.Windows.Forms.Timer {Interval=90})
        {
            bool sent=false;
            var wait=Stopwatch.StartNew();
            timer.Tick+=(s,e)=>{
                var dialog=Application.OpenForms.Cast<Form>().FirstOrDefault(f=>f.Text=="翻译");
                if(dialog==null)return;
                if(!sent){sent=true;((Button)Find(dialog,"sendTranslation")).PerformClick();return;}
                var result=Find(dialog,"translationResult").Text;
                if(!Find(dialog,"copyTranslation").Enabled && wait.ElapsedMilliseconds<16000)return;
                timer.Stop();
                try
                {
                    Check(result.Contains("博物馆") && result.Contains("上午") && result.Contains("票"),
                          "Unexpected Youdao result: "+result);
                    var preview=(PictureBox)Find(dialog,"translationPreview");
                    var mapped=(Bitmap)preview.Image;
                    var selector=Find(dialog,"translationLayer");
                    var selection=selector.GetType().GetProperty("SelectedIndex");
                    Check((int)selection.GetValue(selector,null)==1 && mapped.Size==bitmap.Size,"overlay not active");
                    mapped.Save(Path.Combine(output,"overlay.png"),ImageFormat.Png);
                    selection.SetValue(selector,0,null);
                    var original=(Bitmap)preview.Image;
                    original.Save(Path.Combine(output,"source.png"),ImageFormat.Png);
                    Check(!ReferenceEquals(mapped,original),"original comparison not available");
                    int changes=0;
                    for(int y=0;y<original.Height;y++) for(int x=0;x<original.Width;x++)
                    {
                        if(mapped.GetPixel(x,y)==original.GetPixel(x,y))continue;
                        changes++;
                        Check(x<590 && y>5 && y<145,"overlay changed pixels outside document text");
                    }
                    Check(changes>200,"overlay did not replace the source text");
                    selection.SetValue(selector,1,null);
                    var read=(Button)Find(dialog,"readTranslation");
                    read.PerformClick();
                    Check(read.Text=="停止朗读","reading button did not start Windows speech");
                    read.PerformClick();
                    Check(read.Text=="朗读","reading button did not stop");
                    var speechType=app.GetType().Assembly.GetType("WindowsSpeech");
                    var wave=Path.Combine(output,"translation.wav");
                    using(var speaker=(IDisposable)Activator.CreateInstance(speechType, Methods, null, new object[]{"zh-CHS"}, null))
                        speechType.GetMethod("SaveWave",Methods).Invoke(speaker,new object[]{result,wave});
                    byte[] pcm=File.ReadAllBytes(wave);
                    Check(pcm.Length>16000 && System.Text.Encoding.ASCII.GetString(pcm,0,4)=="RIFF" &&
                        pcm.Skip(100).Any(value=>value!=0),"voice output is silent/invalid");
                    dialog.Activate();
                    dialog.Refresh();
                    Application.DoEvents();
                    var area=dialog.RectangleToScreen(dialog.ClientRectangle);
                    using(var shot=new Bitmap(area.Width,area.Height))
                    using(var g=Graphics.FromImage(shot))
                    {
                        g.CopyFromScreen(area.Location,Point.Empty,area.Size);
                        shot.Save(Path.Combine(output,"translation-window.png"),ImageFormat.Png);
                    }
                    File.WriteAllText(Path.Combine(output,"chat-test.txt"),
                        "PASS: actual Youdao translation, toggled and pixel-verified overlay ("+changes+
                        " changed pixels), real Windows voice start/stop and "+pcm.Length+" synthesized WAV bytes. "+result);
                }
                catch(Exception error){failure=error;}
                dialog.Close();
            };
            timer.Start();
            app.GetType().GetMethod("TranslateImage",Methods).Invoke(app,new[]{review});
        }
        if(failure!=null)throw failure;
    }
}
