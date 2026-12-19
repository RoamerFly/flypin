using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static partial class PinSmoke
{
    static void SetHistoryLimits(int images,int ranges)
    {
        OnLayoutWindow(f=>f.GetType().Name=="SettingsWindow",f=>{
            Children(f).OfType<Button>().Single(b=>b.Text=="截图").PerformClick();
            var nums=Children(f).OfType<NumericUpDown>().ToArray();
            nums.Single(n=>n.AccessibleName.StartsWith("历史截图")).Value=images;
            nums.Single(n=>n.AccessibleName.StartsWith("历史选区")).Value=ranges;
            Children(f).OfType<Button>().Single(b=>b.Text=="应用设置").PerformClick();
        });
        Call(app,"Settings");
    }
    static void HistoryCapture(Rectangle r,bool save)
    {
        OnLayoutWindow(f=>f.GetType().Name=="Selector",f=>{
            using(var g=Graphics.FromImage((Bitmap)Field(f,"frame")))
            {
                g.FillRectangle(Brushes.DarkSlateBlue,r);
                g.FillRectangle(Brushes.Salmon,r.X+20,r.Y+20,55,44);
            }
            Drag(f,0x201,1,r.Location,new Point(r.Right,r.Bottom));
            HitButton(f,"ink-box");
            Drag(f.Controls.Find("captureInkCanvas",true).Single(),0x201,1,new Point(25,18),new Point(93,68));
            HitButton(f,save ? "actionSave" : "actionEdit");
        });
        if(save) SaveWithPicker(()=>Call(app,"CaptureNew"),"history-source.png",100,false,"FlyPin-");
        else Call(app,"CaptureNew");
    }
    static void HistoryManager(Action<Form> inspect)
    {
        OnLayoutWindow(f=>f.GetType().Name=="HistoryWindow",inspect);
        Tray("截图历史…");
    }
    static void HistoryPump(Func<bool> ready)
    {
        var watch=Stopwatch.StartNew();
        while(!ready() && watch.ElapsedMilliseconds<6000){Application.DoEvents();System.Threading.Thread.Sleep(10);}
        Check(ready(),"history UI did not finish");
    }
    static void HistoryExport(Form window,string dir)
    {
        int pid=Process.GetCurrentProcess().Id;
        var picker=Task.Run(()=>{
            var watch=Stopwatch.StartNew();
            while(watch.ElapsedMilliseconds<5000)
            {
                IntPtr target=IntPtr.Zero;
                EnumWindows((h,p)=>{
                    int owner;GetWindowThreadProcessId(h,out owner);
                    if(owner!=pid || WindowClass(h)!="#32770") return true;
                    EnumChildWindows(h,(c,z)=>{
                        if(WindowClass(c)=="SysTreeView32") target=h;
                        return target==IntPtr.Zero;
                    },IntPtr.Zero);
                    return target==IntPtr.Zero;
                },IntPtr.Zero);
                if(target!=IntPtr.Zero)
                {
                    SetText(target,0x467,(IntPtr)1,dir);
                    System.Threading.Thread.Sleep(150);
                    PostMessage(target,0x111,(IntPtr)1,IntPtr.Zero);
                    return;
                }
                System.Threading.Thread.Sleep(40);
            }
            throw new Exception("folder browser missing");
        });
        HitButton(window,"export");picker.GetAwaiter().GetResult();
        HistoryPump(()=>!(bool)Field(window,"exporting"));
    }
    static void HistoryChecks(bool relocated)
    {
        string data=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"env/data");
        string regions=Path.Combine(data,"capture-regions.txt"),dir=Path.Combine(data,"history");
        var a=new Rectangle(91,120,168,99);
        var b=new Rectangle(305,140,210,112);
        var c=new Rectangle(440,290,150,95);
        if(!relocated)
        {
            var prefs=Field(app,"prefs");
            Check((int)Field(prefs,"HistoryLimit")==100 && (int)Field(prefs,"RegionHistoryLimit")==100,"default capacity");
            HistoryCapture(a,true);HistoryCapture(b,false);
            HistoryManager(w=>{
                var list=(ListBox)w.Controls.Find("records",true).Single();
                var search=(TextBox)w.Controls.Find("search",true).Single();
                var preview=(PictureBox)w.Controls.Find("preview",true).Single();
                search.Text="2026-11-20 09:12";
                Check(list.Items.Count==1 && preview.Image.Size==new Size(640,280),"legacy date/time search and preview");
                OnLayoutWindow(f=>f.Text=="重命名截图",f=>{
                    Children(f).OfType<TextBox>().Single().Text="季度发货表";
                    Children(f).OfType<Button>().Single(x=>x.Text=="确定").PerformClick();
                });
                HitButton(w,"rename");search.Text="发货表";Check(list.Items.Count==1,"rename search");
                search.Text="does-not-exist";Check(list.Items.Count==0 && preview.Image==null,"empty filter");
                search.Clear();Check(list.Items.Count==3,"history count");
                list.ClearSelected();list.SetSelected(2,true);
                HistoryPump(()=>((System.Collections.IDictionary)Field(w,"thumbs")).Keys.Cast<string>().Any(k=>k.Contains("季度发货表")));
                preview.Image.Save(Path.Combine(output,"legacy-preview.png"));
                WindowImage(w,"history-window.png");
                list.Focus();Key(w,Keys.Control|Keys.A);
                Check(list.SelectedItems.Count==3,"select filtered records");
                SaveWithPicker(()=>HitButton(w,"exportPdf"),"history-pages.pdf",100,false,"截图历史");
                HistoryPump(()=>!(bool)Field(w,"exporting") && w.Controls.Find("detail",true).Single().Text.Contains("3 页"));
                string dest=Directory.CreateDirectory(Path.Combine(output,"批量导出")).FullName;
                HistoryExport(w,dest);HistoryExport(w,dest);
                Check(Directory.GetFiles(dest,"*.png").Length==6 && Directory.GetFiles(dest,"*_1.png").Length==3,"batch export collisions");
                using(var old=new Bitmap(Directory.GetFiles(dest,"*发货表.png").Single()))
                using(var expected=new Bitmap(Path.Combine(output,"legacy-preview.png"))) Match(expected,old,"0.19 rendered preview vs export");
                list.ClearSelected();list.SetSelected(1,true); // the first direct Save capture
                using(var expected=new Bitmap(Path.Combine(output,"history-source.png")))
                using(var rendered=new Bitmap(preview.Image)) Match(expected,rendered,"editable history vs direct save pixels");
                HitButton(w,"open");
            });
            var model=Field(app,"review");
            Check(((System.Collections.IList)Field(Field(model,"Info"),"Marks")).Count==1,"direct save history lost editable rectangle");
            SetHistoryLimits(0,2);
            HistoryCapture(c,false);
            Check(Directory.GetFiles(dir,"*.flypin").Length==3 && File.ReadAllLines(regions).Length==2,"independent retention");
            var save=app.GetType().GetMethod("SaveLongPdf",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static);
            foreach(bool horizontal in new[]{false,true})
            using(var longImage=new Bitmap(horizontal ? 3400 : 160,horizontal ? 160 : 3400))
            {
                using(var graphics=Graphics.FromImage(longImage))
                    for(int i=0;i<3;i++)
                        graphics.FillRectangle(new[]{Brushes.Maroon,Brushes.Green,Brushes.Navy}[i],
                            horizontal ? new Rectangle(i*1600,0,1600,160) : new Rectangle(0,i*1600,160,1600));
                string name=horizontal ? "long-horizontal.pdf" : "long-vertical.pdf";
                save.Invoke(null,new object[]{Path.Combine(output,name),longImage,horizontal});
            }
            File.WriteAllText(Path.Combine(output,"history-write.txt"),"PASS: original 0.19 fixture preview/rename/date and name searches; annotated direct-save history restored as editable; two native batch exports produced six PNGs; independent image and region retention.");
            return;
        }
        OnLayoutWindow(f=>f.GetType().Name=="Selector",f=>{
            using(var g=Graphics.FromImage((Bitmap)Field(f,"frame"))) g.FillRectangle(Brushes.Turquoise,b);
            Key(f,Keys.R);
            var selected=(Rectangle)Field(f,"selected");
            Check(selected==c,"latest moved-install region: expected "+c+", got "+selected+
                ", virtual desktop "+SystemInformation.VirtualScreen);
            Key(f,Keys.R);Check((Rectangle)Field(f,"selected")==b,"older region");
            Key(f,Keys.Shift|Keys.R);Check((Rectangle)Field(f,"selected")==c,"reverse region");
            Key(f,Keys.R);HitButton(f,"actionSave");
        });
        SaveWithPicker(()=>Call(app,"CaptureNew"),"recalled.png",100,false,"FlyPin-");
        using(var png=new Bitmap(Path.Combine(output,"recalled.png")))
            Check(png.Size==b.Size && png.GetPixel(20,20).ToArgb()==Color.Turquoise.ToArgb(),"restored region captured current pixels");
        SetHistoryLimits(3,0);
        var before=File.ReadAllText(regions);
        OnLayoutWindow(f=>f.GetType().Name=="Selector",f=>{
            Key(f,Keys.R);Check(((Rectangle)Field(f,"selected")).IsEmpty,"disabled regions still readable");f.DialogResult=DialogResult.Cancel;
        });
        Call(app,"CaptureNew");HistoryCapture(a,false);
        Check(File.ReadAllText(regions)==before && Directory.GetFiles(dir,"*.flypin").Length==3,"disabled regions written or image cap failed");
        File.WriteAllText(Path.Combine(dir,"damaged.flypin"),"broken fixture");
        HistoryManager(w=>{
            var list=(ListBox)w.Controls.Find("records",true).Single();
            var search=(TextBox)w.Controls.Find("search",true).Single();
            search.Text="damaged";
            Check(list.Items.Count==1 && !w.Controls.Find("open",true).Single().Enabled,"broken entry handling");
            foreach(string choice in new[]{"否","是"})
            {
                OnLayoutWindow(f=>f.Text=="删除截图历史",f=>Children(f).OfType<Button>().Single(x=>x.Text==choice).PerformClick());
                HitButton(w,"delete");
                Check(list.Items.Count==(choice=="否" ? 1 : 0),"delete selection or cancel");
            }
            w.Close();
        });
        OnLayoutWindow(f=>f.Text=="清除本地记录",f=>{
            Children(f).OfType<CheckBox>().Single(k=>k.Text=="截图范围历史").Checked=true;
            HitButton(f,"clear");
        });
        Call(app,"ClearHistory");
        Check(!File.Exists(regions) && Directory.GetFiles(dir,"*.flypin").Length==3,"selective range clear removed images");
        File.WriteAllText(Path.Combine(output,"history-read.txt"),"PASS: relocated installation, R/R/Shift+R, exact current-frame capture bounds, capacity and disabled ranges, corrupted entry isolation, delete cancel/confirm and independent range clearing.");
    }
}
