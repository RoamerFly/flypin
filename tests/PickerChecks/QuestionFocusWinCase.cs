#if CLASSIC_NATIVE
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // Unlike S141 and S173, the workbench is visible behind the source and
    // chat at every F1. All three windows belong to this private UI thread.
    internal async Task CheckQuestionFocusWin(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        string[] all=["max","passive","fallback"];
        var routes=Environment.GetEnvironmentVariable("FLYPIN_QUESTION_FOCUS_WIN")?.Split(',',StringSplitOptions.TrimEntries) ?? all;
        if (routes.Except(all).Any() || routes.Distinct().Count()!=routes.Length || app.MainWindow!=this ||
            !workbench || canReactivate || capturing || tray!=null || registered.Count!=0 || source!=null ||
            questions!=null || pinEditor!=null || LanguageService.Vision!=null || app.Windows.Any(w=>w.IsVisible) ||
            Portable.Data!=Path.Combine(Root,"env","data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any() ||
            testCaptureTray!=null || testCaptureSource!=null || testCaptureOutput!=null ||
            ForegroundFullscreen.TestForegroundSource!=null || WindowsPickerCommands.BindForCheck!=null)
            throw new IOException("Requires fresh private question capture desktop");
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var token=limit.Token;
        File.WriteAllText(Path.Combine(Portable.Data,CaptureGuideSettings.FileName),
            JsonSerializer.Serialize(new CaptureGuideSettings(CaptureDetectElements:false,NestedCaptureCursor:false)));
        static nint Handle(Window window)=>window.TryGetPlatformHandle()?.Handle ?? 0;
        static bool Owns(Window window)=>Handle(window)!=0 && window.IsActive &&
            CaptureFocus.GetActiveWindow()==Handle(window) && CaptureFocus.GetFocus()==Handle(window);
        Window? Selector()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="选择截图区域");
        var original=bindShortcut;
        int registrations=0;
        bindShortcut=(_,_,_)=>{ registrations++; throw new IOException("Test forbids system hotkeys"); };
        try
        {
            foreach (var route in routes)
            {
                bool full=route=="passive", available=route!="fallback";
                var field=new TextBox { Text="原页面编辑位置", Width=280, Height=30 };
                var page=new Window { Title="FlyPin · 三窗口隔离页",Content=field,Width=660,Height=430,
                    ShowInTaskbar=false,WindowState=full?WindowState.FullScreen:WindowState.Maximized };
                int reads=0,copies=0,lost=0,boardActivations=0;
                void BoardActivated(object? sender,EventArgs e)=>boardActivations++;
                Activated+=BoardActivated;
                page.Deactivated+=(_,_)=>lost++;
                using var reply=new FocusReply();
                using var client=new HttpClient(reply);
                var commands=new Dictionary<Key,Action>();
                WindowsPickerCommands.BindForCheck=(key,callback)=>{
                    commands.Add(key,callback);
                    return new PickerKeyProbe(()=>commands.Remove(key));
                };
                ForegroundFullscreen.TestForegroundSource=()=>CaptureFocus.GetActiveWindow()==Handle(page)?Handle(page):0;
                testCaptureTray=available;
                testCaptureOutput=_=>{ copies++; return Task.CompletedTask; };
                testCaptureSource=(_,cancel)=>{
                    cancel.ThrowIfCancellationRequested();
                    reads++;
                    var image=new SKBitmap(1200,800,SKColorType.Bgra8888,SKAlphaType.Opaque);
                    image.Erase(SKColors.CadetBlue);
                    return Task.FromResult<SKBitmap?>(image);
                };
                async Task Wait(Func<bool> test,string step)
                {
                    try { await InkUndoCase.Until(test,step,token); }
                    catch (Exception ex)
                    {
                        throw new IOException($"{route} {step}, active={CaptureFocus.GetActiveWindow()} focus={CaptureFocus.GetFocus()} "+
                            $"page={Handle(page)}/{page.WindowState}/{field.IsFocused} board={IsVisible}/{IsActive} "+
                            $"chat={questions?.IsActive} picker={Selector()?.IsActive} reads={reads} pictures={reply.Pictures} "+
                            $"commands={commands.Count} {questions?.CaptureTestStatus}",ex);
                    }
                }
                async Task ActivateLocal(Window target,Control editor)
                {
                    CaptureFocus.SetActiveWindow(Handle(target));
                    CaptureFocus.SetFocus(Handle(target));
                    editor.Focus();
                    await Wait(()=>Owns(target) && editor.IsFocused,"activate private source");
                }
                try
                {
                    Show();
                    page.Show();
                    await Wait(()=>Handle(page)!=0 && field.Bounds.Width>0 && IsVisible,"map board and source");
                    await ActivateLocal(page,field);
                    await Wait(()=>ForegroundFullscreen.KeepFocus()==full,"client geometry");
                    ShowQuestions();
                    var chat=questions!;
                    chat.SetupAskFocus(client);
                    await Wait(()=>chat.IsVisible && chat.Draft.Bounds.Width>0,"map question");
                    if (!full) await ActivateLocal(page,field);
                    for (int pass=1;pass<=(route=="max"?2:1);pass++)
                    {
                        bool fromChat=pass==2, send=full || fromChat;
                        if (fromChat)
                        {
                            Show();
                            await ActivateLocal(chat,chat.Draft);
                        }
                        int activations=boardActivations,before=lost;
                        string label=$"F08-14/16 {route} #{pass}";
                        Check(IsVisible && !IsActive && page.IsVisible && chat.IsVisible &&
                            (fromChat ? Owns(chat) && chat.Draft.IsFocused : Owns(page) && field.IsFocused),
                            label+" three windows visible before F1, focus on "+(fromChat?"draft":"page"));
                        if (fromChat) InkUndoCase.KeyPress(chat.Draft,Key.F1);
                        else InvokeShortcut(0);
                        await Wait(()=>Selector() is { ClientSize.Width:>300 } && reads==pass,"F1 selector");
                        var host=Selector()!;
                        var picker=host.GetVisualDescendants().OfType<RegionPicker>().Single();
                        await Wait(()=>picker.Bounds.Width>300 && (full ? !host.ShowActivated && commands.Count==2 : Owns(host)),
                            "picker command owner");
                        await picker.FocusProbeDrag(new PixelRect(216,142,462,224),token);
                        Check(!IsVisible && chat.IsVisible && (full ? Owns(page) && lost==before &&
                            commands.ContainsKey(Key.Enter) && commands.ContainsKey(Key.Escape) : commands.Count==0 && Owns(host)),
                            label+" workbench hidden, question remains visible, source-specific command ownership");
                        if (full) commands[Key.Enter]();
                        else InkUndoCase.KeyPress(picker,send?Key.Enter:Key.Escape);
                        await Wait(()=>!capturing && Selector()==null && chat.CaptureTestIdle &&
                            reply.Pictures==(send?1:0) && commands.Count==0,"selection completion");
                        if (!fromChat) await Wait(()=>Owns(page) && field.IsFocused,"restore page focus");
                        Check(IsVisible!=available && boardActivations==activations && !IsActive && chat.IsVisible &&
                            questions==chat && chat.Draft.Text=="草稿" && copies==0 && reply.Followups==0 && reads==pass &&
                            registrations==0 && registered.Count==0 && (!full || lost==before && !chat.ShowActivated) &&
                            (send || chat.CaptureTestStatus.Contains("已取消截图")),
                            $"{label} {(send?"Enter routed once to chat":"Esc preserved page field")}, "+
                            $"workbench visible={IsVisible}, tray={available}, activations={boardActivations-activations}, page losses={lost-before}");
                    }
                }
                finally
                {
                    Activated-=BoardActivated;
                    pendingSelection?.Cancel();
                    questions?.Close();
                    page.Close();
                    if (IsVisible) Hide();
                    ForegroundFullscreen.TestForegroundSource=null;
                    WindowsPickerCommands.BindForCheck=null;
                }
            }
        }
        finally
        {
            if (!capturing && Selector()==null)
            {
                bindShortcut=original;
                testCaptureSource=null;
                testCaptureOutput=null;
                testCaptureTray=null;
            }
        }
    }
}
#endif
