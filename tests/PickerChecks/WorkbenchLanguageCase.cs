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
using FlyPin.Core;
using Avalonia.Media;
using Avalonia.Layout;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private sealed class VisionProbe(string answer) : HttpMessageHandler
    {
        internal int Requests;
        internal string Prompt="";
        internal bool Address, Image;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            ++Requests;
            using var body=JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Address=request.RequestUri?.Host=="new.invalid" && request.Headers.Authorization==null &&
                body.RootElement.GetProperty("model").GetString()=="paper";
            var parts=body.RootElement.GetProperty("messages")[0].GetProperty("content");
            Prompt=parts[0].GetProperty("text").GetString()!;
            var uri=parts[1].GetProperty("image_url").GetProperty("url").GetString()!;
            using var bitmap=SKBitmap.Decode(Convert.FromBase64String(uri[ChatImage.Prefix.Length..]));
            Image=bitmap.Width==480 && bitmap.Height==230 && bitmap.GetPixel(4,4)==SKColors.White &&
                bitmap.GetPixel(476,225)==SKColors.Blue;
            string json=JsonSerializer.Serialize(new { choices=new[]{new{ message=new{ content=answer },finish_reason="stop" }} });
            return new HttpResponseMessage(HttpStatusCode.OK) { Content=new StringContent(json,Encoding.UTF8,"application/json") };
        }
    }

    internal async Task CheckWorkbenchLanguage(IClassicDesktopStyleApplicationLifetime app)
    {
        if (!workbench || IsVisible || canReactivate || tray!=null || source!=null ||
            Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data"))
            throw new IOException("Detached workbench required");
        string[] names=["translation","formula","layout","drag","look"];
        var selected=Environment.GetEnvironmentVariable("FLYPIN_WORKBENCH_LANGUAGE")?.Split(',') ?? names;
        if (selected.Except(names).Any() || selected.Distinct().Count()!=selected.Length)
            throw new IOException("Unknown language case");
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(24));
        var token=stop.Token;
        Task Wait(Func<bool> ready,string stage)=>InkUndoCase.Until(ready,stage,token);
        var previous=LanguageService.Current;
        var vision=LanguageService.Vision;
        var fullscreen=translationFullscreen;
        translationFullscreen=()=>false;
        var provider=new TextFixtures.Provider();
        using var offline=new HttpClient(provider);
        LanguageService.Current=new LanguageService(false,3,"offline","mock") { Transport=offline };
        LanguageService.Vision=ChatConnection.Create("https://mock.invalid/chat/completions","paper","local-sample");
        try
        {
            foreach (string route in selected)
            {
                if (route=="look")
                {
                    LanguageService.Vision=null;
                    foreach (var task in new[]{LanguageTask.Formula,LanguageTask.Overlay})
                    {
                        var page=new LanguageWindow("",()=>new SKBitmap(380,220),this,initialMode:task);
                        try
                        {
                            page.Show();
                            await page.CheckCommandStyle(task==LanguageTask.Formula);
                        }
                        finally { page.Close(); }
                    }
                    LanguageService.Vision=ChatConnection.Create("https://mock.invalid/chat/completions","paper","local-sample");
                    continue;
                }
                int calls=provider.Targets.Count;
                bool layout=route=="layout";
                var sample=new SKBitmap(480,230,SKColorType.Bgra8888,SKAlphaType.Premul);
                using (var canvas=new SKCanvas(sample))
                using (var font=new SKFont(SKTypeface.Default,25))
                using (var paint=new SKPaint { Color=SKColors.Black, IsAntialias=true })
                {
                    canvas.Clear(SKColors.White);
                    void Line(string text,int x,int y)=>canvas.DrawText(text,x,y,SKTextAlign.Left,font,paint);
                    if (layout)
                    {
                        Line("Morning",24,52); Line("09:00  Review",24,102);
                        Line("Afternoon",250,52); Line("14:00  Export",250,102);
                    }
                    else Line("f(x) = (x + 1) / 2",50,104);
                }
                sample.SetPixel(476,225,SKColors.Blue);
                SetSource(sample);
                workbenchNote!.Text="待处理";
                if (route=="drag")
                {
                    Hide();
                    await TranslateSelection(sample,null,new PixelRect(120,140,480,230)).WaitAsync(token);
                    await Wait(()=>pins.Count==1 && pins.Single().IsVisible && pins.Single().ClientSize.Width>100,"translation card");
                    var pin=pins.Single();
                    Check(pin.SessionOwner==this && pin.Owner==null && pin.Topmost && pin.Translation?.Contains("Alpha ja")==true &&
                        provider.Targets.Count==calls+1 && !IsVisible,"F08-01 translated pin ready for independent movement");
                    pin.CheckTranslationMove();
                    pin.ExitSession(false);
                    continue;
                }
                Show(); Activate();
                await Wait(()=>IsVisible && IsEnabled && Save.IsEnabled,"workbench ready");
                UpdateLayout();
                bool translation=route=="translation";
                var entry=this.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string==
                    (translation?"翻译图片":"公式 / 版面"));
                if (!entry.IsEffectivelyVisible || !entry.IsEffectivelyEnabled) throw new IOException("Missing workbench command");
                entry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                LanguageWindow? Dialog()=>app.Windows.OfType<LanguageWindow>().SingleOrDefault(w=>w.IsVisible && w.ClientSize.Width>100);
                await Wait(()=>Dialog()!=null,"language dialog");
                var dialog=Dialog()!;
                var response=layout?"# Morning\n09:00  Review\n\n# Afternoon\n14:00  Export":@"f(x)=\frac{x+1}{2}";
                var probe=new VisionProbe(response);
                using var client=new HttpClient(probe);
                dialog.TestVisionTransport=client;
                dialog.UpdateLayout();
                Check(dialog.Owner==this && provider.Targets.Count==calls && probe.Requests==0 && pinEditor==null,
                    "F08-04 "+route+" opens its own modal without submission or save");
                await dialog.VerifyLanguagePage(route,probeCount:()=>probe.Requests,response,token);
                if (!translation)
                    Check(probe.Requests==1 && probe.Image && probe.Address &&
                        probe.Prompt.Contains(layout?"Markdown":"LaTeX"),"F08-09 "+route+" one explicit request to edited address, original pixels, matching task and no prior key");
                dialog.Close();
                await Wait(()=>!imageLanguageOpen && IsEnabled,"return from "+route);
                Check(source==sample && workbenchNote.Text=="待处理" && provider.Targets.Count==calls,
                    "F08-04 "+route+" returned to same draft without translation dispatch");
            }
        }
        finally
        {
            foreach (var dialog in app.Windows.OfType<LanguageWindow>().ToArray()) dialog.Close();
            foreach (var pin in pins.ToArray()) pin.ExitSession(false);
            LanguageService.Current=previous;
            LanguageService.Vision=vision;
            translationFullscreen=fullscreen;
        }
    }
}

internal sealed partial class LanguageWindow
{
    internal async Task CheckCommandStyle(bool vision)
    {
        await Snap(this,vision?"vision-start":"language-start");
        var commands=this.GetVisualDescendants().OfType<Button>()
            .Where(b=>b==submit || b==copy || b.Name is "readTranslation" or "saveOverlay").ToArray();
        Check(commands.Length==(vision?2:4) && commands.All(b=>b.VerticalContentAlignment==VerticalAlignment.Center &&
            b.HorizontalContentAlignment==HorizontalAlignment.Center) && submit.Background is ISolidColorBrush brush &&
            brush.Color==Color.Parse(ActualThemeVariant==Avalonia.Styling.ThemeVariant.Dark?"#7CEEC0":"#14684F"),
            "F08-04 centered original command row and theme accent "+Title);
        if (vision)
            Check(endpoint.Text=="http://127.0.0.1:1234/v1/chat/completions" &&
                string.IsNullOrEmpty(secret.Text) && string.IsNullOrEmpty(model.Text) && active==null,
                "F08-09 original local endpoint, blank model and key, no request on opening");
    }

    internal HttpClient? TestVisionTransport;
    private Func<string,Task>? TestResultOutput;

    internal async Task VerifyLanguagePage(string route,Func<int> probeCount,string answer,CancellationToken token)
    {
        bool Size(double w,double h)=>Math.Abs(ClientSize.Width-w)*RenderScaling<=1 &&
            Math.Abs(ClientSize.Height-h)*RenderScaling<=1;
        if (route=="translation")
        {
            var layer=this.GetVisualDescendants().OfType<ComboBox>().Single(c=>c.Name=="translationLayer");
            var preview=this.GetVisualDescendants().OfType<Image>().Single(c=>c.Name=="translationPreview");
            Check(Title=="翻译" && Size(810,465+41) && language.SelectedIndex==3 && layer.SelectedIndex==0 &&
                !layer.IsEnabled && preview.Source!=null && result.IsReadOnly && result.Text!.StartsWith("选择目标语言") &&
                submit.Content as string=="开始翻译" && !copy.IsEnabled && !saveOverlay.IsEnabled &&
                !this.GetVisualDescendants().Contains(mode),
                $"F08-04 translation landing page, original preview, default language and separate result, size {ClientSize}");
            await Snap(this,"translation-start");
            return;
        }
        Check(Title=="视觉识别" && Size(630,480+41) && mode.SelectedIndex==0 &&
            mode.Items.Cast<string>().SequenceEqual(["数学公式 → LaTeX","版面 → Markdown"]) &&
            endpoint.Text=="https://mock.invalid/chat/completions" && secret.Text=="local-sample" && model.Text=="paper" &&
            submit.Content as string=="发送截图并识别" && copy.Content as string=="复制结果" && !copy.IsEnabled &&
            !result.IsReadOnly && result.Text=="确认地址后点击发送。接收方将获得当前截图。" && !this.GetVisualDescendants().Contains(language),
            $"F08-04 {route} dedicated two-task vision page with address and explicit notice, size {ClientSize}");
        string? copied=null;
        TestResultOutput=value=>{ copied=value; return Task.CompletedTask; };
        if (route=="layout") mode.SelectedIndex=1;
        endpoint.Text="https://new.invalid/chat/completions";
        await Snap(this,"vision-"+route);
        Check(probeCount()==0 && string.IsNullOrEmpty(secret.Text),"F08-09 "+route+" task and address changes send nothing and clear key");
        submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await InkUndoCase.Until(()=>active==null,route+" request",token);
        Check(result.Text==answer && copy.IsEnabled && submit.IsEnabled,"F08-09 "+route+" completed: "+result.Text);
        copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(copied==answer,"F08-09 "+route+" full result delivered to internal copy sink");
    }
}

internal sealed partial class PinWindow
{
    private Action<PointerPressedEventArgs>? TestMoveRequest;

    internal void CheckTranslationMove()
    {
        var target=((Border)Content!).Child!;
        using var pointer=new Pointer(932,PointerType.Mouse,true);
        int count=0;
        Point from=new(64,45),to=new(100,70);
        TestMoveRequest=e=>
        {
            if (e.Pointer==pointer && e.GetPosition(this)==from && e.ClickCount==1) count++;
            e.Handled=true;
        };
        try
        {
            target.RaiseEvent(new PointerPressedEventArgs(target,pointer,this,from,1,
                new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),0,1));
            target.RaiseEvent(new PointerEventArgs(PointerMovedEvent,target,pointer,this,to,2,
                new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.Other),0));
            target.RaiseEvent(new PointerReleasedEventArgs(target,pointer,this,to,3,
                new(0,PointerUpdateKind.LeftButtonReleased),0,MouseButton.Left));
            Check(count==1 && !locked && resizing==null && pointer.Captured==null && IsVisible && Topmost,
                "F08-01 translated card center passes a single drag request to the test window manager, no resize or close");
        }
        finally { TestMoveRequest=null; }
    }
}
