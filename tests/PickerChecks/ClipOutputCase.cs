#if CLASSIC_NATIVE
using System.Buffers.Binary;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using FlyPin.Core;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // Continue S92 at export. The source is entirely generated here. Its
    // six-bit frame markers match ClipKeysCase. White flashes at 1s and 3s
    // identify the centres of the distinct 1000Hz and 1500Hz test pulses.
    internal async Task CheckClipOutput(IClassicDesktopStyleApplicationLifetime app)
    {
        if (app.MainWindow!=this || !workbench || editingVideo || capturing || IsVisible || canReactivate ||
            registered.Count!=0 || tray!=null || source!=null || Portable.Data!=Path.Combine(Root,"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("An isolated clip editor is required");
        string[] all=["speed","formats"];
        var routes=Environment.GetEnvironmentVariable("FLYPIN_CLIP_OUTPUT")?.Split(',') ?? all;
        if (routes.Except(all).Any() || routes.Distinct().Count()!=routes.Length)
            throw new ArgumentException("Unexpected clip output route");
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(31));
        var token=deadline.Token;
        string tool=Path.Combine(AppContext.BaseDirectory,"env","bin",OperatingSystem.IsWindows()?"ffmpeg.exe":"ffmpeg");
        if (!File.Exists(tool)) throw new IOException("Missing packaged FFmpeg");
        var session=Directory.CreateDirectory(Path.Combine(Root,".FlyPin-"+Guid.NewGuid().ToString("N"))).FullName;
        string clip=Path.Combine(session,"clip-000000-0000000048.mkv");
        string raw=Path.Combine(Root,"fixture.gray"), tones=Path.Combine(Root,"fixture.pcm");
        ProcessStartInfo Media(params string[] args)
        {
            var info=new ProcessStartInfo(tool) { UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,
                ArgumentList={"-hide_banner","-nostdin","-nostats","-n","-protocol_whitelist","file"} };
            info.Environment.Remove("FFREPORT");
            info.Environment["AV_LOG_FORCE_NOCOLOR"]="1";
            foreach (var arg in args) info.ArgumentList.Add(arg);
            return info;
        }
        const int width=192,height=108,stride=width*height;
        var pictures=new byte[48*stride];
        for (int i=0;i<pictures.Length;i++)
        {
            int frame=i/stride,x=i%width,y=i/width%height;
            bool white=y is >=78 and <96 ? frame==12 && x<96 || frame==36 && x>=96 :
                (frame & (1<<(x/32)))!=0;
            pictures[i]=white ? (byte)232 : (byte)24;
        }
        var samples=new byte[4*48000*2];
        for (int i=0;i<samples.Length/2;i++)
        {
            double t=i/48000d,dt=t-(t<2?1:3);
            double envelope=Math.Abs(dt)<.3 ? .5+.5*Math.Cos(Math.PI*dt/.3) : 0;
            short sample=(short)(14000*envelope*Math.Sin(2*Math.PI*(t<2?1000:1500)*t));
            BinaryPrimitives.WriteInt16LittleEndian(samples.AsSpan(i*2),sample);
        }
        await File.WriteAllBytesAsync(raw,pictures,token);
        await File.WriteAllBytesAsync(tones,samples,token);
        var create=Media("-f","rawvideo","-pixel_format","gray","-video_size","192x108","-framerate","12","-i",raw,
            "-protocol_whitelist","file","-f","s16le","-ar","48000","-ac","1","-i",tones,
            "-c:v","ffv1","-pix_fmt","yuv420p","-c:a","pcm_s16le",clip);
        if (!await VideoExport.Encode(create,token)) throw new IOException("Synthetic clip generation failed");
        File.Delete(raw);
        File.Delete(tones);
        var draft=new RecordingDraft(session,new PixelSize(width,height),48,true,false);

        async Task<string> Produce(int index,string extension,bool trim)
        {
            string path=Path.Combine(Root,(trim?"formats":"speed-"+index)+"."+extension);
            var editing=EditStoppedRecording(draft);
            VideoExportDialog? editor;
            while ((editor=app.Windows.OfType<VideoExportDialog>().SingleOrDefault(w=>w.IsVisible))==null)
            {
                if (editing.IsCompleted) throw new IOException("Missing session editor "+await editing);
                await Task.Delay(20,token);
            }
            try
            {
                await editor.ClipReady(token);
                await editor.ProduceClip(path,index,trim,token);
                if (await editing.WaitAsync(token)!=path) throw new IOException("Unexpected recording output");
            }
            finally { editor.CloseClipFixture(); }
            return path;
        }

        async Task VerifyMovie(string movie,int fps,int first,int count,bool effects)
        {
            string rgb=movie+".rgb",pcm=movie+".pcm";
            // Preserve decoded stream timing, including a non-zero audio
            // start, rather than aligning the two raw buffers by hand.
            var info=Media("-i",movie,"-map","0:v:0","-an","-fps_mode","passthrough","-pix_fmt","rgb24",
                "-f","rawvideo",rgb,"-map","0:a:0","-vn","-af","aresample=48000:first_pts=0",
                "-ac","1","-c:a","pcm_s16le","-f","s16le",pcm);
            using var decoder=Process.Start(info) ?? throw new IOException("Missing video decoder");
            var timing=VideoPreview.ReadTiming(decoder.StandardError.BaseStream,token);
            try { await decoder.WaitForExitAsync(token); }
            finally { VideoPreview.Stop(decoder); }
            var metadata=await timing;
            if (decoder.ExitCode!=0) throw new IOException("Cannot decode video and audio "+movie);
            var frames=await File.ReadAllBytesAsync(rgb,token);
            var sound=await File.ReadAllBytesAsync(pcm,token);
            File.Delete(rgb);
            File.Delete(pcm);
            string label=(effects?"F09-22 ":"F09-23 ")+(fps/12d)+"x MP4";
            double expected=count/(double)fps,audioSeconds=sound.Length/96000d;
            Check(frames.Length==count*stride*3 && metadata.Fps==fps && Math.Abs(metadata.Seconds-expected)<=.025 &&
                Math.Abs(audioSeconds-expected)<=.04,
                $"{label} {frames.Length/(stride*3)} frames at {metadata.Fps} fps, duration {metadata.Seconds}s, PCM {audioSeconds:F4}s");
            var flash=new[]{-1,-1};
            int maxError=0;
            var stamps=new List<string>();
            for (int n=0;n<count;n++)
            {
                SKColor Pixel(int x,int y)
                {
                    int at=(n*stride+y*width+x)*3;
                    return new(frames[at],frames[at+1],frames[at+2]);
                }
                int id=ReadClipNumber(bit=>Pixel(bit*32+16,54).Green);
                if (id!=first+n) throw new IOException($"{label} actual frame {id}, expected {first+n}");
                for (int j=0;j<2;j++)
                {
                    bool white=Pixel(48+j*96,86).Green>=192;
                    if (white!=(id==12+j*24)) throw new IOException($"{label} wrong flash in frame {id}");
                    if (white) flash[j]=n;
                }
                if (!effects) continue;
                int green=0;
                for (int x=0;x<width;x++)
                {
                    var color=Pixel(x,107);
                    if (color.Green>150 && color.Green>color.Red+55 && color.Blue>color.Red+24) green++;
                }
                maxError=Math.Max(maxError,Math.Abs(green-width*(n+1)/count));
                if (n%12==0 || n==count-1)
                {
                    var stamp=VideoExportDialog.OutputTimestamp(Pixel);
                    if (stamp!=(n*1000/fps).ToString("D9"))
                        throw new IOException($"{label} frame {n} unexpected clock {stamp}");
                    stamps.Add(stamp);
                }
            }
            if (effects) Check(maxError<=2,$"{label} all frame IDs, progress max error {maxError}px, HHMMSSmmm {string.Join(",",stamps)}");
            for (int j=0;j<2;j++)
            {
                int hz=1000+j*500;
                var centre=ClipPulseTime(sound,hz);
                double delta=centre-flash[j]/(double)fps;
                Check(flash[j]>=0 && Math.Abs(delta)<=.12,
                    $"{label} flash {flash[j]} at {flash[j]/(double)fps:F4}s, {hz}Hz at {centre:F4}s, offset {delta*1000:F1}ms");
            }
        }
        Show();
        try
        {
            if (routes.Contains("speed"))
            {
                int[] fps=[3,6,12,18,24,48];
                for (int index=0;index<fps.Length;index++)
                    await VerifyMovie(await Produce(index,"mp4",false),fps[index],0,48,true);
            }
            if (routes.Contains("formats"))
            {
                await VerifyMovie(await Produce(1,"mp4",true),6,6,36,false);
                foreach (var ext in new[]{"gif","webp"})
                    VerifyClipAnimation(await Produce(1,ext,true),ext);
            }
        }
        finally { Hide(); }
    }

    private static double ClipPulseTime(byte[] sound,int hz)
    {
        // Each 10 ms bin holds an integer number of periods of both tones.
        // Correlate at the original pitch, then take the energy centroid.
        const int bin=480;
        var cosine=new double[bin];
        var sine=new double[bin];
        for (int i=0;i<bin;i++) (sine[i],cosine[i])=Math.SinCos(2*Math.PI*hz*i/48000);
        double weight=0,moment=0,peak=0;
        for (int pos=0;pos+bin<=sound.Length/2;pos+=bin)
        {
            double re=0,im=0;
            for (int j=0;j<bin;j++)
            {
                int v=BinaryPrimitives.ReadInt16LittleEndian(sound.AsSpan((pos+j)*2));
                re+=cosine[j]*v;
                im+=sine[j]*v;
            }
            double power=(re*re+im*im)/(bin*bin);
            if (power<250*250) continue;
            peak=Math.Max(peak,power);
            weight+=power;
            moment+=power*(pos+bin/2);
        }
        if (peak<1000*1000) throw new IOException($"No audible {hz}Hz pulse");
        return moment/weight/48000;
    }

    private static void VerifyClipAnimation(string path,string ext)
    {
        // Decode the actual image containers; FFmpeg builds without an
        // animated WebP demuxer can otherwise report just one poster frame.
        using var input=File.OpenRead(path);
        using var codec=SKCodec.Create(input) ?? throw new IOException("Unreadable "+ext);
        var kind=ext=="gif"?SKEncodedImageFormat.Gif:SKEncodedImageFormat.Webp;
        if (codec.EncodedFormat!=kind || codec.Info.Width!=192 || codec.Info.Height!=108 || codec.FrameCount!=36)
            throw new IOException($"Unexpected {codec.EncodedFormat} stream, {codec.FrameCount} frames");
        using var image=new SKBitmap(192,108,SKColorType.Bgra8888,SKAlphaType.Premul);
        var descriptors=codec.FrameInfo;
        var ids=new List<int>();
        for (int i=0;i<descriptors.Length;i++)
        {
            bool reuse=i>0 && descriptors[i].RequiredFrame>=0 &&
                descriptors[i-1].DisposalMethod!=SKCodecAnimationDisposalMethod.RestorePrevious;
            var options=reuse ? new SKCodecOptions(i,i-1) : new SKCodecOptions(i);
            if (codec.GetPixels(image.Info,image.GetPixels(),image.RowBytes,options)!=SKCodecResult.Success)
                throw new IOException($"Cannot decode {ext} frame {i}");
            ids.Add(ReadClipNumber(bit=>image.GetPixel(bit*32+16,54).Green));
        }
        Check(descriptors.All(d=>d.Duration>0) && ids.SequenceEqual(Enumerable.Range(6,36)),
            $"F09-23 image-only {kind} animation {descriptors.Sum(d=>d.Duration)} ms, decoded {string.Join(",",ids)}");
    }

    private sealed partial class VideoExportDialog
    {
        internal static string OutputTimestamp(Func<int,int,SKColor> pixel)=>DecodeClipClock(pixel);

        internal async Task ProduceClip(string file,int index,bool trim,CancellationToken token)
        {
            if (draft==null || !export.IsEffectivelyEnabled || export.Content as string!="导出文件…")
                throw new IOException("Expected the stopped session export command");
            if (trim)
            {
                void Move(Key key)=>cursor.RaiseEvent(new KeyEventArgs { Key=key,RoutedEvent=InputElement.KeyDownEvent });
                for (int i=0;i<6;i++) Move(Key.Right);
                PressClip(startHere);
                Move(Key.End);
                for (int i=0;i<6;i++) Move(Key.Left);
                PressClip(endHere);
            }
            speed.SelectedIndex=index;
            clock.IsChecked=progress.IsChecked=!trim;
            // Supply only the isolated Save-As result. Retain the real
            // editor's extension selection, timeline, encoder and commit.
            await Export(RecordingDestination.Validate(file,false)).WaitAsync(token);
            if (LastExport!=file) throw new IOException("Clip export failed: "+feedback.Text);
        }
    }
}
#endif
