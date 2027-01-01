#if CLASSIC_NATIVE
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using System.Globalization;
using System.Text.Json;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private static int waylandImeSequence;

    private static async Task TypeWaylandPinyin(Window host,TextBox field,bool edit,CancellationToken token)
    {
        static string? Env(string key)=>Environment.GetEnvironmentVariable(key);
        if (!OperatingSystem.IsLinux() || Env("GITHUB_ACTIONS")!="true" || Env("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Env("FLYPIN_GNOME_PIN_CASE")!="ime" || string.IsNullOrEmpty(Env("WAYLAND_DISPLAY")) ||
            !string.IsNullOrEmpty(Env("DISPLAY")) || !DesktopCapture.UsesPortal)
            throw new IOException("A private hosted GNOME Wayland session is required");

        string stage=edit?"edit":"add";
        string request=Path.Combine(Root,"ime-request"),done=Path.Combine(Root,"ime-done");
        Task Wait(Func<bool> ok,string reason)=>InkUndoCase.Until(ok,stage+" "+reason,token);
        string Content()=>(field.Text??"").ReplaceLineEndings("\n");
        bool Focused()=>host.IsVisible && host.IsActive && field.IsFocused && field.IsEffectivelyVisible;
        host.UpdateLayout();
        host.Activate();
        field.Focus();
        await Wait(()=>Focused() && field.Bounds.Width>50,"native editor focus");
        var presenter=field.GetVisualDescendants().OfType<TextPresenter>().Single();
        bool Composing()=>!string.IsNullOrEmpty(presenter.PreeditText);

        async Task Keys(params string[] keys)
        {
            token.ThrowIfCancellationRequested();
            if (!Focused()) throw new IOException("Lost Wayland focus before "+keys[0]);
            int seq=Interlocked.Increment(ref waylandImeSequence);
            string number=seq.ToString(CultureInfo.InvariantCulture);
            // The isolated Shell extension checks the focused PID before dispatching.
            // Publish each batch atomically and only accept its own acknowledgement.
            string temporary=request+"."+number+".tmp";
            File.WriteAllBytes(temporary,JsonSerializer.SerializeToUtf8Bytes(new {pid=Environment.ProcessId,seq,keys}));
            File.Move(temporary,request,true);
            await Wait(()=>File.Exists(done) && File.ReadAllText(done).Trim()==number,
                "waiting for Clutter key sequence "+number+" ("+string.Join(" ",keys)+")");
            await Task.Delay(170,token);
        }

        await Task.Delay(440,token);
        if (edit)
        {
            if (Content()!="A 你好") throw new IOException("Unexpected second editor content");
            await Keys("End","Return");
            await Wait(()=>Content()=="A 你好\n","multiline Return");
        }
        else
        {
            await (host.Clipboard ?? throw new IOException("Missing private clipboard")).SetTextAsync("A ");
            await Keys("ctrl+v");
            await Wait(()=>Content()=="A ","pasted English prefix");
        }
        var prefix=edit?"A 你好\n":"A ";
        async Task TypeSyllables()
        {
            await Keys("n","i","h","a","o");
            await Task.Delay(270,token);
            if (!Focused() || !Composing() || Content()!=prefix)
                throw new IOException($"Wayland {stage} preedit text={Content().ReplaceLineEndings("/")} marked={Composing()} focused={Focused()}");
        }
        await TypeSyllables();
        await Keys("Escape");
        await Wait(()=>!Composing(),"Escape cancels preedit");
        Check(Focused() && Content()==prefix,"F02-09 Wayland "+stage+" Escape cancelled preedit only");
        await TypeSyllables();
        await Keys("space");
        await Wait(()=>!Composing() && Content()==prefix+"你好","Space commits 你好");
        Check(Focused(),"F02-09 Wayland "+stage+" committed 你好 once");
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
        await Wait(()=>save,"Clutter Ctrl+S reached label");
        Check(Focused() && Content()==prefix+"你好","F02-09 Wayland Ctrl+S kept editing");
    }
}
#endif
