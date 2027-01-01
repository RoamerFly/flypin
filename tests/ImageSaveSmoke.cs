using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static class ImageSaveSmoke
{
    static Assembly app;
    static string output;
    static BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
    static object Field(object obj,string name){return obj.GetType().GetField(name,flags).GetValue(obj);}
    static Form Window(Bitmap image){
        File.AppendAllText(Path.Combine(output,"progress.txt"),"Construct window\n");
        var window=(Form)Activator.CreateInstance(app.GetType("ImageSaveWindow"),flags,null,new object[]{image,"",""},null);
        File.AppendAllText(Path.Combine(output,"progress.txt"),"Constructed\n");return window;
    }
    static void Check(bool ok,string name){if(!ok)throw new Exception(name);}
    static void Save(Form window)
    {
        var task=(Task)window.GetType().GetMethod("SaveNow",flags).Invoke(window,null);
        var clock=System.Diagnostics.Stopwatch.StartNew();
        while(!task.IsCompleted && clock.ElapsedMilliseconds<15000){Application.DoEvents();Thread.Sleep(10);}
        task.GetAwaiter().GetResult();
    }
    static void Capture(Form window,string name)
    {
        File.AppendAllText(Path.Combine(output,"progress.txt"),"Show window\n");
        window.Show();Application.DoEvents();Thread.Sleep(150);Application.DoEvents();
        File.AppendAllText(Path.Combine(output,"progress.txt"),"Draw window\n");
        using(var image=new Bitmap(window.Width,window.Height)){window.DrawToBitmap(image,new Rectangle(Point.Empty,window.Size));image.Save(Path.Combine(output,name));}
    }
    [STAThread]
    static int Main(string[] args)
    {
        try { return Run(args); }
        catch(Exception ex) {
            string message="";
            for(var current=ex;current!=null;current=current.InnerException)
                message+=current.GetType().FullName+": "+current.Message+Environment.NewLine+current.StackTrace+Environment.NewLine;
            Console.Error.WriteLine(message);
            File.WriteAllText(Path.Combine(Path.GetFullPath(args[0]),"error.txt"),message);
            return 1;
        }
    }
    static int Run(string[] args)
    {
        bool headless=args.Length==2 && args[1]=="--no-show";
        Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
        output=Path.GetFullPath(args[0]);Directory.CreateDirectory(output);
        app=Assembly.LoadFrom(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"FlyPin.exe"));
        using(var original=new Bitmap(480,320))
        {
            using(var g=Graphics.FromImage(original)){
                g.Clear(Color.Transparent);g.FillRectangle(Brushes.Teal,30,30,420,260);
                g.DrawString("FlyPin / export preview",new Font("Segoe UI",18),Brushes.White,50,90);
            }
            using(var window=Window(original)){
                ((TextBox)Field(window,"folder")).Text=Path.Combine(output,"记住目录");
                if(!headless)Capture(window,"save-window.png");
                ((NumericUpDown)Field(window,"width")).Value=240;
                Check(((NumericUpDown)Field(window,"height")).Value==160,"Aspect ratio lock");
                ((TextBox)Field(window,"filename")).Text="尺寸检查_%literal%";
                Save(window);
                Check(window.DialogResult==DialogResult.OK,"Save dialog result");
            }
            string png=Path.Combine(output,"记住目录","尺寸检查_%literal%.png");
            using(var saved=new Bitmap(png)){
                Check(saved.Size==new Size(240,160),"Decoded PNG dimensions");
                Check(saved.GetPixel(0,0).A==0,"PNG alpha preserved");
                Check(saved.GetPixel(50,30).G>50,"Image pixels preserved");
            }
            using(var window=Window(original)){
                Check(((TextBox)Field(window,"folder")).Text==Path.GetDirectoryName(png),"Remember last folder");
                var format=Field(window,"format");format.GetType().GetProperty("SelectedIndex").SetValue(format,1,null);
                ((TextBox)Field(window,"filename")).Text="JPEG检查";
                var units=Field(window,"units");units.GetType().GetProperty("SelectedIndex").SetValue(units,1,null);
                ((NumericUpDown)Field(window,"width")).Value=25;
                Check(((NumericUpDown)Field(window,"height")).Value==25,"Percent aspect lock");
                Save(window);
            }
            using(var jpg=new Bitmap(Path.Combine(output,"记住目录","JPEG检查.jpg"))){
                Check(jpg.Size==new Size(120,80),"JPEG percentage output");
                Check(jpg.GetPixel(0,0).R>240,"JPEG transparency flattened white");
            }
            using(var window=Window(original)){
                var transform=window.GetType().GetMethod("Transform",flags);
                transform.Invoke(window,new object[]{RotateFlipType.Rotate90FlipNone});
                Check(((NumericUpDown)Field(window,"width")).Value==320,"Rotation updates dimensions");
                Check(((NumericUpDown)Field(window,"height")).Value==480,"Rotation updates height");
                window.GetType().GetMethod("ReplaceImage",flags).Invoke(window,new object[]{original.Clone(new Rectangle(30,30,100,70),System.Drawing.Imaging.PixelFormat.Format32bppArgb)});
                Check(((NumericUpDown)Field(window,"width")).Value==100,"Crop updates dimensions");
                ((TextBox)Field(window,"filename")).Text="../invalid";Save(window);
                Check(window.DialogResult!=DialogResult.OK,"Reject traversal filename");
                Check(((Label)Field(window,"error")).Text.Length>0,"Visible invalid filename error");
                var theme=app.GetType("FlyPinTheme");
                app.GetType("Aurora").GetMethod("ApplyTheme",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,new object[]{Enum.Parse(theme,"Dark"),window});
                window.ClientSize=new Size(920,650);if(!headless)Capture(window,"save-window-small-dark.png");
            }
            var profile=Path.Combine(output,"env","data","image-save.xml");
            var previous=File.ReadAllBytes(profile);
            using(var window=Window(original))
            using(var held=File.Open(profile+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None)){
                ((TextBox)Field(window,"folder")).Text=Path.Combine(output,"历史被占用");
                ((TextBox)Field(window,"filename")).Text="独立导出";
                Save(window);
                Check(window.DialogResult==DialogResult.OK && (bool)Field(window,"historyFailed"),"Image success and separate history warning");
                var path=(string)Field(window,"SavedPath");
                using(var saved=new Bitmap(path))Check(saved.Size==original.Size,"Decode image despite locked profile");
            }
            Check(previous.SequenceEqual(File.ReadAllBytes(profile)),"Locked history changed");
            Check(original.Size==new Size(480,320) && original.GetPixel(0,0).A==0,"Original bitmap unchanged");
        }
        Check(!Directory.GetFiles(output,"*.tmp",SearchOption.AllDirectories).Any(),"No temporary files remain");
        var hookError=app.GetType("CapturePrivacy").GetField("LastHookError",BindingFlags.Static|BindingFlags.NonPublic).GetValue(null);
        Check(hookError==null,"Native callback error: "+hookError);
        File.WriteAllText(Path.Combine(output,"result.txt"),(headless?"PASS hidden controls":"PASS rendered dialog")+"; locked history preserves export; PNG dimensions, alpha and pixels; JPEG encoding/white background; percent and aspect lock; rotation/crop dimensions; literal filenames; invalid-name error; remembered folder; original unchanged; no temporary files.");
        return 0;
    }
}
