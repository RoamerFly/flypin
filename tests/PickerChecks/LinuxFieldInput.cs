#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using System.Text.Json;
using System.Diagnostics;

namespace FlyPin.Desktop;

internal static class LinuxFieldInput
{
    internal static void RequireSeat()
    {
        if (DesktopCapture.UsesPortal)
        {
            if (Env("GITHUB_ACTIONS")!="true" || Env("RUNNER_ENVIRONMENT")!="github-hosted" ||
                Env("FLYPIN_GNOME_PIN_CASE")!="ime" || Env("WAYLAND_DISPLAY")!="flypin-check" ||
                !string.IsNullOrEmpty(Env("DISPLAY")) || Env("FLYPIN_ORDER_ROOT")!=ClassicDesktopCheck.Root)
                throw new IOException("Private GNOME session required");
            return;
        }
        SaveWindow.RequirePinXvfb();
        string? Env(string key)=>Environment.GetEnvironmentVariable(key);
        var home=Env("HOME")!;
        if (string.IsNullOrEmpty(home) || Path.GetDirectoryName(home)!=Env("RUNNER_TEMP") ||
            !Path.GetFileName(home).StartsWith("flypin-ibus-",StringComparison.Ordinal) ||
            Env("XDG_RUNTIME_DIR")!=Path.Combine(home,"runtime") || Env("XMODIFIERS")!="@im=ibus" ||
            Env("AVALONIA_IM_MODULE")!="ibus" || Env("FLYPIN_CHECK_INCREMENT")!="mac-fields" ||
            DesktopCapture.UsesPortal)
            throw new IOException("Private X11 IBus seat required");
    }

    private static async Task<string> Run(CancellationToken token,string command,params string[] args)
    {
        var info=new ProcessStartInfo("/usr/bin/"+command) { RedirectStandardOutput=true, UseShellExecute=false };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var p=Process.Start(info) ?? throw new IOException("Cannot launch "+command);
        await p.WaitForExitAsync(token);
        if (p.ExitCode!=0) throw new IOException(command+" failed "+string.Join(' ',args));
        return (await p.StandardOutput.ReadToEndAsync(token)).Trim();
    }

    private static int requestNumber;
    internal static async Task Send(Window host,Control field,string[] keys,CancellationToken token,
                                   int x=0,int y=0)
    {
        if ((!host.IsActive && !keys[0].EndsWith("-click",StringComparison.Ordinal)) ||
            !field.IsEffectivelyVisible || TopLevel.GetTopLevel(field)!=host)
            throw new IOException("Lost Wayland field window");
        var root=ClassicDesktopCheck.Root;
        var request=Path.Combine(root,"ime-request");
        var done=Path.Combine(root,"ime-done");
        int seq=++requestNumber;
        File.WriteAllBytes(request+".new",JsonSerializer.SerializeToUtf8Bytes(new {
            seq,pid=Environment.ProcessId,keys,x,y,title=host.Title,width=host.ClientSize.Width,height=host.ClientSize.Height
        }));
        File.Move(request+".new",request,true);
        await InkUndoCase.Until(()=>File.Exists(done) && File.ReadAllText(done)==seq.ToString(),
            "GNOME field input "+seq,token);
    }

    private static string Xid(Window host)
    {
        var handle=host.TryGetPlatformHandle();
        if (handle==null || handle.HandleDescriptor!="XID" || handle.Handle==0)
            throw new IOException("Missing X11 field window");
        return handle.Handle.ToString();
    }

    internal static async Task Focus(Window host,CancellationToken token)
    {
        host.UpdateLayout();
        if (DesktopCapture.UsesPortal)
        {
            if (!host.IsActive) host.Activate();
            return;
        }
        await Run(token,"xdotool","windowfocus",Xid(host));
    }

    private static async Task Guard(Window host,Control field,CancellationToken token)
    {
        if (await Run(token,"xdotool","getwindowfocus","-f")!=Xid(host) || !host.IsActive ||
            !field.IsEffectivelyVisible || TopLevel.GetTopLevel(field)!=host)
            throw new IOException("Lost X11 editor focus");
    }

    internal static async Task Click(Window host,Control field,PixelPoint at,bool right,CancellationToken token)
    {
        if (DesktopCapture.UsesPortal)
        {
            var pos=field.TranslatePoint(new Point(Math.Min(13,field.Bounds.Width/2),Math.Min(14,field.Bounds.Height/2)),host)
                ?? throw new IOException("Unmapped Wayland field");
            await Send(host,field,[right?"right-click":"left-click"],token,(int)pos.X,(int)pos.Y);
            return;
        }
        await Guard(host,field,token);
        await Run(token,"xdotool","mousemove",at.X.ToString(),at.Y.ToString(),"sleep","0.11","click",right?"3":"1");
    }

    internal static async Task Keys(Window host,TextBox field,bool enter,CancellationToken token)
    {
        if (DesktopCapture.UsesPortal)
        {
            if (!field.IsFocused) throw new IOException("Lost Wayland field focus");
            await Send(host,field,enter?["Return"]:["n","i","h","a","o"],token);
            return;
        }
        if (!enter)
        {
            await Task.Delay(440,token);
            if (await Run(token,"ibus","engine")!="libpinyin") throw new IOException("Wrong IBus engine");
        }
        await Guard(host,field,token);
        if (!field.IsFocused) throw new IOException("Lost X11 text focus");
        string[] names=enter?["Return"]:["n","i","h","a","o"];
        await Run(token,"xdotool",["key","--delay","90",..names]);
    }
}
#endif
