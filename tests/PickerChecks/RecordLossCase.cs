#if CLASSIC_NATIVE && FLYPIN_DIAGNOSTICS
using System.Buffers.Binary;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // The isolated pattern worker supplies a green lavfi source and synthetic
    // 800 Hz / 1200 Hz signals. Its optional window-grab path is forbidden.
    // Only ask its test route to disconnect. The real watcher emits stderr
    // and the unmodified pause protocol seals and counts the clips.
    internal async Task CheckRecordLoss(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        if (!OperatingSystem.IsWindows() || app.MainWindow!=this || IsVisible || registered.Count!=0 ||
            canReactivate || tray!=null || source!=null || TestRecordDialog || capturing || editingVideo ||
            Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any() ||
            Environment.GetEnvironmentVariable("FLYPIN_TEST_SYNC_WINDOW")!=null ||
            !File.Exists(Path.Combine(AppContext.BaseDirectory,"pattern-test-only")) ||
            !RecordingToolbar.Available || RecordingToolbar.DropPatternInput!=null)
            throw new IOException("A private isolated Windows diagnostics pattern worker is required");
        string[] all=["resume","edit","quick","quick-output"];
        var routes=Environment.GetEnvironmentVariable("FLYPIN_RECORD_LOSS")?.Split(',') ?? all;
        bool stall=routes is ["stall" or "quick-stall"];
        bool fallback=routes is ["output-fallback" or "quick-fallback"];
        if ((!stall && !fallback && routes.Except(all).Any()) || routes.Distinct().Count()!=routes.Length ||
            (stall && Environment.GetEnvironmentVariable("FLYPIN_TEST_STOPPED_STREAM")=="1"))
            throw new ArgumentException("Unexpected recording loss route");
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token=limit.Token;
        foreach (string route in routes)
        {
            bool quick=route is "quick" or "quick-output" or "quick-stall" or "quick-fallback",resume=route is "resume" or "stall" or "output-fallback";
            string tag="F09-15 "+route;
            string target=Directory.CreateDirectory(Path.Combine(Root,"loss-"+route)).FullName;
            string movie=Path.Combine(target,"after-loss.mp4");
            Folder.Text=target;
            using var frame=new SKBitmap(1280,720);
            frame.Erase(SKColors.Teal);
            var running=UseSelection(frame,new PixelRect(0,0,1280,720),new PixelRect(40,40,320,160),
                null,true,null,windowsPattern:true);
            var options=await ChooseRecordingFixture(app,running,3,0,0,token);
            if (options.Camera!=null || options.Clicks) throw new IOException("Unexpected camera or input sampling");
            options.ChooseQuickPath=()=>Task.FromResult<string?>(movie);
            options.GetVisualDescendants().OfType<CheckBox>().Single(b=>b.Name=="quick").IsChecked=quick;
            static void Press(Button button)
            {
                if (!button.IsEffectivelyEnabled || !button.IsEffectivelyVisible)
                    throw new IOException("Inactive command "+button.Content);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            Window? Bar()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title==(quick?"FlyPin · 快速 MP4":"FlyPin · 录屏"));
            Button? Find(string title)=>Bar()?.GetVisualDescendants().OfType<Button>().SingleOrDefault(b=>
                b.IsEffectivelyEnabled && b.IsEffectivelyVisible && b.Content as string==title);
            bool Text(string prefix)=>Bar()?.GetVisualDescendants().OfType<TextBlock>()
                .Any(t=>t.IsEffectivelyVisible && t.Text?.StartsWith(prefix,StringComparison.Ordinal)==true)==true;
            async Task Wait(Func<bool> ready,string reason)
            {
                for(int i=0;i<240 && !ready() && !running.IsCompleted;i++) await Task.Delay(40,token);
                if (running.IsCompleted) await running;
                if (!ready()) throw new IOException(tag+" "+reason+" "+Message.Text+" "+
                    string.Join(" / ",Bar()?.GetVisualDescendants().OfType<TextBlock>().Select(t=>t.Text) ?? []));
            }
            Press(options.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="start"));
            string finish=quick?"停止并保存":"停止并剪辑";
            await Wait(()=>Find(finish)!=null && Text("录制中") && RecordingToolbar.DropPatternInput!=null,"start");
            await Task.Delay(1250,token);
            await RecordingToolbar.DropPatternInput!(!fallback && route is not ("edit" or "quick-output")).WaitAsync(token);
            var elapsed=Stopwatch.StartNew();
            if (stall)
            {
                await Task.Delay(5600,token);
                Check(Text("录制中") && !File.Exists(movie) && Find(finish)!=null,
                    tag+" still recording after silent packets, a short gap and recovered packets");
            }
            int first=0,total=0;
            if (quick)
            {
                // No Stop or Continue input. Recovery may only be announced
                // after the selected output file is complete and readable.
                Window? Notice()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="快速 MP4");
                await Wait(()=>Notice()!=null,"automatic MP4 recovery");
                if (stall) Check(elapsed.ElapsedMilliseconds is >=6100 and <14500,
                    tag+" saved after packet timeout at "+elapsed.ElapsedMilliseconds+" ms");
                var notice=Notice()!;
                Check(notice.GetVisualDescendants().OfType<TextBlock>().Any(t=>
                    t.Text=="录制设备或编码器中断。已保存仍可读取的画面和声音。")
                    && File.Exists(movie) && new FileInfo(movie).Length>1024 &&
                    !app.Windows.OfType<VideoExportDialog>().Any(w=>w.IsVisible),
                    tag+" auto-saved MP4 before showing a single recovery notice, no edit window");
                var prior=await File.ReadAllBytesAsync(movie,token);
                Press(notice.GetVisualDescendants().OfType<Button>().Single(b=>Equals(b.Content,"确定")));
                await running.WaitAsync(token);
                Check(Notice()==null && Bar()==null && File.ReadAllBytes(movie).SequenceEqual(prior),
                    tag+" dismissal did not restart or write a second output");
            }
            else
            {
                const string notice="音频设备中断 · 重连后点继续，也可停止并剪辑";
                await Wait(()=>Text(notice) && Find("继续")!=null && Find(finish)!=null,"auto pause");
                if (stall) Check(elapsed.ElapsedMilliseconds is >=6100 and <10500,
                    tag+" paused after packet timeout at "+elapsed.ElapsedMilliseconds+" ms");
                string session=Directory.GetDirectories(Path.Combine(Root,"env","temp"),".FlyPin-*").Single();
                string[] Clips()=>Directory.GetFiles(session,"clip-*.mkv").Order(StringComparer.Ordinal).ToArray();
                static int Count(string clip)=>int.Parse(Path.GetFileNameWithoutExtension(clip).Split('-')[2]);
                string sealedClip=Clips().Single();
                first=Count(sealedClip);
                var before=await File.ReadAllBytesAsync(sealedClip,token);
                await Task.Delay(300,token);
                Check(first>=6 && Text(notice) && Find("暂停")==null && Find("继续")!=null &&
                    !Directory.EnumerateFiles(session,"*.part.mkv").Any() && !File.Exists(movie),
                    tag+" paused without a click, notice retained, "+first+" sealed frames");
                if (resume)
                {
                    Press(Find("继续")!);
                    await Wait(()=>Find("暂停")!=null && Text("录制中"),"resume after reconnect");
                    Check(!Text(notice) && Find("关闭麦克风")!=null && Directory.Exists(session),
                        tag+" restored mix starts a new segment in the same session");
                    await Task.Delay(1250,token);
                }
                Press(Find(finish)!);
                VideoExportDialog? Editor()=>app.Windows.OfType<VideoExportDialog>().SingleOrDefault(w=>w.IsVisible);
                await Wait(()=>Editor()!=null,"stop to edit");
                var edit=Editor()!;
                await edit.ClipReady(token);
                var clips=Clips();
                total=clips.Sum(Count);
                Check(clips.Length==(resume?2:1) && clips[0]==sealedClip &&
                    File.ReadAllBytes(sealedClip).SequenceEqual(before) && !File.Exists(movie),
                    tag+" original sealed clip unchanged in editor, "+total+" frames");
                await edit.Export(movie).WaitAsync(token);
                if (edit.LastExport!=movie) throw new IOException(tag+" editor export failed");
            }
            await running.WaitAsync(token);
            Check(lastRecording==movie && RecordingToolbar.DropPatternInput==null &&
                !app.Windows.OfType<VideoExportDialog>().Any(w=>w.IsVisible),tag+" completed with output");
            await CheckLossMedia(movie,tag,first,total,token);
        }
    }

    private static async Task CheckLossMedia(string movie,string tag,int first,int total,CancellationToken token)
    {
        string gray=movie+".gray",pcm=movie+".pcm";
        var info=new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"env","bin","ffmpeg.exe"))
        {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,
            ArgumentList={"-nostdin","-n","-v","error","-protocol_whitelist","file","-i",movie,
                "-map","0:v:0","-an","-fps_mode","passthrough","-pix_fmt","gray","-f","rawvideo",gray,
                "-map","0:a:0","-vn","-ac","1","-ar","48000","-f","s16le",pcm}
        };
        info.Environment.Remove("FFREPORT");
        if (!await FlyPin.Core.VideoExport.Encode(info,token)) throw new IOException("Cannot decode "+tag);
        var audio=await File.ReadAllBytesAsync(pcm,token);
        long bytes=new FileInfo(gray).Length;
        int frames=(int)(bytes/(320*160));
        File.Delete(gray);
        File.Delete(pcm);
        Check(bytes==frames*320*160 && (total==0 ? frames>=8 : frames==total) &&
            Math.Abs(audio.Length/96000d-frames/12d)<.05,tag+" decoded audio and "+frames+" video frames");
        // Search 100 ms windows inside a single segment. A tone must be
        // present well away from the cut, not just AAC bleed at its edge.
        int Peak(int hz,int start,int end)
        {
            double peak=0;
            for (int begin=start*4000;begin+4800<=Math.Min(end*4000,audio.Length/2);begin+=2400)
            {
                double re=0,im=0;
                for (int i=0;i<4800;i++)
                {
                    int sample=BinaryPrimitives.ReadInt16LittleEndian(audio.AsSpan((begin+i)*2,2));
                    double phase=Math.Tau*hz*i/48000d;
                    re+=sample*Math.Cos(phase);
                    im+=sample*Math.Sin(phase);
                }
                peak=Math.Max(peak,Math.Sqrt(re*re+im*im)/2400);
            }
            return (int)peak;
        }
        void VerifyMix(int start,int end,bool mic)
        {
            int output=Peak(800,start,end),input=Peak(1200,start,end);
            Check(output>1000 && (mic?input>1000:input<300),
                $"{tag} frames {start}..{end} 800 Hz {output}, 1200 Hz {input}");
        }
        VerifyMix(1,total==0?Math.Min(12,frames-1):first-1,true);
        if (tag is "F09-15 stall" or "F09-15 quick-stall")
        {
            VerifyMix(24,44,false);
            VerifyMix(59,66,true);
            VerifyMix(72,(total==0?frames:first)-2,false);
        }
        if (total>first) VerifyMix(first+2,total-1,true);
    }
}
#endif
