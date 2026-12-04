using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;

internal static partial class PinSmoke
{
    static void OutputChecks()
    {
        string dir=Path.Combine(output,"截图成品");
        OnLayoutWindow(f=>f.GetType().Name=="SettingsWindow",settings=>{
            Children(settings).OfType<Button>().Single(b=>b.Text=="保存").PerformClick();
            var boxes=Children(settings).OfType<TextBox>().ToArray();
            boxes.Single(b=>b.Text=="").Text=dir;
            boxes.Single(b=>b.AccessibleName=="文件名模板").Text="选区_%width%x%height%.png";
            var notify=Children(settings).Single(c=>c.AccessibleName=="保存后通知，点击定位文件");
            notify.GetType().GetProperty("Checked").SetValue(notify,false,null);
            Children(settings).OfType<Button>().Single(b=>b.Text=="应用设置").PerformClick();
        });
        Call(app,"Settings");
        var work=Screen.PrimaryScreen.WorkingArea;
        using(var target=new Form {Bounds=new Rectangle(work.Right-310,work.Top+90,240,160),TopMost=true,ShowInTaskbar=false,
            FormBorderStyle=FormBorderStyle.None,StartPosition=FormStartPosition.Manual,BackColor=Color.LightGoldenrodYellow})
        {
            target.Paint+=(s,e)=>{
                e.Graphics.FillRectangle(Brushes.DarkBlue,36,30,64,50);
                e.Graphics.FillRectangle(Brushes.DarkGreen,122,57,31,30);
            };
            target.Show();target.Refresh();
            Action<string> capture=command=>{
                OnLayoutWindow(f=>f.GetType().Name=="Selector",f=>{
                    var origin=f.PointToClient(target.PointToScreen(new Point(15,14)));
                    Drag(f,0x201,1,origin,new Point(origin.X+185,origin.Y+106));
                    HitButton(f,"ink-box");
                    var layer=f.Controls.Find("captureInkCanvas",true).Single();
                    Drag(layer,0x201,1,new Point(96,14),new Point(158,88));
                    if(command=="menu") RunOverflow(f,"actionQuickSave");
                    else if(command=="quick") Key(f,Keys.Control|Keys.Shift|Keys.S);
                    else if(command=="edit") HitButton(f,"actionEdit");
                    else if(command=="pin") HitButton(f,"actionPin");
                    else
                    {
                        File.WriteAllText(Path.Combine(output,"print-intent.txt"),System.Diagnostics.Process.GetCurrentProcess().Id.ToString());
                        Key(f,Keys.Control|Keys.P);
                    }
                });
                Call(app,"CaptureNew");
            };
            capture("menu"); capture("quick");
            string first=Path.Combine(dir,"选区_185x106.png");
            using(var a=new Bitmap(first))
            using(var b=new Bitmap(Path.Combine(dir,"选区_185x106_1.png")))
            {
                Check(a.Size==new Size(185,106) && a.GetPixel(28,24).ToArgb()==Color.DarkBlue.ToArgb() &&
                    a.GetPixel(118,59).ToArgb()==Color.DarkGreen.ToArgb() &&
                    a.GetPixel(96,29).R>a.GetPixel(96,29).G+60,"quick-save selection and mark");
                Match(a,b,"quick-save duplicate");
                capture("edit"); Key(app,Keys.Control|Keys.Shift|Keys.S);
                using(var c=new Bitmap(Path.Combine(dir,"选区_185x106_2.png"))) Match(a,c,"workbench quick-save");
                capture("pin");
                var pin=Pins().Single();
                Menu(pin,"快速保存");pin.Close();
                using(var c=new Bitmap(Path.Combine(dir,"选区_185x106_3.png"))) Match(a,c,"pin quick-save");
            }
            SaveWithPicker(()=>capture("print"),"系统打印.pdf",550,true);
            OnLayoutWindow(f=>f.GetType().Name=="SettingsWindow",settings=>{
                Children(settings).OfType<Button>().Single(b=>b.Text=="保存").PerformClick();
                Children(settings).OfType<TextBox>().Single(b=>b.Text.StartsWith("选区_")).Text="替换_%width%.tif";
                var policy=Children(settings).Single(c=>c.AccessibleName=="快速保存重名处理");
                policy.GetType().GetProperty("SelectedIndex").SetValue(policy,1,null);
                Children(settings).OfType<Button>().Single(b=>b.Text=="应用设置").PerformClick();
            });
            Call(app,"Settings");
            capture("quick");
            target.BackColor=Color.CadetBlue;target.Refresh();
            capture("menu");
            using(var changed=new Bitmap(Path.Combine(dir,"替换_185.tif")))
                Check(changed.RawFormat.Guid==ImageFormat.Tiff.Guid && changed.GetPixel(5,5).ToArgb()==Color.CadetBlue.ToArgb(),"overwrite TIFF");
            Check(Directory.GetFiles(dir,"替换*").Length==1 && Directory.GetFiles(dir,"*.tmp").Length==0,"overwrite left extra files");
        }
        var prefs=Field(app,"prefs");
        var copy=Call(prefs,"Copy");
        var type=copy.GetType();
        type.GetField("QuickFolder").SetValue(copy,"env/data/并发成品");
        type.GetField("QuickName").SetValue(copy,"相同.png");
        type.GetField("QuickOverwrite").SetValue(copy,false);
        var save=type.Assembly.GetType("ImageOutput").GetMethod("QuickSave",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static);
        var tasks=Enumerable.Range(0,8).Select(n=>System.Threading.Tasks.Task.Run(()=>{
            using(var image=new Bitmap(10,10))
            {
                image.SetPixel(3,3,Color.FromArgb(255,n*27,56,98));
                return (string)save.Invoke(null,new object[]{image,copy});
            }
        })).ToArray();
        System.Threading.Tasks.Task.WaitAll(tasks);
        Check(tasks.Select(t=>t.Result).Distinct().Count()==8,"concurrent suffixes collided");
        for(int i=0;i<tasks.Length;i++)
        {
            string file=tasks[i].Result;
            Check(Path.GetDirectoryName(file)==Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"env","data","并发成品"),"relative output path");
            using(var png=new Bitmap(file)) Check(png.GetPixel(3,3).R==i*27,"concurrent PNG incomplete");
        }
        File.WriteAllText(Path.Combine(output,"output.txt"),"PASS: saved via overflow, shortcut, workbench and pin; 185 x 106 annotated pixels match; duplicate suffixes, replacement TIFF, eight concurrent PNGs in an EXE-relative directory and native print dialog completed.");
    }
}
