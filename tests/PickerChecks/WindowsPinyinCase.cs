#if CLASSIC_NATIVE
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private static async Task TypeWindowsPinyin(Window host,TextBox field,bool edit,CancellationToken token)
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Environment.GetEnvironmentVariable("RUNNER_OS")!="Windows")
            throw new IOException("Microsoft Pinyin requires a hosted Windows runner");

        Task Wait(Func<bool> ok,string reason)=>InkUndoCase.Until(ok,reason,token);
        string Content()=>(field.Text??"").ReplaceLineEndings("\n");
        var stage=edit?"edit":"add";
        host.UpdateLayout();
        await HostedWinInput.Focus(host);
        await Wait(()=>host.IsActive && field.Bounds.Width>50,"Windows foreground "+stage);
        if (!edit) await Wait(()=>field.IsFocused,"Windows automatic first focus");
        bool clicked=false;
        field.AddHandler(InputElement.PointerPressedEvent,(_,_)=>clicked=true,RoutingStrategies.Tunnel,true);
        await HostedWinInput.Click(host,field,false);
        await Wait(()=>clicked && host.IsActive && field.IsFocused,"Windows native click "+stage);
        var presenter=field.GetVisualDescendants().OfType<TextPresenter>().Single();
        bool Marked()=>!string.IsNullOrEmpty(presenter.PreeditText);
        bool Composing()=>WindowsImeSession.Active(field) || Marked();
        async Task Keys(params string[] names)
        {
            token.ThrowIfCancellationRequested();
            await HostedWinInput.Keys(host,field,names);
            await Task.Delay(170,token);
        }
        var prefix=edit?"A 你好\n":"A ";
        if (edit)
            await Keys("End","Return");
        else
        {
            await (host.Clipboard ?? throw new IOException("Missing hosted clipboard")).SetTextAsync(prefix);
            await Keys("ctrl+v");
        }
        await Wait(()=>Content()==prefix,edit?"Windows multiline Return":"Windows English prefix");
        await HostedWinInput.SetPinyin(host,field);
        await Task.Delay(450,token);
        async Task TypeSyllables()
        {
            await Keys("n","i","h","a","o");
            await Task.Delay(270,token);
            var active=WindowsImeSession.Active(field);
            var marked=Marked();
            Check(host.IsActive && field.IsFocused && (active || marked) && Content()==prefix,
                $"F02-09 Windows {stage} composing session={active} marked={marked} text={Content().ReplaceLineEndings("/")} focused={field.IsFocused}");
        }
        await TypeSyllables();
        await Keys("Escape");
        await Wait(()=>!Composing(),"Windows Escape cancels preedit");
        Check(host.IsActive && field.IsFocused && Content()==prefix,"F02-09 Windows "+stage+" Escape cancelled preedit only");
        await TypeSyllables();
        await Keys("space");
        await Wait(()=>!Composing() && Content()==prefix+"你好","Microsoft Pinyin Space commits 你好");
        Check(host.IsActive && field.IsFocused,"F02-09 Windows "+stage+" committed 你好 once");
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
        Check(host.IsActive && field.IsFocused && Content()==prefix+"你好","F02-09 Windows Ctrl+S kept editing");
    }
}
#endif
