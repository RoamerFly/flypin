#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using System.Diagnostics;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckX11Bar(IClassicDesktopStyleApplicationLifetime app)
    {
        RequirePinXvfb();
        string mode = Environment.GetEnvironmentVariable("FLYPIN_X11_BAR") ?? "";
        bool narrow = mode=="narrow", compact = mode!="normal";
        bool quickBoard = Environment.GetEnvironmentVariable("FLYPIN_X_QUICK_BOARD")=="1";
        if (quickBoard && compact) throw new IOException("Expected origin-x-bar-normal");
        var screen = DesktopCapture.Displays(Screens,false).Areas.Single();
        if (mode is not ("normal" or "full" or "narrow") || app.MainWindow!=this || IsVisible ||
            !RecordingHost.LocalX11 || DesktopCapture.UsesPortal ||
            screen!=(narrow ? new PixelRect(0,0,390,700) : new PixelRect(0,0,1600,1000)))
            throw new IOException("Unexpected recording desktop: "+screen);
        bool trayPause = Environment.GetEnvironmentVariable("FLYPIN_X11_TRAY_PAUSE")=="1";
        if (trayPause)
        {
            if (mode!="full" || tray!=null) throw new IOException("Expected a fresh fullscreen X11 seat");
            InstallTray();
            if (tray==null) throw new IOException("Unable to register the X11 recording tray");
        }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(29));
        var token = timeout.Token;
        // 300 px on either side, 100 above and 250 below. The 446x192 bar
        // fits below the crop, but no side can hold a live annotation board.
        bool inkResume=Environment.GetEnvironmentVariable("FLYPIN_X_INK_RESUME")=="1";
        var area = inkResume ? new PixelRect(50,60,520,256) : quickBoard ? new PixelRect(300,100,1000,650) :
            mode=="full" ? screen : new PixelRect(50,60,narrow ? 260 : 320,128);
        var movie = Path.Combine(Root,"toolbar.mp4");
        var page = new Window { Title="FlyPin Xvfb background", WindowDecorations=WindowDecorations.None,
            WindowStartupLocation=WindowStartupLocation.Manual, Position=screen.Position,
            Width=screen.Width, Height=screen.Height, Background=Brushes.Blue };
        page.Show();
        try
        {
            await Task.Delay(400,token);
            var preview = await DesktopCapture.Grab(screen,false,token) ?? throw new IOException("Missing desktop");
            var run = RecordingToolbar.Run(this,screen,area,1,Root,null,preview,false);
            Window? bar = null;
            string State() => bar?.GetVisualDescendants().OfType<TextBlock>()
                .FirstOrDefault(c=>c.Name=="recordingStatus")?.Text?.Replace(" ","") ?? "";
            async Task Until(Func<bool> ready,string step)
            {
                while (!ready())
                {
                    if (run.IsCompleted) throw new IOException(step+": early finish "+await run);
                    if (token.IsCancellationRequested) throw new IOException(step+" "+State()+" "+Message.Text);
                    await Task.Delay(40);
                }
            }
            T? Visible<T>() where T:Window => app.Windows.OfType<T>().SingleOrDefault(w=>w.IsVisible);
            await Until(()=>Visible<RecordingOptions>()?.ClientSize.Width>0,"options");
            var dialog = Visible<RecordingOptions>()!;
            dialog.UpdateLayout();
            T Field<T>(string name) where T:Control => dialog.GetVisualDescendants().OfType<T>().Single(c=>c.Name==name);
            if (quickBoard) dialog.ChooseQuickPath=()=>Task.FromResult<string?>(movie);
            Field<CheckBox>("quick").IsChecked=quickBoard;
            Field<CheckBox>("inputCues").IsChecked=false;
            var notice=Field<TextBlock>("deviceNotice").Text ?? "";
            Check(dialog.Source==0 && dialog.Camera==null && Field<Button>("start").IsEffectivelyEnabled,
                $"F09-09 {mode} silent start {screen} {notice}");
            Field<Button>("start").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            string title=quickBoard ? "FlyPin · 快速 MP4" : "FlyPin · 录屏";
            await Until(()=> (bar=app.Windows.FirstOrDefault(w=>w.Title==title))!=null,"controller");
            Button? ButtonFor(string caption)=>bar!.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(b=>b.Content as string==caption && b.IsEffectivelyVisible && b.IsEffectivelyEnabled);
            void Press(string caption)
            {
                var button=ButtonFor(caption) ?? throw new IOException("Missing "+caption+" in "+State());
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            void Geometry(string caption)
            {
                if (inkResume) Check(true,RecordingBarLayout.Verify(bar!,caption));
                var box=new PixelRect(bar!.Position,PixelSize.FromSize(bar.ClientSize,bar.RenderScaling));
                Check(bar.IsVisible && bar.Topmost && screen.Intersect(box)==box &&
                    box.Size==(narrow ? new PixelSize(390,167) : new PixelSize(446,192)) &&
                    (compact || !box.Intersects(area)) && State().Contains($"{area.Width}×{area.Height}") &&
                    ButtonFor(caption)!=null && ButtonFor("重录")!=null && ButtonFor("停止并剪辑")!=null &&
                    ButtonFor("画笔")!=null && ButtonFor("箭头")!=null && ButtonFor("操作桌面")!=null,
                    $"F09-09 {mode} {caption} {State()} {box}");
            }
            if (quickBoard)
            {
                const string stop="停止并保存";
                async Task NativeClick(string caption)
                {
                    var button=ButtonFor(caption) ?? throw new IOException("Missing "+caption+" in "+State());
                    var at=button.PointToScreen(new Point(button.Bounds.Width/2,button.Bounds.Height/2));
                    if (!screen.Contains(at) || area.Contains(at)) throw new IOException("Unexpected hit point "+at);
                    using var click=Process.Start("/usr/bin/xdotool",$"mousemove {at.X} {at.Y} sleep 0.12 click 1")!;
                    await click.WaitForExitAsync(token);
                    if (click.ExitCode!=0) throw new IOException("Unable to click "+caption);
                }
                int CheckActions(bool paused)
                {
                    bar!.UpdateLayout();
                    var box=new PixelRect(bar.Position,PixelSize.FromSize(bar.ClientSize,bar.RenderScaling));
                    var finish=ButtonFor(stop) ?? throw new IOException("Missing quick save");
                    var toggle=bar.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="pause");
                    int x=finish.PointToScreen(default).X;
                    Check(bar.IsVisible && bar.Topmost && screen.Intersect(box)==box && box.Y>=area.Bottom &&
                        box.Size==new PixelSize(446,192) && toggle.IsEffectivelyVisible==paused &&
                        (!paused || ButtonFor("继续")==toggle) && x==box.X+155 && finish.Bounds.Width==150,
                        $"F09-09 quick board {State()} bar={box} stopX={x} continue={toggle.IsEffectivelyVisible}");
                    return x;
                }
                bool Running()=>State().StartsWith("录制中") && ButtonFor(stop)!=null && ButtonFor("提示…")!=null;
                await Until(Running,"quick recording");
                await Task.Delay(1150,token);
                int stopX=CheckActions(false);
                await NativeClick("提示…");
                await Until(()=>State().StartsWith("已暂停") && Visible<RecordingInkBoard>()?.ClientSize.Width>0 &&
                    ButtonFor("继续")!=null,"automatic pause for board");
                page.Background=Brushes.Magenta;
                await Task.Delay(460,token);
                // Bare Xvfb has no window manager to handle activation requests.
                var board=Visible<RecordingInkBoard>() ?? throw new IOException("Missing paused board");
                var handle=board.TryGetPlatformHandle() ?? throw new IOException("Missing paused board XID");
                using (var escape=Process.Start("/usr/bin/xdotool",$"windowfocus {handle.Handle} key Escape")!)
                {
                    await escape.WaitForExitAsync(token);
                    if (escape.ExitCode!=0) throw new IOException("Board Escape failed");
                }
                await Until(()=>Visible<RecordingInkBoard>()==null && ButtonFor("继续")!=null,"closed board");
                Check(State().StartsWith("已暂停") && CheckActions(true)==stopX,"F09-09 quick board paused after Escape");
                page.Background=Brushes.Lime;
                await Task.Delay(320,token);
                await NativeClick("继续");
                await Until(Running,"quick resume");
                await Task.Delay(1150,token);
                Check(CheckActions(false)==stopX,"F09-09 quick board resumed without moving Stop");
                await NativeClick(stop);
                await Until(()=>run.IsCompleted || Visible<VideoExportDialog>()!=null,"quick save");
                Check(run.IsCompleted && await run.WaitAsync(token)==movie && File.Exists(movie) && recordingPause==null,
                    "F09-09 quick board direct MP4 without editor");
                await VerifyBarPixels(movie,"quick-board",area,token);
                return;
            }
            int hidden=0;
            for (int pass=0;pass<2;pass++)
            {
                await Until(()=>State().StartsWith("录制中") && (compact ? !bar!.IsVisible && recordingPause!=null :
                    ButtonFor("暂停")!=null),"running");
                await Task.Delay(1150,token);
                if (trayPause)
                {
                    // The private watcher verifies this process owns the item
                    // before dispatching a real primary click through DBus.
                    await File.WriteAllTextAsync(Path.Combine(Root,$"pause-{pass}.pid"),Environment.ProcessId.ToString(),token);
                }
                else if (compact)
                {
                    using var key=Process.Start("/usr/bin/xdotool","key F8")!;
                    await key.WaitForExitAsync(token);
                    if (key.ExitCode!=0) throw new IOException("F8 failed");
                }
                else { Geometry("暂停"); Press("暂停"); }
                await Until(()=>State().StartsWith("已暂停") && recordingPause==null && ButtonFor("继续")!=null,"pause");
                await Task.Delay(150,token);
                Geometry("继续");
                if (trayPause)
                {
                    await Until(()=>File.Exists(Path.Combine(Root,$"sent-{pass}")),"SNI Activate reply");
                    Check(!IsVisible && !capturing && tray!=null,
                        $"F09-09 SNI Activate {pass+1} paused fullscreen without opening a capture");
                }
                if (pass==1) break;
                if (inkResume)
                {
                    Press("箭头");
                    await Until(()=>Visible<RecordingInkBoard>() is { IsHitTestVisible:true },"drawing layer");
                    var layer=Visible<RecordingInkBoard>()!;
                    await Task.Delay(250,token);
                    using var drag=Process.Start("/usr/bin/xdotool",
                        $"mousemove {area.X+100} {area.Y+128} sleep 0.15 mousedown 1 sleep 0.1 mousemove {area.X+420} {area.Y+128} sleep 0.15 mouseup 1")!;
                    await drag.WaitForExitAsync(token);
                    await Until(()=>drag.ExitCode==0 && layer.CanUndo && layer.HasMarks,"X11 real arrow");
                    layer.PropertyChanged+=(_,change)=>{
                        if (change.Property==Window.IsVisibleProperty && !layer.IsVisible) hidden++;
                    };
                    // Leave the tool selected. It must become temporarily
                    // noninteractive without hiding the committed stroke.
                }
                if (compact)
                {
                    // Native clicks verify that the overlay cannot cover its own toolbar.
                    foreach (string label in new[] { "画笔","箭头","操作桌面" })
                    {
                        var target=ButtonFor(label) ?? throw new IOException("Missing "+label);
                        var at=target.PointToScreen(new Point(target.Bounds.Width/2,target.Bounds.Height/2));
                        if (!screen.Contains(at)) throw new IOException("Off desktop "+at);
                        using var click=Process.Start("/usr/bin/xdotool",$"mousemove {at.X} {at.Y} click 1")!;
                        await click.WaitForExitAsync(token);
                        await Task.Delay(210,token);
                        bool drawing=label!="操作桌面";
                        Check(click.ExitCode==0 && target.Classes.Contains("accent") &&
                            (Visible<RecordingInkBoard>()!=null)==drawing && bar!.IsVisible,
                            $"F09-09 {mode} native {label} hit at {at}, drawing={Visible<RecordingInkBoard>()!=null}");
                    }
                }
                page.Background=Brushes.Magenta;
                await Task.Delay(460,token);
                page.Background=Brushes.Lime;
                await Task.Delay(320,token);
                Press("继续");
            }
            int[] segments=[];
            if (inkResume)
            {
                Check(hidden==0 && Visible<RecordingInkBoard>() is { IsHitTestVisible:true,HasMarks:true },
                    $"X11 resumed drawing layer hidden {hidden} times");
                var session=Directory.GetDirectories(Portable.Workspace("temp"),".FlyPin-*").Single();
                segments=Directory.GetFiles(session,"clip-*.mkv").Order(StringComparer.Ordinal)
                    .Select(f=>int.Parse(Path.GetFileNameWithoutExtension(f).Split('-').Last())).ToArray();
                Check(segments.Length==2,"X11 both marked segments sealed");
            }
            Press("停止并剪辑");
            await Until(()=>Visible<VideoExportDialog>()!=null,"editor");
            var editor=Visible<VideoExportDialog>()!;
            await Task.Delay(360,token);
            await editor.Export(movie);
            Check(await run.WaitAsync(token)==movie && File.Exists(movie) && recordingPause==null,
                "F09-09 "+mode+" final export");
            if (inkResume) await VerifyRecordedArrow(movie,segments[0],segments.Sum(),token);
            else await VerifyBarPixels(movie,mode,area,token);
            Check(!compact || notice.Contains("F8"),"F09-09 compact notice: "+notice);
        }
        finally { if (trayPause) RemoveTray(); page.Close(); }
    }

    private static async Task VerifyRecordedArrow(string movie,int split,int total,CancellationToken token)
    {
        var info=new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"env","bin","ffmpeg"))
        {
            UseShellExecute=false, RedirectStandardOutput=true,
            ArgumentList={"-nostdin","-v","error","-xerror","-i",movie,"-map","0:v:0","-threads","1",
                "-fps_mode","passthrough","-pix_fmt","rgb24","-f","rawvideo","pipe:1"}
        };
        using var decoder=Process.Start(info)!;
        var frame=new byte[520*256*3];
        var samples=new List<string>();
        int bad=0,peak=0;
        try
        {
            var input=decoder.StandardOutput.BaseStream;
            while (await input.ReadAsync(frame.AsMemory(0,1),token)>0)
            {
                await input.ReadExactlyAsync(frame.AsMemory(1),token);
                bool after=samples.Count>=split;
                int shaft=0,left=520,right=-1,top=256,bottom=-1,extra=0;
                var columns=new int[520];
                for (int y=0,i=0;y<256;y++)
                for (int x=0;x<520;x++,i+=3)
                {
                    int r=frame[i],g=frame[i+1],b=frame[i+2];
                    if (r>140 && g<140 && b<132)
                    {
                        if (x==200) shaft++;
                        columns[x]++;
                        left=Math.Min(left,x); right=Math.Max(right,x);
                        top=Math.Min(top,y); bottom=Math.Max(bottom,y);
                        if (x<90 || x>426 || Math.Abs(y-128)>(x<360?6:30)) extra++;
                    }
                    if (!after || x<80 || x>=448 || y<88 || y>=168)
                        peak=Math.Max(peak,Math.Max(r,Math.Max(after?255-g:g,after?b:255-b)));
                }
                // 8px shaft, 16px base of the filled triangle near x=406.
                int head=columns[402..415].Max();
                bool ok=after ? left is >=94 and <=104 && right is >=414 and <=425 &&
                    // The axis lies between rows 127 and 128. A 12-row red
                    // core spans rows 122 through 133 inclusive.
                    top<=122 && bottom>=133 && Math.Abs(top+bottom-255)<=4 && shaft is >=5 and <=11 &&
                    head is >=12 and <=18 && head>=shaft+3 && columns[108..395].All(n=>n is >=5 and <=11) &&
                    columns[right]<head && columns[416..421].Max()<head && extra==0 : right<0;
                if (!ok) bad++;
                samples.Add($"{samples.Count} {left},{top}-{right},{bottom} shaft={shaft} head={head} extra={extra} ok={ok}");
            }
            await decoder.WaitForExitAsync(token);
            File.WriteAllLines(Path.Combine(Path.GetDirectoryName(movie)!,"ink-frames.txt"),samples);
            Check(decoder.ExitCode==0 && split>=5 && total-split>=5 && samples.Count==total && bad==0 && peak<=12,
                $"Arrow MP4 split={split}/{total} decoded={samples.Count} bad={bad} backgroundPeak={peak} first={samples.ElementAtOrDefault(split)} last={samples.LastOrDefault()}");
        }
        finally { if (!decoder.HasExited) decoder.Kill(); }
    }

    private static async Task VerifyBarPixels(string movie,string mode,PixelRect area,CancellationToken token,bool blueOnly=false)
    {
        var info=new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"env","bin","ffmpeg"))
        {
            UseShellExecute=false, RedirectStandardOutput=true,
            ArgumentList={"-nostdin","-v","error","-i",movie,"-map","0:v:0","-threads","1","-pix_fmt","rgb24","-f","rawvideo","pipe:1"}
        };
        using var decoder=Process.Start(info)!;
        int blue=0,green=0,peak=0;
        try
        {
            var frame=new byte[area.Width*area.Height*3];
            var stream=decoder.StandardOutput.BaseStream;
            while (await stream.ReadAsync(frame.AsMemory(0,1),token)>0)
            {
                await stream.ReadExactlyAsync(frame.AsMemory(1),token);
                bool after=frame[1]>frame[2];
                if (!after && green>0) throw new IOException("Reversed recording");
                if (after) green++; else blue++;
                for (int i=0;i<frame.Length;i+=3)
                {
                    int error=Math.Max(frame[i],Math.Max(after?255-frame[i+1]:frame[i+1],after?frame[i+2]:255-frame[i+2]));
                    peak=Math.Max(peak,error);
                    if (error>12) throw new IOException($"F09-09 {mode} contamination frame {blue+green} pixel {i/3}, RGB {frame[i]}/{frame[i+1]}/{frame[i+2]}");
                }
            }
            await decoder.WaitForExitAsync(token);
            Check(decoder.ExitCode==0 && blue>=5 && (blueOnly ? green==0 : green>=5),
                $"F09-09 {mode} blue={blue} green={green} peak={peak}, no bar or pause pixels");
        }
        finally { if (!decoder.HasExited) decoder.Kill(); }
    }
}
#endif
