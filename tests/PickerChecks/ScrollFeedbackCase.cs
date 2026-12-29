#if CLASSIC_NATIVE
using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckScrollFeedback(IClassicDesktopStyleApplicationLifetime app)
    {
        string[] all=["warning","recover"];
        var selected=Environment.GetEnvironmentVariable("FLYPIN_SCROLL_FEEDBACK")?.Split(',') ?? all;
        if (selected.Except(all).Any() || selected.Distinct().Count()!=selected.Length ||
            Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any() ||
            app.MainWindow!=this || IsVisible || canReactivate || registered.Count!=0 || tray!=null || source!=null)
            throw new IOException("Detached scroll feedback host required");
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(23));
        var token=deadline.Token;
        new LongCaptureSettings(LongIncludeCursor:false).Store(Portable.Data);
        foreach (var id in selected)
        {
            using var image=ScrollPattern(false,0);
            var session=new ScrollSession(image,false);
            var area=new PixelRect(0,0,1200,800);
            var region=new PixelRect(103,101,96,161);
            bool covered=false,timeout=false;
            int reads=0;
            var guard=new ScrollVisibility(region,_=>covered ? 2 : 1);
            covered=true;
            Task<SKBitmap?> Read(CancellationToken cancel)
            {
                cancel.ThrowIfCancellationRequested();
                reads++;
                if (timeout) throw new OperationCanceledException();
                return Task.FromResult<SKBitmap?>(ScrollPattern(false,40));
            }
            using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
            var run=ScrollToolbar.RunSession(session,area,region,area.Size,1,false,null,null,stop.Token,Read,guard:guard);
            var bar=app.Windows.Single(w=>w.Title=="FlyPin 滚动截图");
            try
            {
                T Find<T>(string name) where T:Control => bar.GetVisualDescendants().OfType<T>().Single(c=>c.Name==name);
                var dimensions=Find<TextBlock>("dimensions");
                var progress=Find<TextBlock>("progress");
                var warning=Find<Border>("scrollFeedback");
                var done=Find<Button>("done");
                var next=bar.GetVisualDescendants().OfType<Button>().Single(b=>(b.Content as string)=="下一帧");
                var existing=app.Windows.ToArray();
                static void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                void Advance() { if (next.IsVisible) Click(next); }
                Task Wait(Func<bool> ok,string title)=>InkUndoCase.Until(ok,"scroll "+id+" "+title,token);
                var duration=new Stopwatch();
                const string obstruction="目标被遮挡，请移开其他窗口后继续。";
                warning.PropertyChanged+=(_,e)=>
                {
                    if (e.Property!=Visual.IsVisibleProperty) return;
                    if (warning.IsVisible && progress.Text==obstruction) duration.Restart();
                    else if (duration.IsRunning) duration.Stop();
                };
                Advance();
                await Wait(()=>bar.IsVisible && warning.IsVisible && progress.Text==obstruction,"show warning");
                await Snap(bar,"scroll-"+id+"-blocked");
                var top=warning.TranslatePoint(default,bar) ?? throw new IOException("Warning detached");
                var size=dimensions.TranslatePoint(default,bar) ?? throw new IOException("Dimensions detached");
                Check(duration.IsRunning && dimensions.Text=="96 × 161" && reads==0 &&
                    AutomationProperties.GetHelpText(dimensions)==obstruction && ToolTip.GetTip(dimensions) as string==obstruction &&
                    warning.IsEffectivelyVisible && !warning.IsHitTestVisible && warning.Bounds.Height>=27 &&
                    (top.Y+warning.Bounds.Height<=size.Y+1 || top.Y>=size.Y+dimensions.Bounds.Height-1) &&
                    !bar.ShowActivated && !app.Windows.Except(existing).Any() && done.IsEnabled,
                    "F06-03 "+id+" dimensions and obstruction visible separately on passive toolbar, no new surface");
                if (id=="warning")
                {
                    // 5aa87bb LongWindow.cs:184–185. Repeated visibility polls
                    // during one obstruction must not extend the 2500 ms timer.
                    await Wait(()=>!warning.IsVisible,"2500ms warning expiry");
                    await Task.Delay(330,token);
                    Check(duration.ElapsedMilliseconds is >=2350 and <=3500 && !warning.IsVisible &&
                        dimensions.Text=="96 × 161" && AutomationProperties.GetHelpText(dimensions)==obstruction && reads==0,
                        $"F06-03 warning expired after {duration.ElapsedMilliseconds}ms, polling did not relaunch it");
                    await Snap(bar,"scroll-warning-expired");
                }
                else
                {
                    covered=false;
                    Advance();
                    await Wait(()=>bar.IsVisible && session.Length==201 && dimensions.Text=="96 × 201" &&
                        !warning.IsVisible,"successful recovery");
                    Check(duration.ElapsedMilliseconds<2350 && AutomationProperties.GetHelpText(dimensions)?.StartsWith("已拼接")==true,
                        "F06-03 matching frame withdraws warning immediately and updates dimensions");
                    await Snap(bar,"scroll-feedback-resumed");
                    timeout=true;
                    Advance();
                    await Wait(()=>bar.IsVisible && warning.IsVisible && progress.Text?.Contains("超时")==true,"timeout");
                    Check(dimensions.Text=="96 × 201" && !app.Windows.Except(existing).Any(),
                        "F06-03 a new timeout can be shown without overwriting the new size");
                }
                Click(done);
                using var final=await run.WaitAsync(token);
                using var expected=ScrollPattern(false,0,id=="warning" ? 161 : 201);
                Check(!bar.IsVisible && !warning.IsVisible && string.IsNullOrEmpty(progress.Text) &&
                    SameScrollPixels(final,expected),"F06-03 "+id+" close releases notice and preserves every output pixel");
            }
            finally
            {
                if (bar.IsVisible) bar.Close();
                if (!run.IsCompleted) { stop.Cancel(); using var unused=await run.WaitAsync(token); }
            }
        }
    }
}
#endif
