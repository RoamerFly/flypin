#if CLASSIC_NATIVE
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckQuestionRulesWin(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        if (app.MainWindow!=this || !workbench || canReactivate || capturing || tray!=null ||
            registered.Count!=0 || source!=null || questions!=null || LanguageService.Vision!=null ||
            ForegroundFullscreen.TestForegroundSource!=null || app.Windows.Any(w=>w.IsVisible) ||
            Portable.Data!=Path.Combine(Root,"env","data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Empty private Windows question session required");
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(12));
        Task Wait(Func<bool> ready,string name)=>InkUndoCase.Until(ready,name,stop.Token);
        static void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static nint Handle(Window window)=>window.TryGetPlatformHandle()?.Handle ?? 0;
        var input=new TextBox { Text="页面编辑框",Width=270,Height=32 };
        var page=new Window { Title="FlyPin · 隔离滚动页面",Width=580,Height=320,ShowInTaskbar=false,
            WindowState=WindowState.FullScreen,Content=new ScrollViewer { Content=new StackPanel
                { Children={ input,new Border { Height=8500 } } } } };
        int deactivations=0;
        page.Deactivated+=(_,_)=>deactivations++;
        bool PageActive()=>page.IsActive && input.IsFocused && CaptureFocus.GetActiveWindow()==Handle(page) &&
            CaptureFocus.GetFocus()==Handle(page);
        // S141's non-input desktop has no system foreground. Keep the actual
        // window geometry and native focus checks, substituting only the source.
        ForegroundFullscreen.TestForegroundSource=()=>Handle(page)==CaptureFocus.GetActiveWindow()?Handle(page):0;
        try
        {
            page.Show();
            await Wait(()=>Handle(page)!=0 && input.Bounds.Width>0,"map local source");
            CaptureFocus.SetActiveWindow(Handle(page));
            CaptureFocus.SetFocus(Handle(page));
            input.Focus();
            await Wait(()=>PageActive() && ForegroundFullscreen.KeepFocus(),"fullscreen source focus");
            int before=deactivations;
            ShowQuestions();
            var chat=questions!;
            await Wait(()=>chat.IsVisible && !chat.ShowActivated && chat.Rules.IsEffectivelyEnabled &&
                chat.Rules.Bounds.Width>0,"passive rules button");
            chat.PrepareRulesProbe();
            Window? RulesDialog()=>chat.OwnedWindows.SingleOrDefault(w=>w.IsVisible && w.Title=="截图问答 · 统一要求");
            Click(chat.Rules);
            await Task.Delay(100,stop.Token);
            Check(PageActive() && deactivations==before && !chat.IsActive && !chat.ShowActivated &&
                chat.Status.Text=="请退出全屏后再编辑统一要求。" && !chat.OwnedWindows.Any(w=>w.IsVisible) &&
                chat.RulesProbeUnchanged,
                "F08-16 passive Rules click keeps source HWND and field focus, no modal, draft and session rules unchanged");
            page.WindowState=WindowState.Normal;
            await Wait(()=>!ForegroundFullscreen.KeepFocus() && chat.ShowActivated && chat.Rules.Focusable,
                "exit fullscreen");
            Check(PageActive() && deactivations==before,"F08-16 enabling Rules does not activate chat");
            CaptureFocus.SetActiveWindow(Handle(chat));
            CaptureFocus.SetFocus(Handle(chat));
            chat.Rules.Focus();
            await Wait(()=>chat.IsActive && chat.Rules.IsFocused,"explicit focus on rules");
            Click(chat.Rules);
            await Wait(()=>RulesDialog() is { Bounds.Width:>0 },"open rules after fullscreen");
            var dialog=RulesDialog()!;
            var field=dialog.GetVisualDescendants().OfType<TextBox>().Single();
            Check(dialog.Owner==chat && field.Text=="按顺序回答" && !field.IsReadOnly &&
                dialog.GetVisualDescendants().OfType<CheckBox>().Single().IsChecked==false,
                "F08-16 Rules editor opens for existing session-only instructions after explicit activation");
            field.Text="未应用的内容";
            Click(dialog.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string=="取消"));
            await Wait(()=>!dialog.IsVisible && chat.RulesProbeUnchanged && chat.Draft.IsFocused,"cancel rules editor");
            Check(questions==chat && !IsVisible && chat.RulesProbeUnchanged,
                "F08-16 cancel returns focus to original draft with no changed or persisted rules");
        }
        finally
        {
            if (questions!=null)
                foreach (var child in questions.OwnedWindows.ToArray()) child.Close();
            questions?.Close();
            page.Close();
            ForegroundFullscreen.TestForegroundSource=null;
        }
    }
}

public partial class QuestionWindow
{
    internal void PrepareRulesProbe()
    {
        ApplyInstructions("按顺序回答",false);
        Draft.Text="待补充的追问";
    }
    internal bool RulesProbeUnchanged=>!configuring && !selecting && connection==null && running==null &&
        pending.Count==0 && queue.Count==0 && instructions=="按顺序回答" && SharedRules.Text==instructions &&
        !rulesEdited && !instructionsRemembered && !File.Exists(InstructionsFile) && Draft.Text=="待补充的追问";
}
#endif
