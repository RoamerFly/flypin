#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using System.Diagnostics;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private static async Task TypeLinuxPinyin(Window host,TextBox field,bool edit,CancellationToken token)
    {
        RequirePinXvfb();
        var home=Environment.GetEnvironmentVariable("HOME")!;
        if (Path.GetDirectoryName(home)!=Environment.GetEnvironmentVariable("RUNNER_TEMP") ||
            !Path.GetFileName(home).StartsWith("flypin-ibus-",StringComparison.Ordinal) ||
            Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR")!=Path.Combine(home,"runtime") ||
            Environment.GetEnvironmentVariable("XMODIFIERS")!="@im=ibus" ||
            Path.GetFileName(Root)!="controls-ime-linux" || DesktopCapture.UsesPortal)
            throw new IOException("Private IBus profile required");

        async Task<string> Run(string command,params string[] args)
        {
            var info=new ProcessStartInfo("/usr/bin/"+command) { RedirectStandardOutput=true, UseShellExecute=false };
            foreach (var arg in args) info.ArgumentList.Add(arg);
            using var p=Process.Start(info) ?? throw new IOException("Cannot launch "+command);
            await p.WaitForExitAsync(token);
            if (p.ExitCode!=0) throw new IOException(command+" failed "+string.Join(' ',args));
            return (await p.StandardOutput.ReadToEndAsync(token)).Trim();
        }
        Task Wait(Func<bool> ok,string reason)=>InkUndoCase.Until(ok,reason,token);
        string Content()=>(field.Text??"").ReplaceLineEndings("\n");
        var stage=edit?"edit":"add";
        host.UpdateLayout();
        var handle=host.TryGetPlatformHandle() ?? throw new IOException("Missing native editor");
        if (handle.HandleDescriptor!="XID" || handle.Handle==0) throw new IOException("Not an X11 text editor");
        var xid=handle.Handle.ToString();
        await Run("xdotool","windowfocus",xid);
        await Wait(()=>host.IsActive && field.Bounds.Width>50,"X11 foreground "+stage);
        // Trigger a real focus transition after async creation of the input context.
        await Task.Delay(700,token);
        await Run("xdotool","key","Tab");
        await Wait(()=>!field.IsFocused,"tab away from the initial text input");
        bool clicked=false;
        field.AddHandler(InputElement.PointerPressedEvent,(_,_)=>clicked=true,RoutingStrategies.Tunnel,true);
        var at=field.PointToScreen(new Point(field.Bounds.Width*.72,14));
        await Run("xdotool","mousemove",at.X.ToString(),at.Y.ToString(),"click","1");
        await Wait(()=>clicked && field.IsFocused,"native click "+stage);
        var presenter=field.GetVisualDescendants().OfType<TextPresenter>().Single();
        bool Composing()=>!string.IsNullOrEmpty(presenter.PreeditText);
        async Task Keys(params string[] names)
        {
            if (!host.IsActive || !field.IsFocused || await Run("xdotool","getwindowfocus","-f")!=xid)
                throw new IOException("Lost X11 focus before "+names[0]);
            await Run("xdotool",["key","--delay","90",..names]);
            await Task.Delay(170,token);
        }
        await Task.Delay(440,token);
        if (edit)
        {
            await Keys("End","Return");
            await Wait(()=>Content()=="A 你好\n","native multiline Return");
        }
        else
        {
            await (host.Clipboard ?? throw new IOException("Missing private clipboard")).SetTextAsync("A ");
            await Keys("ctrl+v");
            await Wait(()=>Content()=="A ","X11 English prefix");
        }
        await Task.Delay(600,token);
        if (await Run("ibus","engine")!="libpinyin") throw new IOException("Wrong IBus engine");
        var prefix=edit?"A 你好\n":"A ";
        async Task TypeSyllables()
        {
            await Keys("n","i","h","a","o");
            await Task.Delay(270,token);
            if (!Composing() || Content()!=prefix)
                throw new IOException($"IBus {stage} no composition, text={Content().ReplaceLineEndings("/")} marked={Composing()}");
        }
        await TypeSyllables();
        await Keys("Escape");
        await Wait(()=>!Composing(),"Escape cancels preedit");
        Check(host.IsActive && field.IsFocused && Content()==prefix,"F02-09 X11 "+stage+" Escape cancelled preedit only");
        await TypeSyllables();
        await Keys("space");
        await Wait(()=>!Composing() && Content()==prefix+"你好","IBus Space commits 你好");
        Check(host.IsActive && field.IsFocused,"F02-09 X11 "+stage+" committed 你好 once");
        if (!edit)
        {
            await Keys("Return");
            return;
        }
        bool save=false;
        field.AddHandler(InputElement.KeyDownEvent,(_,e)=>
        {
            if (e.Key==Key.S && e.KeyModifiers==KeyModifiers.Control) save=true;
        },RoutingStrategies.Tunnel,true);
        await Keys("ctrl+s");
        await Wait(()=>save,"physical Ctrl+S reached label");
        Check(host.IsActive && field.IsFocused && Content()==prefix+"你好","F02-09 X11 Ctrl+S kept editing");
    }
}
#endif
