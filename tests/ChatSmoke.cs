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
static class ChatSmoke
{
    [DllImport("user32")]
    static extern IntPtr SendMessage(IntPtr h, int message, IntPtr w, IntPtr l);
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
                Select(() => {
                    // Deliver the same WM_HOTKEY used by the successfully registered screenshot key.
                    SendMessage(app.Handle,0x0312,(IntPtr)1,(IntPtr)(((int)Keys.F10 << 16) | 6));
                    Until(() => chat.Visible && Window("Selector")==null &&
                          File.Exists(Path.Combine(output,"received-1.png")),"regular shortcut did not continue chat");
                }, target, chat, 1, false);
                Check(Object.ReferenceEquals(chat, Window("ScreenshotChat")), "second screenshot opened another chat");
                var transcript = Find(chat, "conversation");
                Until(() => transcript.Text.Contains("15"), "missing second answer: " + transcript.Text);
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
            }
            File.WriteAllText(Path.Combine(output, "chat-test.txt"),
                              "PASS: configured global capture hotkey continued the existing chat; Enter asked, Ctrl+C copied. " +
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
        type.GetField("VisionEndpoint").SetValue(prefs,"https://api.deepseek.com/chat/completions");
        type.GetField("VisionModel").SetValue(prefs,"deepseek-flash");
        type.GetField("ChatInstructions").SetValue(prefs,"只返回数字，不要输出其它文字。");
        type.GetMethod("SaveVisionKey",Methods).Invoke(prefs,new object[]{File.ReadAllText(path).Trim()});
        Action<string> ask=question=>{
            using(var image=new Bitmap(475,135))
            using(var g=Graphics.FromImage(image))
            using(var font=new Font("Arial",27,FontStyle.Bold))
            {
                g.Clear(Color.White);
                g.DrawString(question,font,Brushes.Black,18,34);
                work.GetMethod("AskScreenshot",Methods).Invoke(app,new object[]{image});
            }
        };
        ask("38 + 47 = ?");
        var chat=Window("ScreenshotChat");
        ((Button)Find(chat,"send")).PerformClick();
        var transcript=Find(chat,"conversation");
        Until(() => transcript.Text.Contains("\n85\n"),"DeepSeek did not return the first expected answer");
        Find(chat,"question").Text="把当前图片里的算式结果加上上一题的答案。";
        ask("17 x 4 = ?");
        Until(() => transcript.Text.Contains("\n153\n"),"DeepSeek did not return the contextual answer");
        chat.Close();
        File.WriteAllText(Path.Combine(output,"chat-test.txt"),
            "PASS: actual DeepSeek deepseek-flash via FlyPin screenshot chat. Input 38 + 47 returned 85. Second image 17 x 4 with previous-answer context returned 153. Test used synthetic images.");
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
