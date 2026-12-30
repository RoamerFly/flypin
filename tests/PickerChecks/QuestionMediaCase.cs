#if CLASSIC_NATIVE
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
    private Action<RegionAction,PixelRect>? testMediaSelection;

    internal async Task CheckQuestionMedia(IClassicDesktopStyleApplicationLifetime app)
    {
        if (testCaptureSource!=null || ScrollToolbar.SyntheticScrollFrame!=null || source!=null ||
            IsVisible || registered.Count!=0 || tray!=null || canReactivate || questions!=null ||
            Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Detached question media profile required");
        string[] all=["long-key","long-click","record-key","record-click"];
        var routes=Environment.GetEnvironmentVariable("FLYPIN_QUESTION_MEDIA")?.Split(',') ?? all;
        if (routes.Length==0 || routes.Except([..all,"plain-key","plain-click","legacy-horizontal"]).Any() ||
            routes.Distinct().Count()!=routes.Length)
            throw new IOException("Unknown media route");
        bool legacy=routes.Contains("legacy-horizontal");
        if (legacy)
        {
            if (routes.Length!=1) throw new IOException("Requires fresh preferences");
            ProfileTestDesktop.RequireProfileDesktop();
            File.WriteAllText(Path.Combine(Portable.Data,"settings.xml"),
                "<Preferences><LongHorizontal>true</LongHorizontal><LongIncludeCursor>false</LongIncludeCursor></Preferences>");
            routes=["plain-key"];
        }
        int frames=0,copies=0;
        var recorder=new List<(RegionAction,PixelRect)>();
        using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var responder=new CaptureResponder();
        using var client=new HttpClient(responder);
        testCaptureTray=true;
        testCaptureOutput=bytes=>{ copies++; return Task.CompletedTask; };
        testMediaSelection=(action,box)=>recorder.Add((action,box));
        testCaptureSource=(_,token)=>{
            token.ThrowIfCancellationRequested();
            frames++;
            var image=new SKBitmap(1200,800);
            image.Erase(SKColors.Teal);
            return Task.FromResult<SKBitmap?>(image);
        };
        ScrollToolbar.SyntheticScrollFrame=token=>{
            token.ThrowIfCancellationRequested();
            var sample=new SKBitmap(520,240);
            sample.Erase(SKColors.Teal);
            return Task.FromResult<SKBitmap?>(sample);
        };
        Window? Find(string title)=>app.Windows.FirstOrDefault(w=>w.IsVisible && w.Title==title);
        Task Until(Func<bool> ok,string message)=>InkUndoCase.Until(ok,message,cancel.Token);
        try
        {
            WindowSharing.IsChecked=false;
            // The ordinary F1 handler diverts to CaptureNext when chat is visible.
            // Exercise it before any question window or attachment exists.
            foreach (var route in routes.Where(r=>r is "plain-key" or "plain-click"))
            {
                string label=legacy ? "F01-29 legacy horizontal" : "F06-01 "+route;
                int calls=frames;
                InvokeShortcut(0); // same handler as F1, no native registration
                await Until(()=>Find("选择截图区域")?.ClientSize.Width>300,label+" ordinary F1 picker");
                var host=Find("选择截图区域")!;
                await Task.Delay(120,cancel.Token);
                var picker=host.GetVisualDescendants().OfType<RegionPicker>().Single();
                picker.CompleteQuestionSelection(host,route);
                await Until(()=>Find("FlyPin 滚动截图")?.ClientSize.Width>100,label+" long toolbar");
                var bar=Find("FlyPin 滚动截图")!;
                if (legacy)
                {
                    var axis=bar.GetVisualDescendants().OfType<ComboBox>().Single(t=>t.Name=="direction");
                    Check(axis.IsVisible && axis.SelectedIndex==1 && (string?)axis.SelectedItem=="水平",
                        label+" old LongHorizontal=true, first L opens with 水平 selected");
                }
                var dimensions=bar.GetVisualDescendants().OfType<TextBlock>().Single(t=>t.Name=="dimensions");
                Check(!host.IsVisible && !IsVisible && questions==null && scrollController!=null &&
                    dimensions.Text=="520 × 240" && frames==calls+1 && recorder.Count==0,
                    label+" single frame to original-size long control without a question or recording");
                bar.RaiseEvent(new KeyEventArgs { RoutedEvent=KeyDownEvent,Key=Key.Escape });
                await Until(()=>!capturing && scrollController==null && !bar.IsVisible,label+" Escape");
                Check(Find("选择截图区域")==null && Find("FlyPin 滚动截图")==null && !IsVisible &&
                    questions==null && source==null && pinEditor==null && frames==calls+1 &&
                    recorder.Count==0 && copies==0 && registered.Count==0 && responder.Images.Count==0,
                    label+" Escape exits without reacquiring, recording, copying, opening a document or chat");
            }
            routes=routes.Where(all.Contains).ToArray();
            if (routes.Length==0) return;
            var image=new SKBitmap(138,91);
            image.Erase(SKColors.Orange);
            SetSource(image);
            workbenchNote!.Text="保留工作台文字";
            ShowQuestions();
            var chat=questions!;
            var draft=chat.PrepareCaptureDraft(client);
            foreach(var route in routes)
            {
                bool recording=route.StartsWith("record-",StringComparison.Ordinal);
                var label=(recording ? "F09-03 " : "F06-01 ") + route;
                int calls=frames,requests=recorder.Count;
                chat.CaptureNext();
                await Until(()=>Find("选择截图区域")?.ClientSize.Width>300,label+" picker "+chat.CaptureTestStatus);
                var host=Find("选择截图区域")!;
                await Task.Delay(120,cancel.Token);
                var picker=host.GetVisualDescendants().OfType<RegionPicker>().Single();
                picker.CompleteQuestionSelection(host,route);
                if (!recording)
                {
                    await Until(()=>Find("FlyPin 滚动截图") is { } win && win.ClientSize.Width>100,label+" long toolbar");
                    var bar=Find("FlyPin 滚动截图")!;
                    var dimensions=bar.GetVisualDescendants().OfType<TextBlock>().Single(t=>t.Name=="dimensions");
                    Check(!host.IsVisible && chat.IsVisible && !IsVisible && scrollController!=null &&
                          dimensions.Text=="520 × 240" && recorder.Count==requests,label+" original selection in long control");
                    bar.RaiseEvent(new KeyEventArgs { RoutedEvent=KeyDownEvent,Key=Key.Escape });
                }
                await Until(()=>chat.CaptureTestIdle && !capturing,label+" complete");
                Check(frames==calls+1 && recorder.Count==requests+(recording?1:0) &&
                    (!recording || recorder[^1]==(RegionAction.Record,new PixelRect(240,220,520,240))) &&
                    scrollController==null && Find("FlyPin 滚动截图")==null && copies==0 &&
                    responder.Images.Count==0 && questions==chat && chat.IsVisible &&
                    chat.CaptureTestStatus=="已返回问答，草稿已保留。" && chat.CaptureDraftIntact(draft,0) &&
                    !IsVisible && source==image && workbenchNote.Text=="保留工作台文字" && pinEditor==null,
                    label+" only requested action, pending image, conversation and document preserved, "+chat.CaptureTestStatus);
            }
        }
        finally
        {
            pendingSelection?.Cancel();
            Find("FlyPin 滚动截图")?.Close();
            questions?.Close();
            ScrollToolbar.SyntheticScrollFrame=null;
            testCaptureSource=null;
            testCaptureOutput=null;
            testMediaSelection=null;
            testCaptureTray=null;
        }
    }
}
#endif
