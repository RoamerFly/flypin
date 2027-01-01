#if CLASSIC_NATIVE && FLYPIN_DIAGNOSTICS
using System.Buffers.Binary;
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
    internal async Task CheckManualAudioWin(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        string? route=Environment.GetEnvironmentVariable("FLYPIN_MANUAL_AUDIO_WIN");
        bool waitingCamera=route=="camera-wait-pause";
        bool camera=waitingCamera || route=="retake-camera";
        bool lost=route=="retake-lost";
        if (route is not ("resume" or "offline-mute" or "edit" or "retake" or "retake-resume" or "retake-success" or "retake-muted" or "retake-camera" or "camera-wait-pause" or "retake-ink" or "retake-lost") || app.MainWindow!=this || IsVisible || registered.Count!=0 ||
            Environment.GetEnvironmentVariable("FLYPIN_TEST_LOST_ON_RETAKE")!=null ||
            waitingCamera && (Environment.GetEnvironmentVariable("FLYPIN_CAMERA_WAIT_PAUSE")!="1" ||
                Environment.GetEnvironmentVariable("FLYPIN_TEST_CAMERA_SHAPE")!="wide") ||
            camera && (Environment.GetEnvironmentVariable("FLYPIN_XVFB_CAMERA")!="1" ||
                Environment.GetEnvironmentVariable("FLYPIN_CAMERA_DROP")!=null) ||
            canReactivate || tray!=null || source!=null || TestRecordDialog || capturing || editingVideo ||
            Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any() ||
            Environment.GetEnvironmentVariable("FLYPIN_TEST_SYNC_WINDOW")!=null ||
            !File.Exists(Path.Combine(AppContext.BaseDirectory,"pattern-test-only")) ||
            !RecordingToolbar.Available || RecordingToolbar.DropPatternInput!=null || RecordingToolbar.RefusePatternResume!=null)
            throw new IOException("Requires a manual audio retry or retake route on an isolated Windows diagnostics pattern worker");
        bool mutedRetake=route=="retake-muted";
        bool replaceTake=route=="retake-camera" || mutedRetake || route=="retake-success";
        bool ink=route=="retake-ink";
        bool offlineMute=route=="offline-mute";
        bool resume=offlineMute || ink || route is "resume" or "retake-resume", retake=ink || replaceTake || lost || route is "retake" or "retake-resume";
        string tag=waitingCamera ? "F09-08 camera wait pause" : "F09-15 manual pause "+route;
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(ink || camera || lost ? 25 : 15));
        var token=limit.Token;
        string target=Directory.CreateDirectory(Path.Combine(Root,"manual-"+route)).FullName;
        string movie=Path.Combine(target,"after-retry.mp4");
        Folder.Text=target;
        using var frame=new SKBitmap(1280,720);
        frame.Erase(SKColors.Teal);
        var running=UseSelection(frame,new PixelRect(0,0,1280,720),new PixelRect(40,40,320,160),
            null,true,null,windowsPattern:true);
        var options=await ChooseRecordingFixture(app,running,3,camera ? 1 : 0,0,token);
        if (options.Source!=3 || options.Camera!=(camera ? "fixture" : null) || options.Clicks || options.SupportsCommands ||
            Environment.GetEnvironmentVariable("FLYPIN_TEST_SYNC_WINDOW")!=null)
            throw new IOException("No physical camera, screen, cues or device access permitted");
        options.GetVisualDescendants().OfType<CheckBox>().Single(b=>b.Name=="quick").IsChecked=false;
        static void Press(Button button)
        {
            if (!button.IsEffectivelyEnabled || !button.IsEffectivelyVisible)
                throw new IOException("Inactive command "+button.Content);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        Window? Bar()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="FlyPin · 录屏");
        Button? Find(string name)=>Bar()?.GetVisualDescendants().OfType<Button>()
            .SingleOrDefault(b=>b.IsEffectivelyEnabled && b.IsEffectivelyVisible && b.Content as string==name);
        string? Status()=>Bar()?.GetVisualDescendants().OfType<TextBlock>().Single(t=>t.Name=="recordingStatus").Text;
        async Task Wait(Func<bool> ready,string reason)
        {
            for(int i=0;i<175 && !ready() && !running.IsCompleted;i++) await Task.Delay(30,token);
            if (running.IsCompleted) await running;
            if (!ready()) throw new IOException(tag+" "+reason+" "+Message.Text+" "+Status());
        }
        bool Live()=>Find("暂停")!=null && Status()?.StartsWith("录制中")==true;
        Press(options.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="start"));
        await Wait(()=>Live() && RecordingToolbar.DropPatternInput!=null,"start pattern");
        var original=Bar()!;
        TextBlock Warning()=>original.GetVisualDescendants().OfType<TextBlock>().Single(t=>t.Name=="recordingCamera");
        if (waitingCamera)
            await Wait(()=>Warning() is { IsEffectivelyVisible:true, Text:"正在连接摄像头" },"waiting for camera");
        else if (camera) Check(!Warning().IsEffectivelyVisible,tag+" initial camera available");
        if (ink)
        {
            // Drive the recording toolbar and its actual overlay. The pattern
            // worker never sees desktop pixels; only the ink timeline can
            // put this gold stroke in the exported movie.
            await Task.Delay(520,token);
            Button Tool(string id)=>original.GetVisualDescendants().OfType<Button>()
                .Single(b=>AutomationProperties.GetAutomationId(b)==id);
            Press(Tool("ink-pen"));
            Press(Tool("inkColor"));
            Press(Tool("inkColor"));
            for (int i=0;i<3;i++) Press(Tool("inkWidth"));
            Grid? Canvas()=>app.Windows.OfType<RecordingInkBoard>()
                .SingleOrDefault(b=>b.IsVisible && b.Title=="录制标注")?.Content is Viewbox v ? v.Child as Grid : null;
            await Wait(()=>Canvas() is { Bounds.Width:320, Bounds.Height:160 },"inline pen overlay");
            using var pointer=new ShapePointer(Canvas()!,p=>new Point(p.X,p.Y));
            pointer.Start(40,80,260,80);
            pointer.End(260,80);
            await Wait(()=>Tool("inkUndo").IsEnabled,"committed pen stroke");
            Press(Tool("ink-"));
        }
        await Task.Delay(waitingCamera?750:1250,token);
        if (waitingCamera) Check(Live() && Warning() is { IsEffectivelyVisible:true, Text:"正在连接摄像头" } &&
            Warning().Bounds.Width>0,tag+" pause before any camera frame");
        Press(Find("暂停")!);
        await Wait(()=>Find("继续")!=null && Status()?.StartsWith("已暂停")==true,"manual pause");
        string session=Directory.GetDirectories(Path.Combine(Root,"env","temp"),".FlyPin-*").Single();
        string[] Clips()=>Directory.GetFiles(session,"clip-*.mkv").Order(StringComparer.Ordinal).ToArray();
        static int Count(string clip)=>int.Parse(Path.GetFileNameWithoutExtension(clip).Split('-')[2]);
        string firstClip=Clips().Single();
        var originalTime=File.GetLastWriteTimeUtc(firstClip);
        int first=Count(firstClip);
        var before=await File.ReadAllBytesAsync(firstClip,token);
        if (first<6) throw new IOException("Insufficient recorded frames");
        int inkFrame=-1;
        var layers=new Dictionary<string,byte[]>();
        if (ink)
        {
            foreach (var file in Directory.GetFiles(session,"ink-*.png")) layers.Add(file,File.ReadAllBytes(file));
            var files=layers.Keys.Order(StringComparer.Ordinal).ToArray();
            if (files.Length!=2) throw new IOException("Expected blank and marked layers");
            inkFrame=int.Parse(Path.GetFileNameWithoutExtension(files[1])[4..]);
            using var blank=SKBitmap.Decode(layers[files[0]]);
            using var mark=SKBitmap.Decode(layers[files[1]]);
            Check(Path.GetFileName(files[0])=="ink-0000000000.png" && inkFrame>0 && inkFrame<first &&
                blank.GetPixel(160,80).Alpha==0 && mark.GetPixel(160,80)==SKColors.Gold && mark.GetPixel(160,40).Alpha==0,
                $"{tag} committed gold stroke at frame {inkFrame} before pause at {first}");
            File.Copy(files[1],Path.Combine(target,"original-ink.png"));
        }
        void VerifyInk(string stage)
        {
            if (ink) Check(Directory.GetFiles(session,"ink-*.png").Length==layers.Count &&
                layers.All(pair=>File.ReadAllBytes(pair.Key).SequenceEqual(pair.Value)),tag+" unchanged ink "+stage);
        }
        if (offlineMute) Check(Find("关闭麦克风")!=null,tag+" still live before the failed resume");
        else if (resume || mutedRetake)
        {
            Press(Find("关闭麦克风")!);
            await Wait(()=>Find("开启麦克风")!=null,"mute while paused");
        }
        // The route disappears while neither the capture nor its device watcher
        // exists. The test-only start failure closes the worker; never send the
        // in-flight disconnect command already exercised by RecordLossCase.
        int starts=0;
        RecordingToolbar.RefusePatternResume=()=>
        {
            starts++;
            // Let this worker actually encode its first frame and report
            // MIC_DISCONNECTED before acknowledging the new take.
            if (!replaceTake && !lost) return starts==1 || !resume;
            Check(File.ReadAllBytes(firstClip).SequenceEqual(before) && File.GetLastWriteTimeUtc(firstClip)==originalTime,
                tag+" original bytes retained at new worker start");
            return false;
        };
        try
        {
            if (waitingCamera)
            {
                RecordingToolbar.RefusePatternResume=null;
                var warning=Warning();
                Check(warning.IsEffectivelyVisible && warning.Text=="摄像头未连接" && warning.Bounds.Width>0 &&
                    ToolTip.GetTip(warning) as string=="请检查摄像头权限和连接。点继续可重试原摄像头。" &&
                    Find("停止并剪辑")!=null,tag+" paused controller offers retry or edit");
                Press(Find("继续")!);
                await Wait(()=>Live() && !warning.IsEffectivelyVisible,"resume with camera");
                await Task.Delay(1250,token);
                Check(Bar()==original && Live() && !warning.IsEffectivelyVisible &&
                    File.GetLastWriteTimeUtc(firstClip)==originalTime,tag+" camera connected in same session");
            }
            for (int attempt=1;!waitingCamera && attempt<=(resume || retake ? 1 : 2);attempt++)
            {
                if (retake)
                {
                    Press(Find("重录")!);
                    Window? Prompt()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="重新录制");
                    await Wait(()=>Prompt()!=null,"retake confirmation");
                    var question=Prompt()!;
                    Check(question.Owner==original && starts==0 && File.ReadAllBytes(firstClip).SequenceEqual(before),
                        tag+" no replacement before confirmation");
                    if (camera) Environment.SetEnvironmentVariable("FLYPIN_CAMERA_DROP","missing");
                    if (lost) Environment.SetEnvironmentVariable("FLYPIN_TEST_LOST_ON_RETAKE","1");
                    Press(question.GetVisualDescendants().OfType<Button>().Single(b=>Equals(b.Content,"是") && b.IsDefault));
                    await Wait(()=>!question.IsVisible,"retake prompt closed");
                    if (replaceTake)
                    {
                        await Wait(()=>Live() && !Directory.Exists(session),"replacement committed");
                        string next=Directory.GetDirectories(Path.GetDirectoryName(session)!,".FlyPin-*").Single();
                        Check(next!=session && Bar()==original && starts==1,tag+" new session with the same controller");
                        session=next;
                        if (mutedRetake) Check(Find("开启麦克风")!=null,tag+" still muted at replacement start");
                        await Task.Delay(1250,token);
                        if (camera)
                        {
                            Environment.SetEnvironmentVariable("FLYPIN_CAMERA_DROP",null);
                            var warning=Warning();
                            Check(Live() && warning.IsEffectivelyVisible && warning.Bounds.Width>0 && warning.Bounds.Height>0 &&
                                ToolTip.GetTip(warning) as string=="请检查摄像头权限和连接。暂停后点继续，可重试原摄像头。",
                                tag+" warning still visible after replacement starts without camera");
                            Press(Find("暂停")!);
                            await Wait(()=>Find("继续")!=null && Status()?.StartsWith("已暂停")==true,"pause replacement");
                            Check(warning.IsEffectivelyVisible && ToolTip.GetTip(warning) as string=="请检查摄像头权限和连接。点继续可重试原摄像头。",
                                tag+" retry available while paused");
                            RecordingToolbar.RefusePatternResume=null;
                            Press(Find("继续")!);
                            await Wait(()=>Live() && !warning.IsEffectivelyVisible,"camera restored");
                            await Task.Delay(1250,token);
                            Check(Bar()==original && Live() && !warning.IsEffectivelyVisible,
                                tag+" camera warning cleared on resume in replacement session");
                        }
                        break;
                    }
                }
                else Press(Find("继续")!);
                await Wait(()=>starts==attempt && Status()?.StartsWith("所选音源不可用")==true &&
                    Find("继续")!=null && Find("停止并剪辑")!=null,"retry "+attempt);
                if (lost) Environment.SetEnvironmentVariable("FLYPIN_TEST_LOST_ON_RETAKE",null);
                Check(Bar()==original && Status()!.Contains("重连后点继续，也可停止并剪辑") &&
                    Find("暂停")==null && !app.Windows.OfType<RecordingOptions>().Any(w=>w.IsVisible) &&
                    Clips().SequenceEqual([firstClip]) && File.ReadAllBytes(firstClip).SequenceEqual(before) &&
                    !Directory.EnumerateFiles(session,"*.part.mkv").Any() && !File.Exists(movie),
                    $"{tag} unavailable attempt {attempt}, same controller, {first} sealed frames unchanged, retry and edit enabled");
                VerifyInk("after failed retake");
                if (retake)
                    Check(File.GetLastWriteTimeUtc(firstClip)==originalTime &&
                        Directory.GetDirectories(Path.GetDirectoryName(session)!,".FlyPin-*").SequenceEqual([session]),
                        tag+" failed replacement removed, original session and clip timestamp intact");
            }
            if (offlineMute)
            {
                await Wait(()=>Find("音源不可用·关麦")!=null,"offline mute action");
                var sound=Find("音源不可用·关麦")!;
                Press(sound);
                await Wait(()=>Find("音源不可用·开麦")==sound,"offline mute acknowledged");
                Check(Bar()==original && starts==1 && sound.Classes.Contains("audioWarning") &&
                    Status()?.StartsWith("所选音源不可用")==true && Find("继续")!=null && Find("停止并剪辑")!=null &&
                    Clips().SequenceEqual([firstClip]) && File.GetLastWriteTimeUtc(firstClip)==originalTime &&
                    !Directory.EnumerateFiles(session,"*.part.mkv").Any(),tag+" muted offline without starting a segment");
            }
            if (resume)
            {
                Press(Find("继续")!);
                await Wait(()=>Live() && Find("开启麦克风")!=null,"restore paused mute after worker restart");
                Check(Bar()==original && starts==2 && Directory.Exists(session),
                    tag+" reconnected to original session, muted mic preserved");
                await Task.Delay(1250,token);
            }
            Press(Find("停止并剪辑")!);
            VideoExportDialog? Editor()=>app.Windows.OfType<VideoExportDialog>().SingleOrDefault(w=>w.IsVisible);
            await Wait(()=>Editor()!=null,"stop to edit");
            var editor=Editor()!;
            await editor.ClipReady(token);
            VerifyInk("after resume in editor");
            var clips=Clips();
            int total=clips.Sum(Count);
            if (replaceTake)
            {
                Check(clips.Length==(camera ? 2 : 1) && clips[0]!=firstClip && !File.Exists(firstClip) && !File.Exists(movie),
                    tag+" only replacement in editor");
                first=Count(clips[0]);
            }
            else Check(starts==(waitingCamera ? 0 : retake && !resume ? 1 : 2) && clips.Length==(resume || waitingCamera?2:1) && clips[0]==firstClip &&
                File.ReadAllBytes(firstClip).SequenceEqual(before) && !File.Exists(movie),
                $"{tag} original clip in editor, {total} total frames across {clips.Length} clips");
            await editor.Export(movie).WaitAsync(token);
            await running.WaitAsync(token);
            Check(lastRecording==movie && editor.LastExport==movie && File.Exists(movie) &&
                !Directory.Exists(session) && RecordingToolbar.DropPatternInput==null,tag+" exported and closed");
            if (waitingCamera) await CheckWaitingCamera(movie,first,total,token);
            if (ink) await CheckRetakeInk(movie,inkFrame,first,total,token);
            if (resume || mutedRetake) await CheckManualResumeTones(movie,first,total,token,mutedRetake);
            else await CheckLossMedia(movie,tag,first,total,token);
        }
        finally
        {
            if (lost) Environment.SetEnvironmentVariable("FLYPIN_TEST_LOST_ON_RETAKE",null);
            if (camera) Environment.SetEnvironmentVariable("FLYPIN_CAMERA_DROP",null);
            RecordingToolbar.RefusePatternResume=null;
        }
    }

    private static async Task CheckWaitingCamera(string movie,int cut,int total,CancellationToken token)
    {
        // The pattern worker records a green desktop and a red 16:9 camera.
        // Sample inside the bottom-right picture and just outside its box.
        string rgb=movie+".rgb";
        var info=new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"env","bin","ffmpeg.exe"))
        {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,
            ArgumentList={"-nostdin","-n","-v","error","-protocol_whitelist","file","-i",movie,
                "-map","0:v:0","-an","-fps_mode","passthrough","-pix_fmt","rgb24","-f","rawvideo",rgb}
        };
        info.Environment.Remove("FFREPORT");
        if (!await FlyPin.Core.VideoExport.Encode(info,token)) throw new IOException("Cannot decode waiting camera");
        var data=await File.ReadAllBytesAsync(rgb,token);
        File.Delete(rgb);
        if (data.Length!=total*320*160*3 || total-cut<6) throw new IOException("Unexpected camera resume length");
        for (int frame=0;frame<total;frame++)
            foreach (int x in new[]{220,280})
            {
                int i=((frame*160+140)*320+x)*3;
                bool red=frame>=cut && x==280;
                if (Math.Abs(data[i]-(red?255:0))>18 || Math.Abs(data[i+1]-(red?0:128))>18 || data[i+2]>18)
                    throw new IOException($"Unexpected camera at frame {frame}, x={x}: {data[i]}/{data[i+1]}/{data[i+2]}");
            }
        Check(true,$"F09-08 {cut} frames without camera, {total-cut} resumed frames with camera at bottom right");
    }

    private static async Task CheckRetakeInk(string movie,int from,int cut,int total,CancellationToken token)
    {
        string rgb=movie+".rgb";
        var info=new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"env","bin","ffmpeg.exe"))
        {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,
            ArgumentList={"-nostdin","-n","-v","error","-protocol_whitelist","file","-i",movie,
                "-map","0:v:0","-an","-fps_mode","passthrough","-pix_fmt","rgb24","-f","rawvideo",rgb}
        };
        info.Environment.Remove("FFREPORT");
        if (!await FlyPin.Core.VideoExport.Encode(info,token)) throw new IOException("Cannot decode retake ink");
        byte[] data=await File.ReadAllBytesAsync(rgb,token);
        File.Delete(rgb);
        const int stride=320*160*3;
        if (data.Length!=total*stride || from>=cut || cut>=total) throw new IOException("Retake frame count mismatch");
        void Probe(int frame,int x,int y,SKColor expected)
        {
            int pos=frame*stride+3*(y*320+x);
            if (Math.Abs(data[pos]-expected.Red)>20 || Math.Abs(data[pos+1]-expected.Green)>20 ||
                Math.Abs(data[pos+2]-expected.Blue)>20)
                throw new IOException($"Retake frame {frame} ({x},{y}) RGB {data[pos]},{data[pos+1]},{data[pos+2]} expected {expected}");
        }
        for (int i=0;i<total;i++)
        {
            for (int x=70;x<=230;x+=20)
            {
                Probe(i,x,80,i<from ? SKColors.Green : SKColors.Gold);
                Probe(i,x,40,SKColors.Green);
            }
        }
        Check(true,$"F09-15 decoded {total} frames, stroke from {from} across cut {cut} to end, 9 gold and 9 background probes per marked frame");
    }

    private static async Task CheckManualResumeTones(string movie,int first,int total,CancellationToken token,bool mutedRetake=false)
    {
        string pcm=movie+".pcm";
        var info=new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"env","bin","ffmpeg.exe"))
        {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,
            ArgumentList={"-nostdin","-n","-v","error","-protocol_whitelist","file","-i",movie,
                "-map","0:a:0","-vn","-ac","1","-ar","48000","-f","s16le",pcm}
        };
        info.Environment.Remove("FFREPORT");
        if (!await FlyPin.Core.VideoExport.Encode(info,token)) throw new IOException("Cannot decode resumed mixer");
        byte[] audio=await File.ReadAllBytesAsync(pcm,token);
        File.Delete(pcm);
        if (mutedRetake)
        {
            if (total<8 || total!=first || Math.Abs(audio.Length/96000d-total/12d)>.05)
                throw new IOException("Replacement audio duration mismatch");
            int minSystem=int.MaxValue,maxMic=0;
            for (int i=0;i<total;i++)
            {
                minSystem=Math.Min(minSystem,Amplitude(i*4000+200,3600,800));
                maxMic=Math.Max(maxMic,Amplitude(i*4000+200,3600,1200));
            }
            Check(minSystem>1000 && maxMic<300,
                $"F09-15 retake muted across {total} frames, 800 Hz min {minSystem}, 1200 Hz max {maxMic}");
            return;
        }
        if (total-first<6 || Math.Abs(audio.Length/96000d-total/12d)>.05)
            throw new IOException("Resumed audio does not match both segments");
        int quiet=0,longest=0;
        for (int offset=-4800;offset<4800;offset+=240)
        {
            int peak=0;
            for (int j=0;j<240;j++)
            {
                int pos=2*(first*4000+offset+j);
                int sample=BinaryPrimitives.ReadInt16LittleEndian(audio.AsSpan(pos,2));
                peak=Math.Max(peak,Math.Abs(sample));
            }
            quiet=peak<400 ? quiet+5 : 0;
            longest=Math.Max(quiet,longest);
        }
        Check(longest<=10,$"F09-15 restart cut {first} +/-100 ms, 5 ms blocks, longest quiet span {longest} ms");
        int Amplitude(int start,int length,int hz)
        {
            double re=0,im=0;
            for(int i=0;i<length;i++)
            {
                int value=BinaryPrimitives.ReadInt16LittleEndian(audio.AsSpan((start+i)*2,2));
                double phase=Math.Tau*hz*i/48000d;
                re+=value*Math.Cos(phase);
                im+=value*Math.Sin(phase);
            }
            return (int)(2*Math.Sqrt(re*re+im*im)/length);
        }
        int sys=Amplitude(first*4000+200,3600,800),mic=Amplitude(first*4000+200,3600,1200);
        Check(sys>5000 && mic<300,$"F09-15 resumed first frame 800/1200 Hz {sys}/{mic}");
        int Tone(int frame,int hz)=>Amplitude(frame*4000-2400,4800,hz);
        int a=first/2,b=(first+total)/2;
        int system1=Tone(a,800),mic1=Tone(a,1200),system2=Tone(b,800),mic2=Tone(b,1200);
        Check(system1>1000 && mic1>1000 && system2>1000 && mic2<300,
            $"F09-15 manual resume 800/1200 Hz before {system1}/{mic1}, after {system2}/{mic2}");
    }
}
#endif
