#if CLASSIC_NATIVE
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Automation;
using Avalonia.VisualTree;
using FlyPin.Core;
using SkiaSharp;
using Evidence=FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

// Only the desktop checks import this alias. Never fall back to HKCU.
internal static class RegistrationFixture
{
    internal static RegistryKey? Hive;
    internal static string? Executable;
    [SupportedOSPlatform("windows")]
    internal static RegistryKey CurrentUser => Hive ?? throw new IOException("Isolated registry unavailable");
    [DllImport("advapi32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
    private static extern int RegLoadAppKeyW(string path,out SafeRegistryHandle key,int access,int options,int reserved);

    [SupportedOSPlatform("windows")]
    internal static RegistryKey Create()
    {
        string path=Path.Combine(Evidence.Root,Guid.NewGuid().ToString("N")+".hiv");
        if (Hive!=null || File.Exists(path)) throw new IOException("Expected unused isolated hive");
        // REG_PROCESS_APPKEY prevents other processes opening this test registry.
        int status=RegLoadAppKeyW(path,out var handle,0x2001f,1,0);
        if (status!=0 || handle.IsInvalid) throw new IOException("Private registry error "+status);
        return Hive=RegistryKey.FromHandle(handle);
    }
}

public partial class SaveWindow
{
    internal async Task CheckWindowsRegistration(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        if (!OperatingSystem.IsWindows() || app.MainWindow!=this || !workbench || IsVisible || canReactivate ||
            registered.Count!=0 || bindings.Count!=0 || tray!=null || source!=null || pins.Count!=0 ||
            Portable.Data!=Path.Combine(Evidence.Root,"env","data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Requires a detached Windows workbench and empty profile");
        using var hive=RegistrationFixture.Create();
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(23));
        var token=deadline.Token;
        Task Until(Func<bool> ready,string reason)=>InkUndoCase.Until(ready,reason,token);
        string route=Environment.GetEnvironmentVariable("FLYPIN_WINDOWS_REGISTRATION") ?? "";
        const string startup=@"Software\Microsoft\Windows\CurrentVersion\Run";
        const string login="登录 Windows 后启动", menu="在资源管理器右键菜单中显示 FlyPin";
        string Stub(string folder)
        {
            string path=Path.Combine(Directory.CreateDirectory(Path.Combine(Evidence.Root,folder)).FullName,"FlyPin.exe");
            // Never execute this placeholder, only exercise the path passed to the shell.
            File.WriteAllText(path,"FlyPin isolated path");
            return RegistrationFixture.Executable=path;
        }
        string exe=Stub("测 试目录");
        string? Launch()
        {
            using var key=hive.OpenSubKey(startup);
            return key?.GetValue("FlyPin") as string;
        }
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        async Task<ClassicPreferences> Open()
        {
            ShowPreferences();
            await Until(()=>editTrayShortcut!=null && app.Windows.OfType<ClassicPreferences>().Any(v=>v.IsVisible),"open registration");
            return app.Windows.OfType<ClassicPreferences>().Single(v=>v.IsVisible);
        }
        async Task End(ClassicPreferences page,bool apply)
        {
            Click(apply ? page.ApplyButton : page.DismissButton);
            try { await Until(()=>!page.IsVisible && CaptureDialog==null && editTrayShortcut==null,"close preferences"); }
            catch (Exception e) { throw new IOException("settings: "+page.Feedback.Text,e); }
        }
        static ToggleButton SwitchOn(ClassicPreferences page,string name) =>
            page.Rows.GetVisualDescendants().OfType<ToggleButton>().Single(t=>AutomationProperties.GetName(t)==name);
        static void Flip(ClassicPreferences page,string name)
        {
            var field=SwitchOn(page,name);
            if (!field.IsEnabled) throw new IOException(name+" disabled "+AutomationProperties.GetHelpText(field));
            field.IsChecked=field.IsChecked!=true;
            Click(field);
        }
        async Task Apply(string name)
        {
            var p=await Open();
            Flip(p,name);
            await End(p,true);
        }
        try
        {
            if (route=="startup")
            {
                var page=await Open();
                Flip(page,login);
                Evidence.Check(Launch()==null,"F10-20 draft has no effect on private Windows registry");
                await End(page,false);
                Evidence.Check(Launch()==null,"F10-20 cancel leaves Run value absent");
                await Apply(login);
                Evidence.Check(Launch()=="\""+exe+"\"" && LoginStartup.Read()==(true,null),"F10-20 apply writes quoted Chinese spaced path");
                await Apply(login);
                Evidence.Check(Launch()==null && LoginStartup.Read()==(false,null),"F10-20 explicit removal persisted");
            }
            else if (route=="legacy")
            {
                using var run=hive.CreateSubKey(startup);
                run.SetValue("FlyPin","\""+exe+"\" --tray");
                var page=await Open();
                Evidence.Check(SwitchOn(page,login).IsChecked==true && SwitchOn(page,login).IsEnabled &&
                    LoginStartup.IsTrayLaunch(["--tray"]) && !LoginStartup.IsTrayLaunch(["--tray","--capture"]) &&
                    !LoginStartup.IsTrayLaunch(["--unknown"]),"F10-20 1.0.1 exact path and switch accepted, wrong arguments rejected");
                Flip(page,login);
                await End(page,true);
                Evidence.Check(Launch()==null,"F10-20 older entry can be revoked in settings after in-place upgrade");
            }
            else if (route=="move")
            {
                using var run=hive.CreateSubKey(startup);
                string command="\""+exe+"\"";
                run.SetValue("FlyPin",command);
                string next=Stub("迁移 后");
                File.Delete(exe);
                var page=await Open();
                Evidence.Check(!SwitchOn(page,login).IsEnabled && Launch()==command,"F10-20 missing old launcher protected on move");
                run.SetValue("FlyPin","\""+next+"\" --another-app");
                void Recheck()=>Click(page.Rows.GetVisualDescendants().OfType<Button>().Single(t=>Equals(t.Content,"重新检查")));
                Recheck();
                bool refused=false;
                try { LoginStartup.Set(false); } catch (IOException) { refused=true; }
                Evidence.Check(refused && !SwitchOn(page,login).IsEnabled && Launch()=="\""+next+"\" --another-app",
                    "F10-20 same-name foreign command neither rewritten nor deleted");
                run.DeleteValue("FlyPin");
                Recheck();
                Evidence.Check(SwitchOn(page,login).IsEnabled && SwitchOn(page,login).IsChecked==false && Launch()==null,
                    "F10-20 recheck after external resolution is read only");
                Flip(page,login);
                await End(page,true);
                Evidence.Check(Launch()=="\""+next+"\"","F10-20 moved path applied explicitly");
            }
            else if (route=="verbs")
            {
                string[] formats=[".jpg",".jpeg",".bmp",".png",".gif",".tif",".tiff",".ico"];
                string Verb(string ext)=>@"Software\Classes\SystemFileAssociations\"+ext+@"\shell\FlyPin.PinImage";
                bool Present(string ext)
                {
                    if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
                    using var v=hive.OpenSubKey(Verb(ext));
                    return v!=null;
                }
                foreach(string ext in formats)
                {
                    using var entry=hive.CreateSubKey(Verb(ext));
                    entry.SetValue("","用 FlyPin 置顶图片");
                    entry.SetValue("Icon","\""+exe+"\",0");
                    entry.SetValue("MultiSelectModel","Single");
                    using var command=entry.CreateSubKey("command");
                    command.SetValue("",FileAction.Windows(exe,true));
                }
                var page=await Open();
                Evidence.Check(SwitchOn(page,menu).IsChecked==true && SwitchOn(page,menu).IsEnabled,
                    "F10-21 original 1.0.1 eight image verbs recognized after in-place upgrade");
                await End(page,false);
                FileManagerIntegration.Set(true);
                using(var duplicate=hive.OpenSubKey(FileAction.WindowsKey))
                    Evidence.Check(duplicate==null,"F10-21 no duplicate general verb when original registration is enabled");
                using(var last=hive.OpenSubKey(Verb(".ico")+@"\command",true)!)
                {
                    last.SetValue("",FileAction.Windows(exe,true)+" --foreign");
                    bool refused=false;
                    try { FileManagerIntegration.Set(false); } catch(IOException) { refused=true; }
                    Evidence.Check(refused && formats.All(Present) && ((string)last.GetValue("")!).EndsWith("--foreign"),
                        "F10-21 foreign final command blocks removal of all eight verbs");
                    last.SetValue("",FileAction.Windows(exe,true));
                }
                await Apply(menu);
                Evidence.Check(!formats.Any(Present) && !FileManagerIntegration.Read().Enabled,
                    "F10-21 opt out removes eight matching image verbs without leftovers");
            }
            else if (route=="menu")
            {
                var view=await Open();
                Flip(view,menu);
                Evidence.Check(!FileManagerIntegration.Read().Enabled,"F10-21 edit keeps private file association unchanged");
                await End(view,true);
                string path=Path.Combine(Evidence.Root,"测试 图片 01.png");
                using var sample=new SKBitmap(257,151,SKColorType.Bgra8888,SKAlphaType.Premul);
                sample.Erase(SKColors.Coral);
                File.WriteAllBytes(path,EditorInkRenderer.Png(sample));
                using (var shell=hive.OpenSubKey(FileAction.WindowsKey)!)
                using (var command=shell.OpenSubKey("command")!)
                {
                    string cmd=command.GetValue("") as string ?? "";
                    Evidence.Check((string?)shell.GetValue("")==FileAction.WindowsLabel && cmd=="\""+exe+"\" --pin-file \"%1\"" &&
                        (string?)shell.GetValue("MultiSelectModel")=="Single","F10-21 single image verb and exact quoted command");
                    var paths=DesktopActivation.DocumentArguments(["--pin-file",path],out var force);
                    if (paths==null || !force) throw new IOException("Unrecognized file command");
                    OpenDocuments(paths,force);
                }
                await Until(()=>pins.Count==1 && pins[0].IsVisible && !openingDocuments,"pin file");
                Evidence.Check(!IsVisible && source==null && pinEditor==null && pins.Single().Topmost,
                    "F10-21 Chinese path -> dedicated pin without workbench or save");
                await Apply(menu);
                using var removed=hive.OpenSubKey(FileAction.WindowsKey);
                Evidence.Check(removed==null && !FileManagerIntegration.Read().Enabled,"F10-21 explicit removal removes only owned verb");
                Show();
                await OpenImageAsync(path);
                Evidence.Check(IsVisible && source is { Width:257,Height:151 } && source.GetPixel(8,9)==SKColors.Coral &&
                    pins.Count==1 && pinEditor==null,"F10-21 internal open remains editor, one existing pin");
            }
            else throw new ArgumentException("Unknown integration case");
        }
        finally
        {
            RegistrationFixture.Executable=null;
            RegistrationFixture.Hive=null;
            foreach(var pin in pins.ToArray()) pin.ExitSession();
        }
    }
}
#endif
