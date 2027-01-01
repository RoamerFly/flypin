#if CLASSIC_NATIVE && FLYPIN_DIAGNOSTICS
using System.Buffers.Binary;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FlyPin.Core;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // The mixed 800/1200 Hz case is already decoded by RecordLossCase.
    // Keep the same Windows diagnostics worker and prohibit its optional
    // window source. No input device or live desktop is involved.
    internal async Task CheckRecordRoutes(IClassicDesktopStyleApplicationLifetime app)
    {
        if (!OperatingSystem.IsWindows() || app.MainWindow!=this || IsVisible || registered.Count!=0 ||
            canReactivate || tray!=null || source!=null || TestRecordDialog || capturing || editingVideo ||
            Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any() ||
            Environment.GetEnvironmentVariable("FLYPIN_TEST_SYNC_WINDOW")!=null ||
            !File.Exists(Path.Combine(AppContext.BaseDirectory,"pattern-test-only")) || !RecordingToolbar.Available)
            throw new IOException("An isolated Windows diagnostics pattern worker is required");
        string[] all=["silent","system","mic"];
        var routes=Environment.GetEnvironmentVariable("FLYPIN_RECORD_ROUTES")?.Split(',') ?? all;
        if (routes.Except(all).Any() || routes.Distinct().Count()!=routes.Length)
            throw new ArgumentException("Unexpected audio route");
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token=timeout.Token;
        foreach (string route in routes)
        {
            int mode=Array.IndexOf(all,route);
            string label="F09-06 "+route;
            string target=Directory.CreateDirectory(Path.Combine(Root,"route-"+route)).FullName;
            string movie=Path.Combine(target,"recording.mp4");
            Folder.Text=target;
            using var frame=new SKBitmap(1280,720);
            frame.Erase(SKColors.Teal);
            var running=UseSelection(frame,new PixelRect(0,0,1280,720),new PixelRect(40,40,320,160),
                null,true,null,windowsPattern:true);
            var options=await ChooseRecordingFixture(app,running,mode,0,0,token);
            T Field<T>(string id) where T : Control => options.GetVisualDescendants().OfType<T>().Single(x=>x.Name==id);
            Check(options.Source==mode && Field<CheckBox>("systemAudio").IsChecked==(mode==1) &&
                Field<CheckBox>("microphone").IsChecked==(mode==2) &&
                Field<ComboBox>("systemAudioDevice").IsEnabled==(mode==1) &&
                Field<ComboBox>("microphoneDevice").IsEnabled==(mode==2) &&
                Field<CheckBox>("quick").IsChecked!=true && options.Camera==null && !options.Clicks,
                label+" recording dialog switches and device lists agree");
            static void Press(Button button)
            {
                if (!button.IsEffectivelyEnabled || !button.IsEffectivelyVisible)
                    throw new IOException("Unavailable recording command "+button.Content);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            async Task Wait(Func<bool> ready,string step)
            {
                for (int i=0;i<240 && !ready() && !running.IsCompleted;i++) await Task.Delay(40,token);
                if (running.IsCompleted) await running;
                if (!ready()) throw new IOException(label+" "+step+" "+Message.Text);
            }
            Button? Finish()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="FlyPin · 录屏")
                ?.GetVisualDescendants().OfType<Button>().SingleOrDefault(b=>b.IsEffectivelyEnabled &&
                    b.IsEffectivelyVisible && b.Content as string=="停止并剪辑");
            Press(Field<Button>("start"));
            await Wait(()=>Finish()!=null,"start");
            await Task.Delay(1250,token);
            Press(Finish()!);
            VideoExportDialog? Editor()=>app.Windows.OfType<VideoExportDialog>().SingleOrDefault(w=>w.IsVisible);
            await Wait(()=>Editor()!=null,"stop");
            var editor=Editor()!;
            await editor.ClipReady(token);
            string session=Directory.GetDirectories(Path.Combine(Root,"env","temp"),".FlyPin-*").Single();
            string clip=Directory.GetFiles(session,"clip-*.mkv").Single();
            int frames=int.Parse(Path.GetFileNameWithoutExtension(clip).Split('-')[2]);
            Check(frames>=10 && File.ReadAllText(Path.Combine(session,"format.txt"))==
                (mode==0?"ffv1-12-silent":"ffv1-12-pcm48-stereo"),label+" sealed session profile, frames "+frames);
            await editor.Export(movie).WaitAsync(token);
            if (editor.LastExport!=movie) throw new IOException(label+" failed export");
            await running.WaitAsync(token);
            if (lastRecording!=movie || !File.Exists(movie)) throw new IOException(label+" missing MP4");
            await DecodeRecordingRoute(movie,mode,frames,label,token);
        }
    }

    private static async Task DecodeRecordingRoute(string movie,int mode,int frames,string label,CancellationToken token)
    {
        string gray=movie+".gray",pcm=movie+".pcm";
        var info=new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"env","bin","ffmpeg.exe"))
        {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,
            ArgumentList={"-hide_banner","-nostdin","-nostats","-n","-v","info","-protocol_whitelist","file","-i",movie,
                "-map","0:v:0","-an","-fps_mode","passthrough","-pix_fmt","gray","-f","rawvideo",gray}
        };
        if (mode!=0)
            foreach (var arg in new[]{"-map","0:a:0","-vn","-ac","1","-ar","48000","-f","s16le",pcm})
                info.ArgumentList.Add(arg);
        info.Environment.Remove("FFREPORT");
        info.Environment["AV_LOG_FORCE_NOCOLOR"]="1";
        using var decoder=Process.Start(info) ?? throw new IOException("Missing isolated decoder");
        var diagnostics=decoder.StandardError.ReadToEndAsync(token);
        try { await decoder.WaitForExitAsync(token); }
        finally { VideoPreview.Stop(decoder); }
        string log=await diagnostics;
        await File.WriteAllTextAsync(movie+".txt",log,token);
        int mapping=log.IndexOf("Stream mapping:",StringComparison.Ordinal);
        if (decoder.ExitCode!=0 || mapping<0) throw new IOException(label+" FFmpeg input stream list missing");
        // Count input streams independently of the selected output maps.
        // A muted AAC track does not qualify as recording without audio.
        var streams=log[..mapping].Split('\n').Where(s=>s.TrimStart().StartsWith("Stream #0:",StringComparison.Ordinal)).ToArray();
        int audioTracks=streams.Count(s=>s.Contains("Audio:",StringComparison.Ordinal));
        Check(streams.Count(s=>s.Contains("Video:",StringComparison.Ordinal))==1 && audioTracks==(mode==0?0:1) &&
            new FileInfo(gray).Length==frames*320L*160,label+" decoded all "+frames+" frames, MP4 audio tracks "+audioTracks);
        File.Delete(gray);
        if (mode==0) return;
        var audio=await File.ReadAllBytesAsync(pcm,token);
        File.Delete(pcm);
        if (Math.Abs(audio.Length/96000d-frames/12d)>=.05) throw new IOException(label+" truncated audio");
        // Inspect each 100 ms window away from encoder priming and padding.
        // The inactive tone must remain absent even in the loudest window.
        int Peak(int hz)
        {
            double maximum=0;
            for (int start=4800;start+4800<=audio.Length/2-4800;start+=4800)
            {
                double re=0,im=0;
                for (int i=0;i<4800;i++)
                {
                    int sample=BinaryPrimitives.ReadInt16LittleEndian(audio.AsSpan(2*(start+i),2));
                    double phase=Math.Tau*hz*i/48000d;
                    re+=sample*Math.Cos(phase);
                    im+=sample*Math.Sin(phase);
                }
                maximum=Math.Max(maximum,Math.Sqrt(re*re+im*im)/2400);
            }
            return (int)maximum;
        }
        int system=Peak(800),mic=Peak(1200);
        Check(mode==1?system>1000 && mic<300:mic>1000 && system<300,
            $"{label} decoded 800 Hz {system}, 1200 Hz {mic}");
    }
}
#endif
