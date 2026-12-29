#if CLASSIC_NATIVE
using System.Net;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private sealed class FocusReply : HttpMessageHandler
    {
        internal int Pictures,Followups;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            if (request.RequestUri?.Host!="chat.invalid" || request.Headers.Authorization!=null)
                throw new IOException("Unexpected chat destination");
            using var body=JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(token));
            var last=body.RootElement.GetProperty("messages").EnumerateArray().Last().GetProperty("content");
            if (last.ValueKind==JsonValueKind.Array && last.GetArrayLength()==2 &&
                last[0].GetProperty("text").GetString()=="请回答这张截图中的问题。" &&
                last[1].GetProperty("type").GetString()=="image_url") ++Pictures;
            else if (last.ValueKind==JsonValueKind.String && last.GetString()=="草稿追加追问") ++Followups;
            else throw new IOException("Unexpected question payload");
            string answer=string.Join("\n",Enumerable.Range(1,32).Select(i=>"滚动回看回答 "+i));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content=new StringContent(
                JsonSerializer.Serialize(new { choices=new[]{new {message=new {content=answer},finish_reason="stop"}}}),
                Encoding.UTF8,"application/json") };
        }
    }

    internal async Task CheckAskFocusRoute(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        string[] ids=["page-cancel","chat-cancel","passive"];
        var requested=Environment.GetEnvironmentVariable("FLYPIN_ASK_FOCUS_ROUTE")?.Split(',',StringSplitOptions.TrimEntries) ?? ids;
        if (requested.Except(ids).Any() || requested.Distinct().Count()!=requested.Length ||
            Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any() || app.Windows.Any(w=>w.IsVisible) ||
            app.MainWindow!=this || !workbench || canReactivate || capturing || tray!=null || registered.Count!=0 ||
            source!=null || questions!=null || LanguageService.Vision!=null || ForegroundFullscreen.TestForegroundSource!=null ||
            testCaptureTray!=null || testCaptureSource!=null || testCaptureOutput!=null)
            throw new IOException("Private isolated Windows question focus setup required");
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(14));
        var token=deadline.Token;
        static nint Handle(Window window)=>window.TryGetPlatformHandle()?.Handle ?? 0;
        static bool OwnsFocus(Window window)=>window.IsActive && Handle(window)!=0 &&
            CaptureFocus.GetActiveWindow()==Handle(window) && CaptureFocus.GetFocus()==Handle(window);
        Window? Selector()=>app.Windows.FirstOrDefault(w=>w.IsVisible && w.Title=="选择截图区域");
        foreach (var id in requested)
        {
            bool passive=id=="passive",local=id=="chat-cancel";
            // Local scrolling content stands in for the page. It has a real
            // native HWND, but there are no browser, system input or hooks.
            var field=new TextBox { Text="页面输入",Width=270,Height=32 };
            var content=new StackPanel { Children={field,new Border {Height=8500}} };
            var scroll=new ScrollViewer {Content=content};
            var page=new Window { Content=scroll, Title="FlyPin · 隔离滚动页面", Width=580,Height=320,
                ShowInTaskbar=false, WindowState=passive?WindowState.FullScreen:WindowState.Normal };
            int frames=0,copies=0,lost=0;
            page.Deactivated+=(_,_)=>++lost;
            using var reply=new FocusReply();
            using var client=new HttpClient(reply);
            testCaptureTray=true;
            testCaptureOutput=_=>{ ++copies; return Task.CompletedTask; };
            testCaptureSource=(_,cancel)=>
            {
                cancel.ThrowIfCancellationRequested();
                ++frames;
                var frame=new SKBitmap(1200,800,SKColorType.Bgra8888,SKAlphaType.Premul);
                frame.Erase(frames==1?SKColors.Blue:SKColors.Green);
                return Task.FromResult<SKBitmap?>(frame);
            };
            ForegroundFullscreen.TestForegroundSource=()=>Handle(page)==CaptureFocus.GetActiveWindow()?Handle(page):0;
            async Task Wait(Func<bool> condition,string action)
            {
                try { await InkUndoCase.Until(condition,action,token); }
                catch (Exception ex)
                {
                    throw new IOException($"{id} {action}, active={CaptureFocus.GetActiveWindow()} focus={CaptureFocus.GetFocus()} "+
                        $"page={Handle(page)}/{page.IsActive}/{field.IsFocused} chat={questions?.IsActive} picker={Selector()?.IsActive} "+
                        $"lost={lost} captured={frames} pictures={reply.Pictures} busy={capturing} {questions?.CaptureTestStatus}",ex);
                }
            }
            async Task ActivateFixture(Window window,Control control)
            {
                CaptureFocus.SetActiveWindow(Handle(window));
                CaptureFocus.SetFocus(Handle(window));
                control.Focus();
                await Wait(()=>OwnsFocus(window) && control.IsFocused,"initial focus "+control.Name);
            }
            try
            {
                page.Show();
                await Wait(()=>Handle(page)!=0 && field.Bounds.Width>0,"map scroll source");
                await ActivateFixture(page,field);
                await Wait(()=>ForegroundFullscreen.KeepFocus()==passive,"client geometry");
                int before=lost;
                ShowQuestions();
                var chat=questions!;
                chat.SetupAskFocus(client);
                await Wait(()=>chat.IsVisible && chat.Draft.Bounds.Width>0,"map question");
                if (!passive)
                {
                    if (local) await ActivateFixture(chat,chat.SharedRules);
                    else await ActivateFixture(page,field);
                }
                else
                    Check(OwnsFocus(page) && lost==before && chat.PasteDraft.IsVisible && !chat.ShowActivated,
                        "F08-16 opening chat leaves the fullscreen scrolling window active");

                for (int i=1;i<=(passive?2:1);++i)
                {
                    if (local) InkUndoCase.KeyPress(chat.SharedRules,Key.F1);
                    else InvokeShortcut(0); // production F1 callback, no global registration
                    await Wait(()=>Selector() is {ClientSize.Width:>300} && frames==i,"F1 in question mode");
                    var host=Selector()!;
                    var picker=host.GetVisualDescendants().OfType<RegionPicker>().Single();
                    await Wait(()=>picker.Bounds.Width>0 && (passive ? !host.ShowActivated : OwnsFocus(host)),
                        "selector input state");
                    if (passive)
                        Check(OwnsFocus(page) && lost==before && !picker.Focusable && chat.IsVisible,
                            "F08-16 passive selector "+i+" preserves page focus");
                    picker.FinishAskFocus(passive);
                    await Wait(()=>!host.IsVisible && !capturing && chat.CaptureTestIdle,"F1 finish");
                    if (!passive)
                    {
                        await Wait(()=>local ? OwnsFocus(chat) && chat.SharedRules.IsFocused :
                            OwnsFocus(page) && field.IsFocused,"active HWND and original field after Esc");
                        Check(chat.CaptureTestStatus.Contains("已取消截图") && chat.Draft.Text=="草稿" &&
                            questions==chat && chat.IsVisible && !IsVisible && frames==1 && copies==0 &&
                            reply.Pictures==0 && reply.Followups==0,
                            "F08-14 "+id+" Esc returns native and editor focus without delivering a turn");
                    }
                    else Check(OwnsFocus(page) && lost==before && !chat.IsActive && !IsVisible &&
                        chat.Draft.Text=="草稿" && copies==0 && reply.Pictures==i && reply.Followups==0,
                        "F08-16 passive question "+i+" sent once without changing the active HWND");
                }
                if (!passive) continue;
                using var mouse=new Pointer(2721,PointerType.Mouse,true);
                async Task Wheel(ScrollViewer viewer,int delta,string label)
                {
                    var visual=viewer.GetPresentationSource()?.RootVisual ?? throw new IOException("No scroll surface");
                    var point=viewer.TranslatePoint(new Point(45,65),visual)!.Value;
                    var target=(Control)viewer.Content!;
                    double prior=viewer.Offset.Y;
                    target.RaiseEvent(new PointerWheelEventArgs(target,mouse,visual,point,1,new(),0,new Vector(0,delta)));
                    await Wait(()=>(viewer.Offset.Y-prior)*delta<0,label+" wheel at "+prior);
                    Check(OwnsFocus(page) && lost==before,"F08-16 "+label+" scrolls while the source keeps focus");
                }
                await Wheel(scroll,-2,"source");
                await Wait(()=>chat.Transcript.Offset.Y>0,"latest message scroll");
                await Wheel(chat.Transcript,2,"chat");
                await chat.FinishPassiveAsk(token);
                Check(OwnsFocus(page) && lost==before && reply.Pictures==2 && reply.Followups==1,
                    "F08-16 paste and send use the same conversation without focus loss");
                page.WindowState=WindowState.Normal;
                await Wait(()=>!ForegroundFullscreen.KeepFocus() && chat.Draft.Focusable && !chat.PasteDraft.IsVisible,
                    "leave fullscreen and restore keyboard eligibility");
                Check(OwnsFocus(page) && lost==before,"F08-16 exiting fullscreen does not activate chat by itself");
                await ActivateFixture(chat,chat.Draft);
                chat.Draft.RaiseEvent(new TextInputEventArgs { RoutedEvent=InputElement.TextInputEvent, Text="恢复输入" });
                Check(chat.Draft.Text=="恢复输入" && reply.Followups==1,"F08-16 explicit chat focus resumes text entry");
            }
            finally
            {
                pendingSelection?.Cancel();
                questions?.Close();
                page.Close();
                ForegroundFullscreen.TestForegroundSource=null;
                if (!capturing && Selector()==null)
                {
                    testCaptureSource=null;
                    testCaptureOutput=null;
                    testCaptureTray=null;
                }
            }
        }
    }
}

public partial class QuestionWindow
{
    internal void SetupAskFocus(HttpClient mock)
    {
        if (pending.Count!=0 || queue.Count!=0 || connection!=null) throw new IOException("Unclean chat fixture");
        captureTestTransport=mock;
        connection=ChatConnection.Create(OfflineQuestionUri,OfflineQuestionModel,"");
        Draft.Text="草稿";
    }

    internal async Task FinishPassiveAsk(CancellationToken token)
    {
        static void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Click(Connect);
        Check(!configuring && !OwnedWindows.Any(w=>w.IsVisible) && Status.Text!.Contains("退出全屏"),
            "F08-16 configuration is deferred while the source is fullscreen");
        Draft.SelectionStart=0;
        Draft.SelectionEnd=2;
        int reads=0;
        pasteFixture=(()=>{ ++reads; return Task.FromResult<string?>("追加追问"); },
            ()=>throw new IOException("Passive paste must request text first"));
        Click(PasteDraft);
        await InkUndoCase.Until(()=>!selecting,"passive paste",token);
        Check(reads==1 && Draft.Text=="草稿追加追问" && !Draft.Focusable && !Send.Focusable && pending.Count==0,
            "F08-16 passive text paste appends without replacing the selection");
        Click(Send);
        await InkUndoCase.Until(()=>CaptureTestIdle && history.Count==3,"passive send "+Status.Text,token);
    }
}

internal sealed partial class RegionPicker
{
    internal void FinishAskFocus(bool passiveSource)
    {
        recalled=new PixelRect(240,220,520,240);
        if (this.passive!=passiveSource || primary!=RegionAction.Ask || Child is not {IsVisible:true})
            throw new IOException("Expected an active F1 question selection");
        if (passiveSource) toolButtons[RegionAction.Ask].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        else InkUndoCase.KeyPress(this,Key.Escape);
    }
}
#endif
