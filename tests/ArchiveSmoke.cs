using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

internal static partial class PinSmoke
{
    static void ArchiveSettings(Action<Form> change)
    {
        OnLayoutWindow(f=>f.GetType().Name=="SettingsWindow",settings=>{
            Children(settings).OfType<Button>().Single(b=>b.Text=="保存").PerformClick();
            change(settings);
            Children(settings).OfType<Button>().Single(b=>b.Text=="应用设置").PerformClick();
        });
        Call(app,"Settings");
    }
    static Control Setting(Form settings,string name)
    {
        return Children(settings).Single(c=>c.AccessibleName==name);
    }
    static void SetCheck(Form settings,string name,bool value)
    {
        ((CheckBox)Setting(settings,name)).Checked=value;
    }
    static void CheckLongArchive(string dir)
    {
        var type=app.GetType().Assembly.GetType("LongCapture");
        using(var page=new Bitmap(100,155))
        {
            var random=new Random(17);
            for(int y=0;y<page.Height;y++) for(int x=0;x<page.Width;x++)
                page.SetPixel(x,y,Color.FromArgb(random.Next(256),random.Next(256),random.Next(256)));
            using(var top=page.Clone(new Rectangle(0,0,100,110),page.PixelFormat))
            using(var next=page.Clone(new Rectangle(0,45,100,110),page.PixelFormat))
            using(var stitch=(IDisposable)Activator.CreateInstance(type,new object[]{top}))
            {
                Call(app,"FinishLongResult",stitch,false,false,false);
                Check(!File.Exists(Path.Combine(dir,"图100x110.png")),"cancelled empty scroll archived");
                int delta=(int)type.GetMethod("Append",new[]{typeof(Bitmap)}).Invoke(stitch,new object[]{next});
                Check(delta==45,"scroll fixture overlap");
                string path=Path.Combine(dir,"图100x155.png");
                Check(!File.Exists(path),"intermediate frame archived");
                Check(Call(app,"FinishLongResult",stitch,false,true,false)==null,"close opened editor");
                using(var archived=new Bitmap(path)) Match(page,archived,"scroll close archive");
                using(var horizontal=(Bitmap)Call(app,"FinishLongResult",stitch,true,true,true))
                using(var archived=new Bitmap(Path.Combine(dir,"图155x100.png")))
                {
                    page.RotateFlip(RotateFlipType.Rotate270FlipNone);
                    Match(page,horizontal,"finished horizontal");
                    Match(page,archived,"horizontal archive");
                }
            }
        }
    }
    static void ArchiveChecks(bool relocated)
    {
        const string folder="env/data/自动保存";
        string dir=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,folder);
        using(var source=new Bitmap(340,110))
        using(var font=new Font("Arial",25,FontStyle.Bold))
        {
            using(var g=Graphics.FromImage(source))
            {
                g.Clear(Color.White);
                g.DrawString("FLYPIN 6789",font,Brushes.Black,10,18);
            }
            Action<string> capture=id=>{
                OnLayoutWindow(f=>f.GetType().Name=="Selector",f=>{
                    var a=new Point(80,100);
                    using(var g=Graphics.FromImage((Bitmap)Field(f,"frame"))) g.DrawImageUnscaled(source,a);
                    Drag(f,0x201,1,a,new Point(a.X+source.Width,a.Y+source.Height));
                    if(id=="cancel"){f.DialogResult=DialogResult.Cancel;return;}
                    HitButton(f,"ink-box");
                    var layer=f.Controls.Find("captureInkCanvas",true).Single();
                    Drag(layer,0x201,1,new Point(276,71),new Point(310,91));
                    if(id=="ocr") Key(f,Keys.Shift|Keys.C);
                    else if(id=="quick") Key(f,Keys.Control|Keys.Shift|Keys.S);
                    else HitButton(f,"action"+id);
                });
                Call(app,"CaptureNew");
            };
            bool clipboardAvailable=true;
            Action<Action> copy=action=>{
                try {action();}
                catch(System.Reflection.TargetInvocationException ex)
                {
                    var win=ex.GetBaseException() as System.Runtime.InteropServices.ExternalException;
                    if(win==null || win.ErrorCode!=unchecked((int)0x800401D0)) throw;
                    clipboardAvailable=false;
                }
            };
            Func<int> count=()=>Directory.Exists(dir) ? Directory.GetFiles(dir,"图*.png").Length : 0;
            string first=Path.Combine(dir,"图340x110.png");
            if(!relocated)
            {
                copy(()=>capture("Copy"));Check(!Directory.Exists(dir),"old settings archived by default");
                ArchiveSettings(w=>{
                    SetCheck(w,"自动留存截图",true);
                    SetCheck(w,"清理当前目录的同扩展名旧文件",true);
                    SetCheck(w,"保存后通知，点击定位文件",false);
                    Setting(w,"留档文件名").Text="图%width%x%height%.png";
                    Setting(w,"输出目录（留空使用桌面）").Text="env/data/quick";
                });
                Directory.CreateDirectory(dir);
                foreach(var name in new[]{"old.png","old.jpg","new.png","sub/old.png"})
                {
                    string path=Path.Combine(dir,name);
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    File.WriteAllText(path,"fixture");
                    if(!name.StartsWith("new")) File.SetLastWriteTimeUtc(path,DateTime.UtcNow.AddDays(-9));
                }
                capture("cancel");
                Check(count()==0 && File.Exists(Path.Combine(dir,"old.png")),"cancel performed archive or cleanup");
                copy(()=>capture("Copy"));
                using(var saved=new Bitmap(first))
                {
                    if(clipboardAvailable) using(var copied=Clipboard.GetImage()) using(var png=new Bitmap(copied)) Match(saved,png,"archive vs clipboard");
                    Check(saved.GetPixel(276,80).R>saved.GetPixel(276,80).G+50,"missing mark");
                }
                Check(!File.Exists(Path.Combine(dir,"old.png")) && File.Exists(Path.Combine(dir,"old.jpg")) &&
                    File.Exists(Path.Combine(dir,"sub/old.png")) && File.Exists(Path.Combine(dir,"new.png")),"cleanup scope");
                capture("Pin");var pin=Pins().Single();
                using(var archived=new Bitmap(Path.Combine(dir,"图340x110_1.png")))
                using(var image=Shot(pin)) using(var copied=new Bitmap(first)) {Match(archived,copied,"identical archived inputs"); Match(archived,image,"archive vs rendered pin",2);}
                Menu(pin,"快速保存");pin.Close();
                Check(count()==2,"existing pin archived twice");
                SaveWithPicker(()=>capture("Save"),null);
                Check(count()==3,"cancelling manual save removed archive");
                capture("quick");Check(count()==4,"quick save did not archive");
                capture("Edit");copy(()=>Call(app,"CopyImage"));Check(count()==5,"edit -> copy archived twice");
                ArchiveSettings(w=>SetCheck(w,"进入截图编辑器",false));
                capture("Edit");Check(count()==5,"deselected edit still archived");
                copy(()=>Call(app,"CopyImage"));copy(()=>Call(app,"CopyImage"));Check(count()==6,"deferred copy archive");
                File.WriteAllText(Path.Combine(output,"archive-write.txt"),"PASS: old settings off, cancelled selection, annotated copy-trigger archive and pin, manual save cancellation, quick save, per-capture deduplication, event filtering, and age/extension/nonrecursive cleanup. "+(clipboardAvailable ? "System clipboard pixel readback passed." : "System clipboard locked; copy-trigger backup verified before clipboard failure."));
                return;
            }
            Check(count()==6,"migration lost archives");
            capture("Edit");Check(count()==6,"migration lost trigger filters");
            OnLayoutWindow(f=>f.Text.Contains("图片转文字") && Children(f).OfType<TextBox>().Any(b=>b.Text.Contains("6789")),f=>f.Close());
            Call(app,"Recognize",false);
            Check(count()==7,"OCR result/backup");
            OnLayoutWindow(f=>f.Text=="视觉识别",dialog=>{
                var boxes=Children(dialog).OfType<TextBox>().ToArray();
                boxes.Single(b=>b.Text.StartsWith("http")).Text="http://127.0.0.1:"+File.ReadAllText(Path.Combine(output,"port.txt")).Trim()+"/v1/chat/completions";
                boxes.Single(b=>!b.Multiline && !b.UseSystemPasswordChar && b.Text=="").Text="layout-translation";
                Children(dialog).OfType<Button>().Single(b=>b.Text=="发送截图并识别").PerformClick();
                OnLayoutWindow(f=>f==dialog && boxes.Any(b=>b.Multiline && b.Text=="绿色星空"),f=>f.Close());
            });
            capture("Translate");Check(count()==8,"translation archive");
            using(var sent=new Bitmap(Path.Combine(output,"translation-input.png")))
            using(var saved=new Bitmap(Path.Combine(dir,"图340x110_7.png"))) Match(saved,sent,"translation pixels");
            ArchiveSettings(w=>{
                var policy=Setting(w,"自动保存重名处理");
                policy.GetType().GetProperty("SelectedIndex").SetValue(policy,1,null);
            });
            source.SetPixel(0,0,Color.DarkViolet);
            copy(()=>capture("Copy"));
            using(var saved=new Bitmap(first)) Check(saved.GetPixel(0,0).ToArgb()==Color.DarkViolet.ToArgb() && count()==8,"overwrite");
            CheckLongArchive(dir);
            string obstacle=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"env/data/block");
            File.WriteAllText(obstacle,"test file");
            ArchiveSettings(w=>Setting(w,"自动保存目录").Text="env/data/block/no-folder");
            capture("Pin");
            var remaining=Pins().Single();
            using(var image=Shot(remaining)) Check(image.GetPixel(0,0).ToArgb()==Color.DarkViolet.ToArgb(),"failed archive blocked pin");
            Application.DoEvents();
            Check(((Control)Field(app,"status")).Text.Contains("自动保存失败"),"archive failure invisible");
            remaining.Close();
            File.WriteAllText(Path.Combine(output,"archive-read.txt"),"PASS: moved EXE and sibling env, event filters persisted; OCR dialog contents, local translation request equals archived PNG, overwrite, and pin plus warning after a filesystem error. Two synthetic overlapping frames: no archive on empty cancel or append, complete vertical PNG on close, oriented horizontal PNG on finish, all pixels match.");
        }
    }
}
