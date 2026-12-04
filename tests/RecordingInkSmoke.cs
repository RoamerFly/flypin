using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;

internal static partial class PinSmoke
{
    const int FilmWidth=360, FilmHeight=200;
    static readonly Point ArrowPixel=new Point(104,96), ScenePixel=new Point(330,175);
    static void RunRecordingTarget()
    {
        var work=Screen.PrimaryScreen.WorkingArea;
        using(var target=new Form {StartPosition=FormStartPosition.Manual,FormBorderStyle=FormBorderStyle.None,
            AutoScaleMode=AutoScaleMode.None,TopMost=true,Text="FlyPin 录制测试图",ClientSize=new Size(FilmWidth,FilmHeight),
            Location=new Point(work.Right-FilmWidth-38,work.Bottom-FilmHeight-28),BackColor=Color.FromArgb(18,46,59)})
        {
            bool changed=false;
            target.MouseDown+=(s,e)=>{changed=true;target.Refresh();};
            target.Paint+=(s,e)=>{
                using(var title=new Font("Microsoft YaHei UI",12,FontStyle.Bold))
                    e.Graphics.DrawString("月度记录",title,Brushes.White,10,8);
                for(int i=0;i<5;i++) e.Graphics.FillRectangle(Brushes.SteelBlue,24+i*52,153-i*8,29,24+i*8);
                e.Graphics.FillRectangle(changed ? Brushes.LimeGreen : Brushes.Navy,311,155,42,39);
            };
            target.Shown+=(s,e)=>File.WriteAllText(Path.Combine(output,"target.txt"),
                target.Left+","+target.Top+","+target.Handle.ToInt64());
            Application.Run(target);
        }
    }
    static Form OpenForm(string type)
    {
        return Application.OpenForms.Cast<Form>().FirstOrDefault(f=>f.GetType().Name==type && f.Visible);
    }
    static void HitButton(Control form,string id)
    {
        var b=(Button)form.Controls.Find(id,true).Single();
        Check(b.Enabled,"disabled control "+id);
        b.PerformClick();
    }
    static void RecordWithInk(bool quick)
    {
        string ready=Path.Combine(output,"target.txt");
        var clock=Stopwatch.StartNew();
        while(!File.Exists(ready) && clock.ElapsedMilliseconds<3000) System.Threading.Thread.Sleep(20);
        var target=File.ReadAllText(ready).Split(',').Select(long.Parse).ToArray();
        var origin=new Point((int)target[0],(int)target[1]);
        var handle=(IntPtr)target[2];
        string name=quick ? "quick" : "edited";
        int state=0;
        using(var timer=new Timer {Interval=80})
        {
            timer.Tick+=(s,e)=>{
                try
                {
                    var picker=OpenForm("Selector");
                    if(state==0 && picker!=null)
                    {
                        state++;
                        var a=picker.PointToClient(origin);
                        Drag(picker,0x201,1,a,new Point(a.X+FilmWidth,a.Y+FilmHeight));
                        Key(picker,Keys.G);
                        return;
                    }
                    var options=Application.OpenForms.Cast<Form>().FirstOrDefault(f=>f.Text=="录制选项");
                    if(state==1 && options!=null)
                    {
                        state++;
                        var check=Children(options).Single(c=>c.Text.StartsWith("快速 MP4"));
                        check.GetType().GetProperty("Checked").SetValue(check,quick,null);
                        ((Button)options.AcceptButton).PerformClick();
                        return;
                    }
                    var bar=Application.OpenForms.Cast<Form>().FirstOrDefault(f=>f.Text==(quick?"FlyPin · 快速 MP4":"FlyPin · 录屏"));
                    var surface=OpenForm("RecordingInkSurface");
                    if(state==2 && bar!=null)
                    {
                        state=quick ? 3 : 20;
                        if(!quick)
                        {
                            HitButton(bar,"ink-arrow");
                            Drag(OpenForm("RecordingInkSurface"),0x201,1,new Point(40,185),new Point(150,185));
                        }
                        clock.Restart();
                        return;
                    }
                    if(state==20 && clock.ElapsedMilliseconds>1000)
                    {
                        state=21;
                        HitButton(bar,"restart");
                        return;
                    }
                    if(state==21)
                    {
                        var confirm=Application.OpenForms.Cast<Form>().FirstOrDefault(f=>f.Text=="重新录制");
                        if(confirm!=null){state=22;((Button)confirm.AcceptButton).PerformClick();}
                        return;
                    }
                    if(state==22 && bar.Controls["pause"].Enabled)
                    {
                        Check(!bar.Controls.Find("inkUndo",true).Single().Enabled,"restart retained annotations");
                        HitButton(bar,"ink-");
                        state=3;clock.Restart();return;
                    }
                    if(state==3 && clock.ElapsedMilliseconds>1300)
                    {
                        HitButton(bar,"ink-arrow");
                        surface=OpenForm("RecordingInkSurface");
                        Check(surface!=null && surface.Bounds==new Rectangle(origin,new Size(FilmWidth,FilmHeight)),"drawing surface bounds");
                        var screen=surface.PointToScreen(ArrowPixel);
                        Check(WindowFromPoint(screen)==surface.Handle,"empty drawing surface did not receive mouse");
                        Drag(surface,0x201,1,new Point(42,96),new Point(157,96));
                        HitButton(bar,"inkColor");
                        HitButton(bar,"inkWidth");
                        HitButton(bar,"ink-box");
                        Drag(surface,0x201,1,new Point(171,43),new Point(269,129));
                        HitButton(bar,"ink-number");
                        Drag(surface,0x201,1,new Point(297,90),new Point(297,90));
                        HitButton(bar,"ink-ellipse");
                        Drag(surface,0x201,1,new Point(24,47),new Point(66,79));
                        HitButton(bar,"ink-pen");
                        Drag(surface,0x201,1,new Point(94,51),new Point(132,70));
                        HitButton(bar,"ink-");
                        Check(WindowFromPoint(screen)==handle,"ink blocked clicks through an existing mark");
                        var packed=(IntPtr)((ArrowPixel.Y<<16)|ArrowPixel.X);
                        SendMessage(handle,0x201,(IntPtr)1,packed);
                        SendMessage(handle,0x202,IntPtr.Zero,packed);
                        if(!quick) WindowImage(bar,"recording-controller.png");
                        state++;clock.Restart();return;
                    }
                    if(state==4 && clock.ElapsedMilliseconds>1100)
                    {
                        state++;
                        if(!quick) HitButton(bar,"pause");
                        return;
                    }
                    if(state==5 && (quick || ((Button)bar.Controls["pause"]).Text=="继续"))
                    {
                        HitButton(bar,"inkClear");
                        Check(OpenForm("RecordingInkSurface")==null,"clear left surface blocking desktop");
                        HitButton(bar,"inkUndo");
                        Check(OpenForm("RecordingInkSurface")!=null,"undo clear did not restore visible annotations");
                        HitButton(bar,"inkRedo");
                        state++;clock.Restart();return;
                    }
                    if(state==6 && clock.ElapsedMilliseconds>500)
                    {
                        state++;clock.Restart();
                        if(!quick) HitButton(bar,"pause");
                        return;
                    }
                    if(state==7 && clock.ElapsedMilliseconds>1400)
                    {
                        state++;
                        HitButton(bar,quick ? "save" : "stop");
                        return;
                    }
                    var editor=OpenForm("RecordingEdit");
                    if(!quick && state==8 && editor!=null && ((PictureBox)editor.Controls.Find("framePreview",true).Single()).Image!=null)
                    {
                        state++;
                        HitButton(editor,"export");
                    }
                }
                catch(Exception ex)
                {
                    File.WriteAllText(Path.Combine(output,"error.txt"),"recording state "+state+": "+ex);
                    Environment.Exit(1);
                }
            };
            timer.Start();
            SaveWithPicker(()=>Call(app,"CaptureNew"),name+"-ink.mp4",475);
            timer.Stop();
        }
        Check(state==(quick?8:9) && OpenForm("RecordingInkSurface")==null,"recording flow or orphan window");
        VerifyInkFrames(name);
    }
    static void VerifyInkFrames(string name)
    {
        string movie=Path.Combine(output,name+"-ink.mp4");
        var info=new ProcessStartInfo(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"env/bin/ffmpeg.exe"),
            "-v error -i \""+movie+"\" -map 0:v -fps_mode passthrough -pix_fmt rgb24 -f rawvideo pipe:1") {
            UseShellExecute=false, CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true };
        byte[] bytes;
        using(var p=Process.Start(info)) using(var memory=new MemoryStream())
        {
            var err=p.StandardError.ReadToEndAsync();
            p.StandardOutput.BaseStream.CopyTo(memory);
            p.WaitForExit();
            Check(p.ExitCode==0,err.Result);
            bytes=memory.ToArray();
        }
        int stride=FilmWidth*FilmHeight*3, frames=bytes.Length/stride, before=0, annotated=0, cleared=0;
        Check(bytes.Length%stride==0 && frames>16,"decoded recording dimensions");
        for(int n=0;n<frames;n++)
        {
            Func<int,int,Color> pixel=(x,y)=>{
                int j=n*stride+3*(FilmWidth*y+x);
                return Color.FromArgb(bytes[j],bytes[j+1],bytes[j+2]);
            };
            var arrow=pixel(ArrowPixel.X,ArrowPixel.Y);
            var patch=pixel(ScenePixel.X,ScenePixel.Y);
            var discarded=pixel(100,185);
            Check(discarded.R<discarded.G+65,"discarded mark survived restart in frame "+n);
            bool red=arrow.R>arrow.B+80 && arrow.R>arrow.G+70;
            bool live=patch.G>patch.R+65 && patch.G>patch.B+65;
            if(!red && !live && annotated==0) before++;
            if(red && live)
            {
                var box=pixel(171,75);
                var pen=pixel(113,60);
                var badge=pixel(289,87);
                var ellipse=pixel(45,47);
                if(box.G>140 && pen.G>140 && badge.G>140 && ellipse.G>140)
                {
                    if(annotated==0)
                    {
                        var png=new ProcessStartInfo(info.FileName,"-v error -y -i \""+movie+"\" -vf \"select=eq(n\\,"+n+")\" -frames:v 1 \""+
                            Path.Combine(output,name+"-ink-frame.png")+"\"") {UseShellExecute=false,CreateNoWindow=true};
                        using(var still=Process.Start(png)){still.WaitForExit();Check(still.ExitCode==0,"frame export");}
                    }
                    annotated++;
                }
            }
            if(!red && live && annotated>0 && pixel(171,75).G<100) cleared++;
        }
        Check(before>=3 && annotated>=3 && cleared>=3,"decoded frame phases: "+before+", "+annotated+", "+cleared+" of "+frames);
        File.WriteAllText(Path.Combine(output,"recording-"+name+".txt"),"PASS "+name+": "+frames+" decoded MP4 frames; "+
            before+" clean before drawing, "+annotated+" with arrow, pen, rectangle, ellipse and number over responsive application, "+
            cleared+" clear after redo. Native Save As, pointer passthrough and drawing hit tests passed.");
    }
}
