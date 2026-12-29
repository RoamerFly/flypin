#if CLASSIC_NATIVE
using System.Collections.Concurrent;
using System.Diagnostics;
using Avalonia.Controls.ApplicationLifetimes;
using SkiaSharp;
using Evidence=FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckWindowsForward(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        if (!OperatingSystem.IsWindows() || app.MainWindow!=this || IsVisible || canReactivate || tray!=null ||
            registered.Count!=0 || pins.Count!=0 || source!=null || Portable.Data!=Path.Combine(Evidence.Root,"env","data"))
            throw new InvalidOperationException("Detached private receiver required");
        string id=Environment.GetEnvironmentVariable("FLYPIN_WINDOWS_FORWARD") ?? "";
        if (!System.Text.RegularExpressions.Regex.IsMatch(id,@"\Aw[0-9]{3,5}\z")) throw new IOException("Internal build required");
        var appDir=Path.GetFullPath(Path.Combine(Path.GetTempPath(),"FlyPin-restore101-win-"+id,"tray-return","应用 程序"));
        string exe=Path.Combine(appDir,"FlyPin.exe");
        var profile=Path.Combine(appDir,"env","data");
        if (new DirectoryInfo(appDir).LinkTarget!=null || File.ReadAllText(Path.Combine(profile,"global-f1"))!="0" ||
            File.ReadAllText(Path.Combine(profile,"update-startup.txt"))!="0" || !File.Exists(exe))
            throw new IOException("Expected private extracted package with integrations disabled");
        using var owner=new DesktopActivation(appDir+Path.DirectorySeparatorChar);
        if (!owner.IsOwner) throw new IOException("Package already running");
        var received=new ConcurrentQueue<string>();
        owner.Listen(a=>received.Enqueue(a.ToString()),(files,pin)=>received.Enqueue((pin?"pin/":"open/")+string.Join(",",files)));
        using var token=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        async Task Invoke(string? expected,int exit,params string[] args)
        {
            var start=new ProcessStartInfo(exe) { UseShellExecute=false,WorkingDirectory=appDir,CreateNoWindow=true };
            foreach(string key in start.Environment.Keys.Where(k=>k.StartsWith("FLYPIN_") || k.StartsWith("DOTNET_") ||
                k.StartsWith("COREHOST_")).ToArray()) start.Environment.Remove(key);
            start.Environment["PATH"]=Environment.SystemDirectory;
            foreach(string arg in args) start.ArgumentList.Add(arg);
            using var child=Process.Start(start) ?? throw new IOException("Missing second process");
            try
            {
                await child.WaitForExitAsync(token.Token).WaitAsync(TimeSpan.FromSeconds(7),token.Token);
                received.TryDequeue(out var command);
                Evidence.Check(child.ExitCode==exit && owner.IsOwner && command==expected && received.IsEmpty &&
                        !IsVisible && pinEditor==null && tray==null && registered.Count==0,
                    (args is ["--tray",..]?"F10-20":"F10-02")+" second pid="+child.Id+" exit="+child.ExitCode+
                    " args="+(args.Length==0?"(none)":Path.GetFileName(args[0]))+" receiver="+(command?.Split('/')[0]??"silent"));
            }
            finally { if (!child.HasExited) { child.Kill(); await child.WaitForExitAsync(); } }
        }
        string picture=Path.Combine(Evidence.Root,"样图 中文.png");
        using var sample=new SKBitmap(35,27,SKColorType.Bgra8888,SKAlphaType.Premul);
        sample.Erase(SKColors.LightGreen);
        File.WriteAllBytes(picture,EditorInkRenderer.Png(sample));
        await Invoke(null,0,"--tray");
        await Invoke(null,2,"--tray","--capture");
        await Invoke(nameof(DesktopAction.Open),0);
        await Invoke(nameof(DesktopAction.Custom),0,"--capture-custom");
        await Invoke("pin/"+picture,0,"--pin-file",picture);
        await Invoke("open/"+picture,0,picture);
    }
}
#endif
