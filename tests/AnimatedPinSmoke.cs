using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

internal static partial class PinSmoke
{
    const string TwoFrames="R0lGODlhCAAIAIAAAP8AAAAA/yH/C05FVFNDQVBFMi4wAwEAAAAh+QQEIwAAACwAAAAACAAIAAACMQRBEARBEARBEARBEARBEARBEARBEARBEARBEARBEARBEARBEARBEARBEARBEAUAIfkEBCMAAAAsAAAAAAgACAAAAjEMwzAMwzAMwzAMwzAMwzAMwzAMwzAMwzAMwzAMwzAMwzAMwzAMwzAMwzAMwzAFADs=";

    static Color FrameColor(Form pin)
    {
        using(var frame=Shot(pin)) return frame.GetPixel(frame.Width/2,frame.Height/2);
    }

    static void AnimatedPinChecks(bool restored)
    {
        string gif=Path.Combine(output,"动图 测试.gif");
        if(restored)
        {
            var pin=Pins().Single();
            Check((bool)Field(pin,"animationPaused") && FrameColor(pin).ToArgb()==Color.Blue.ToArgb(),"restored paused GIF frame");
            Menu(pin,"播放动图");
            HistoryPump(()=>FrameColor(pin).ToArgb()==Color.Red.ToArgb());
            Menu(pin,"转为图片贴图");
            Check(Field(pin,"animation")==null && FrameColor(pin).ToArgb()==Color.Red.ToArgb(),"freeze lost current frame");
            WaitAnimation(450);
            Check(FrameColor(pin).ToArgb()==Color.Red.ToArgb(),"frozen frame played again");
            File.WriteAllText(Path.Combine(output,"animation.txt"),"PASS: animated file via file-drop, frame timing and pause, source file removed while playing, relocated restore of paused blue frame, resume and freeze.");
            return;
        }
        File.WriteAllBytes(gif,Convert.FromBase64String(TwoFrames));
        var data=new DataObject(DataFormats.FileDrop,new[]{gif});
        var animated=(Form)Call(app,"PinData",data);
        Check(FrameColor(animated).ToArgb()==Color.Red.ToArgb(),"GIF initial red frame");
        File.Delete(gif);
        HistoryPump(()=>FrameColor(animated).ToArgb()==Color.Blue.ToArgb());
        Menu(animated,"暂停动图");
        WaitAnimation(480);
        Check(FrameColor(animated).ToArgb()==Color.Blue.ToArgb(),"GIF timer advanced paused frame");
        Call(app,"SavePins");

        var type=app.GetType().Assembly.GetType("ExplorerIntegration");
        var apply=type.GetMethod("Apply",BindingFlags.Static|BindingFlags.NonPublic,null,
            new[]{typeof(RegistryKey),typeof(string),typeof(bool)},null);
        string scope="Software\\FlyPin.Test."+Guid.NewGuid().ToString("N");
        string executable=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"FlyPin.exe");
        try
        {
            using(var key=Registry.CurrentUser.CreateSubKey(scope))
            {
                apply.Invoke(null,new object[]{key,executable,true});
                string path=@"Software\Classes\SystemFileAssociations\.gif\shell\FlyPin.PinImage";
                using(var command=key.OpenSubKey(path+@"\command"))
                    Check((string)command.GetValue("")=="\""+executable+"\" --pin-file \"%1\"","Explorer command quoting");
                apply.Invoke(null,new object[]{key,executable,false});
                using(var verb=key.OpenSubKey(path)) Check(verb==null,"Explorer verb not disabled");
            }
        }
        finally {Registry.CurrentUser.DeleteSubKeyTree(scope,false);}
        File.WriteAllText(Path.Combine(output,"explorer-registration.txt"),"PASS: per-user file association verb installed and removed in isolated registry scope, using quoted EXE and file arguments.");
        PickerChecks();
    }

    static void PickerChecks()
    {
        string png=Path.Combine(output,"静态 样本.png"), gif=Path.Combine(output,"动态 样本.gif");
        using(var image=new Bitmap(40,30))
        {
            using(var graphics=Graphics.FromImage(image)) graphics.Clear(Color.Gold);
            image.Save(png,System.Drawing.Imaging.ImageFormat.Png);
        }
        File.WriteAllBytes(gif,Convert.FromBase64String(TwoFrames));
        var existing=Pins();
        app.Hide();
        var menu=(ContextMenuStrip)app.GetType().GetProperty("TrayMenu",Members).GetValue(app,null);
        Call(app,"FillMenu",menu);
        var pickerAction=Find(menu.Items,"打开图片为贴图…");
        Check(pickerAction!=null && pickerAction.Enabled,"hidden workbench lost the tray file picker");
        Call(app,"PinImageFiles",(object)new[]{png,gif});
        var opened=Pins().Except(existing).ToArray();
        Check(!app.Visible && opened.Length==2,"tray picker did not open both files with workbench hidden");
        Check(opened[0].Location!=opened[1].Location,"batch pins overlapped at their origin");
        var still=opened.Single(pin=>Field(pin,"animation")==null);
        Check(FrameColor(still).ToArgb()==Color.Gold.ToArgb(),"PNG pixel from multi-file picker");
        foreach(var pin in opened) pin.Close();
        File.WriteAllText(Path.Combine(output,"image-picker.txt"),"PASS: hidden workbench exposes the file picker tray action; batch import of GIF and PNG with spaces produced separate offset pins and exact PNG pixels.");
    }

    static void WaitAnimation(int milliseconds)
    {
        var elapsed=System.Diagnostics.Stopwatch.StartNew();
        while(elapsed.ElapsedMilliseconds<milliseconds)
        {
            Application.DoEvents();
            System.Threading.Thread.Sleep(15);
        }
    }
}
