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
    // A private desktop has no foreground input desktop. Activate only a
    // window on this test's UI thread and verify its actual native state.
    private static class CaptureFocus
    {
        [System.Runtime.InteropServices.DllImport("user32")] internal static extern nint SetActiveWindow(nint hwnd);
        [System.Runtime.InteropServices.DllImport("user32")] internal static extern nint GetActiveWindow();
        [System.Runtime.InteropServices.DllImport("user32")] internal static extern nint SetFocus(nint hwnd);
        [System.Runtime.InteropServices.DllImport("user32")] internal static extern nint GetFocus();
    }

    private sealed class CaptureResponder : HttpMessageHandler
    {
        internal readonly List<byte[]> Images = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(stop));
            var last = body.RootElement.GetProperty("messages").EnumerateArray().Last();
            var parts = last.GetProperty("content").EnumerateArray().ToArray();
            if (last.GetProperty("role").GetString()!="user" || parts.Length!=2 ||
                parts[0].GetProperty("text").GetString()!="请回答这张截图中的问题。")
                throw new InvalidDataException("Unexpected draft in capture request");
            var url = parts[1].GetProperty("image_url").GetProperty("url").GetString()!;
            Images.Add(Convert.FromBase64String(url[(url.IndexOf(',')+1)..]));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content=new StringContent(
                """{"choices":[{"message":{"content":"ok"},"finish_reason":"stop"}]}""",Encoding.UTF8,"application/json") };
        }
    }

    internal async Task CheckQuestionCapture(IClassicDesktopStyleApplicationLifetime app)
    {
        if (Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") || canReactivate || tray!=null ||
            registered.Count!=0 || questions!=null || LanguageService.Vision!=null)
            throw new IOException("Question capture requires a detached desktop and new data directory");
        var origin = new Window { Title="FlyPin test origin", Width=480, Height=300, Topmost=true };
        using var responder = new CaptureResponder();
        using var client = new HttpClient(responder);
        int calls=0;
        var copies = new List<byte[]>();
        testCaptureTray=true;
        testCaptureOutput=png=>{ copies.Add(png); return Task.CompletedTask; };
        testCaptureSource=(_,cancel)=>
        {
            cancel.ThrowIfCancellationRequested();
            var frame = new SKBitmap(1200,800,SKColorType.Bgra8888,SKAlphaType.Premul);
            frame.Erase(new SKColor((byte)(60+ ++calls),74,98));
            return Task.FromResult<SKBitmap?>(frame);
        };
        try
        {
            var draft = new SKBitmap(137,91);
            draft.Erase(SKColors.IndianRed);
            SetSource(draft);
            var document=source;
            workbenchNote!.Text="工作台保留草稿";
            origin.Show();
            ShowQuestions();
            var chat=questions!;
            var attachment=chat.PrepareCaptureDraft(client);
            async Task Until(Func<bool> ready,string error)
            {
                for (int n=0;n<160 && !ready();n++) await Task.Delay(20);
                if (!ready()) throw new IOException(error+" "+chat.CaptureTestStatus);
            }
            string[] steps=["visible-enter","visible-ask","visible-copy","visible-cancel",
                            "active-enter","active-ask","active-copy","active-cancel"];
            string[] only=Environment.GetEnvironmentVariable("FLYPIN_QUESTION_CAPTURE_STEPS")?.Split(',') ?? steps;
            if (only.Length==0 || only.Except(steps).Any()) throw new IOException("Unknown question capture step");
            foreach (string step in only)
            {
                bool active=step.StartsWith("active-",StringComparison.Ordinal);
                var route=step.Split('-')[1];
                var label="F01-26 "+step;
                int asks=responder.Images.Count, copied=copies.Count, frames=calls;
                await Task.Delay(120); // let Opened and any deferred draft focus finish
                Window target=active ? chat : origin;
                target.Activate();
                if (DesktopCapture.UsesPortal && !target.IsActive)
                {
                    // Weston grants keyboard focus on map. xdg-activation is
                    // deliberately unavailable without a recent input serial.
                    target.Hide();
                    await Task.Delay(60);
                    target.Show();
                }
                var handle=target.TryGetPlatformHandle()?.Handle ?? 0;
                if (OperatingSystem.IsWindows() && handle!=0)
                {
                    CaptureFocus.SetActiveWindow(handle);
                    CaptureFocus.SetFocus(handle);
                }
                await Task.Delay(50);
                bool NativeFocus()=>!OperatingSystem.IsWindows() || handle!=0 &&
                    CaptureFocus.GetActiveWindow()==handle && CaptureFocus.GetFocus()==handle;
                await Until(()=>chat.IsVisible && chat.IsActive==active && target.IsActive && NativeFocus(),
                    label+" focus chat="+chat.IsActive+" origin="+origin.IsActive+" native="+NativeFocus());
                Check(chat.IsActive==active && target.IsActive && NativeFocus(),label+" activation before capture");
                if (active) chat.RaiseEvent(new KeyEventArgs { RoutedEvent=KeyDownEvent, Key=Key.F1 });
                else ActivateDesktop(DesktopAction.Capture);
                Window? Selector()=>app.Windows.FirstOrDefault(w=>w.IsVisible && w.Title=="选择截图区域");
                await Until(()=>Selector()?.ClientSize.Width>=300,label+" picker");
                var host=Selector()!;
                await Task.Delay(100);
                var picker=host.GetVisualDescendants().OfType<RegionPicker>().Single();
                Check(!IsVisible && chat.IsVisible && calls==frames+1,label+" chat stays visible during selection");
                var preview=picker.CompleteQuestionSelection(host,route);
                await Until(()=>!host.IsVisible && !capturing && chat.CaptureTestIdle,label+" completion");
                bool ask=route is "enter" or "ask";
                Check(responder.Images.Count==asks+(ask?1:0) && copies.Count==copied+(route=="copy"?1:0),
                    label+" single destination");
                Check(questions==chat && chat.IsVisible && chat.CaptureDraftIntact(attachment,responder.Images.Count) &&
                    !IsVisible && source==document && workbenchNote.Text=="工作台保留草稿" && pinEditor==null,
                    label+" same conversation, drafts and pending image");
                if (route=="copy") Check(chat.CaptureTestStatus.Contains("已复制截图"),label+" copy status");
                if (route=="cancel") continue;
                using var actual=SKBitmap.Decode(ask?responder.Images.Last():copies.Last());
                Check(actual is { Width:520,Height:240 } && actual.GetPixel(0,0)==new SKColor((byte)(60+calls),74,98) &&
                    actual.Pixels.SequenceEqual(preview) && preview.Any(p=>p!=preview[0]),label+" exact marked selection");
            }
        }
        finally
        {
            pendingSelection?.Cancel();
            questions?.Close();
            origin.Close();
            testCaptureSource=null;
            testCaptureOutput=null;
            testCaptureTray=null;
        }
    }
}

public partial class QuestionWindow
{
    internal object PrepareCaptureDraft(HttpClient fake)
    {
        captureTestTransport=fake;
        connection=ChatConnection.Create("http://127.0.0.1:1/fixture","mock","");
        Draft.Text="仅留在问答框中的草稿";
        return pending.Single().Data;
    }

    internal bool CaptureTestIdle => !selecting && running==null && queue.Count==0;
    internal string CaptureTestStatus => Status.Text ?? "";
    internal bool CaptureDraftIntact(object attachment,int turns) => Draft.Text=="仅留在问答框中的草稿" &&
        pending.Count==1 && ReferenceEquals(attachment,pending[0].Data) && Attachments.Children.Count==1 &&
        history.Count==turns;
}

internal sealed partial class RegionPicker
{
    internal SKColor[] CompleteQuestionSelection(Window host,string route,PixelRect? target=null)
    {
        var root=this.GetPresentationSource()?.RootVisual ?? throw new IOException("No selector root");
        using var pointer=new Pointer(597,PointerType.Mouse,true);
        void Drag(int x,int y,int x2,int y2)
        {
            var area=ContentRect();
            Point At(int u,int v)=>this.TranslatePoint(new Point(area.X+area.Width*u/selectionSize.Width,
                area.Y+area.Height*v/selectionSize.Height),root) ?? throw new IOException("No root");
            var a=At(x,y);
            var b=At(x2,y2);
            RaiseEvent(new PointerPressedEventArgs(this,pointer,root,a,1,
                new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),0,1));
            RaiseEvent(new PointerEventArgs(PointerMovedEvent,this,pointer,root,b,2,
                new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.Other),0));
            RaiseEvent(new PointerReleasedEventArgs(this,pointer,root,b,3,
                new(0,PointerUpdateKind.LeftButtonReleased),0,MouseButton.Left));
        }
        var box=target ?? new PixelRect(240,220,520,240);
        Drag(box.X,box.Y,box.Right,box.Bottom);
        host.UpdateLayout();
        bool plainRecord=route is "plain-record-key" or "plain-record-click";
        bool plain=plainRecord || route is "plain-key" or "plain-click";
        if (plain)
        {
            var expected=plainRecord?RegionAction.Record:RegionAction.Scroll;
            string label=(plainRecord?"F09-03 ":"F06-01 ")+route;
            Check(primary==RegionAction.Copy && depth==0 && !Browsing && shape==null &&
                host.IsVisible && recalled==box && Child is { IsVisible:true } && OpenMenu==null &&
                toolButtons.TryGetValue(expected,out var media) && media.IsEffectivelyVisible &&
                media.Bounds.Width>0 && media.IsEffectivelyEnabled && TopLevel.GetTopLevel(media)==host,
                label+" F1 release shows "+(plainRecord?"recording":"long capture")+" on the first-level rectangular selection");
            var dispatch=regionAction ?? throw new IOException("No ordinary selection dispatcher");
            regionAction=action=>{
                Check(action==expected && recalled==box,
                    label+" dispatches "+(plainRecord?"recording":"long capture")+" at "+box);
                dispatch(action);
            };
        }
        else Check(primary==RegionAction.Ask && recalled==box && Child is { IsVisible:true } &&
            toolButtons.ContainsKey(RegionAction.Ask),"F01-26 ordinary release offers Ask as default");
        if (plain || route is "long-key" or "long-click" or "record-key" or "record-click")
        {
            bool record=plainRecord || route.StartsWith("record-",StringComparison.Ordinal);
            var button=toolButtons[record?RegionAction.Record:RegionAction.Scroll];
            if (!button.IsVisible || !button.IsEffectivelyEnabled || TopLevel.GetTopLevel(button)!=host)
                throw new IOException("Missing media command in regular toolbar: "+route);
            if (route.EndsWith("-key",StringComparison.Ordinal))
                RaiseEvent(new KeyEventArgs { RoutedEvent=KeyDownEvent,Key=record?Key.G:Key.L });
            else button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            return [];
        }
        if (route=="cancel")
        {
            RaiseEvent(new KeyEventArgs { RoutedEvent=KeyDownEvent,Key=Key.Escape });
            return [];
        }
        toolButtons[RegionAction.Arrow].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Drag(300,340,700,340);
        using var preview=ReadSelection(box);
        var pixels=preview.Pixels;
        if (route=="ask") toolButtons[RegionAction.Ask].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        else RaiseEvent(new KeyEventArgs { RoutedEvent=KeyDownEvent,Key=route=="copy"?Key.C:Key.Enter,
            KeyModifiers=route=="copy"?KeyModifiers.Control:0 });
        return pixels;
    }
}
#endif
