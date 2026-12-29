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
    // W23's green lavfi frame is the only video source. A full-frame opaque
    // layer on the paused annotation board supplies the changing test cards.
    internal async Task CheckRecordPauses(IClassicDesktopStyleApplicationLifetime app)
    {
        if (!OperatingSystem.IsWindows() || app.MainWindow!=this || IsVisible || registered.Count!=0 ||
            canReactivate || tray!=null || source!=null || TestRecordDialog || capturing || editingVideo ||
            Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any() ||
            Environment.GetEnvironmentVariable("FLYPIN_TEST_SYNC_WINDOW")!=null ||
            !File.Exists(Path.Combine(AppContext.BaseDirectory,"pattern-test-only")) ||
            !RecordingToolbar.Available || RecordingToolbar.DropPatternInput!=null)
            throw new IOException("Requires a detached Windows diagnostic pattern worker");
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token=limit.Token;
        string target=Directory.CreateDirectory(Path.Combine(Root,"two-pauses")).FullName;
        string movie=Path.Combine(target,"three-segments.mp4");
        Folder.Text=target;
        using var frame=new SKBitmap(1280,720);
        frame.Erase(SKColors.Teal);
        var running=UseSelection(frame,new PixelRect(0,0,1280,720),new PixelRect(40,40,320,160),
            null,true,null,windowsPattern:true);
        var options=await ChooseRecordingFixture(app,running,3,0,0,token);
        if (options.Source!=3 || options.Camera!=null || options.Clicks || options.SupportsCommands ||
            Environment.GetEnvironmentVariable("FLYPIN_TEST_SYNC_WINDOW")!=null)
            throw new IOException("Unexpected recording input");
        static void Press(Button button)
        {
            if (!button.IsEffectivelyEnabled || !button.IsEffectivelyVisible)
                throw new IOException("Inactive command "+button.Content);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        Window? Bar()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="FlyPin · 录屏");
        Button? Find(string name)=>Bar()?.GetVisualDescendants().OfType<Button>()
            .SingleOrDefault(b=>b.IsEffectivelyVisible && b.IsEffectivelyEnabled && b.Content as string==name);
        string? Status()=>Bar()?.GetVisualDescendants().OfType<TextBlock>()
            .Select(t=>t.Text).FirstOrDefault(s=>s?.StartsWith("录制中")==true || s?.StartsWith("已暂停")==true);
        async Task Wait(Func<bool> ready,string stage)
        {
            for(int i=0;i<240 && !ready() && !running.IsCompleted;i++) await Task.Delay(40,token);
            if (running.IsCompleted) await running;
            if (!ready()) throw new IOException("F09-10 "+stage+" "+Message.Text+" "+Status());
        }
        Press(options.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="start"));
        bool Live()=>Find("暂停")!=null && Status()?.StartsWith("录制中")==true;
        await Wait(()=>Live() && RecordingToolbar.DropPatternInput!=null,"pattern recording");
        string session=Directory.GetDirectories(Path.Combine(Root,"env","temp"),".FlyPin-*").Single();
        string[] Clips()=>Directory.GetFiles(session,"clip-*.mkv").Order(StringComparer.Ordinal).ToArray();
        static int Frames(string clip)=>int.Parse(Path.GetFileNameWithoutExtension(clip).Split('-')[2]);
        var sealedFiles=new Dictionary<string,byte[]>();
        var counts=new List<int>(3);
        void KeepSegment()
        {
            var clips=Clips();
            if (clips.Length!=counts.Count+1 || clips.Take(counts.Count).Any(c=>
                !sealedFiles.TryGetValue(c,out var bytes) || !File.ReadAllBytes(c).SequenceEqual(bytes)))
                throw new IOException("A previously sealed clip changed or a segment was dropped");
            var file=clips[^1];
            int count=Frames(file);
            if (count<7 || Directory.EnumerateFiles(session,"*.part.mkv").Any())
                throw new IOException("Segment not sealed: "+Path.GetFileName(file));
            counts.Add(count);
            sealedFiles.Add(file,File.ReadAllBytes(file));
        }
        for (int cut=1;cut<=2;cut++)
        {
            await Task.Delay(1200,token);
            Press(Find("暂停")!);
            await Wait(()=>Find("继续")!=null && Status()?.StartsWith("已暂停")==true,"pause "+cut);
            KeepSegment();
            int boundary=counts.Sum();
            string? paused=Status();
            string sound=cut==1?"关闭麦克风":"开启麦克风";
            string after=cut==1?"开启麦克风":"关闭麦克风";
            Press(Find(sound)!);
            await Wait(()=>Find(after)!=null && Find("继续")!=null,"mute state "+cut);
            Press(Find("标注")!);
            RecordingInkBoard? Board()=>app.Windows.OfType<RecordingInkBoard>()
                .SingleOrDefault(b=>b.IsVisible && b.Title!="录制标注");
            await Wait(()=>Board()!=null,"paused annotation board");
            var board=Board()!;
            void Card(SKColor color,string name)
            {
                board.PauseTestCard(color);
                string file=Path.Combine(session,$"ink-{boundary:D10}.png");
                using var layer=SKBitmap.Decode(file);
                if (layer==null || layer.Width!=320 || layer.Height!=160 || layer.GetPixel(160,80)!=color)
                    throw new IOException($"Missing {name} at boundary {boundary}");
                File.Copy(file,Path.Combine(Root,$"cut-{cut}-{name}.png"));
            }
            Card(cut==1?SKColors.Red:SKColors.Magenta,"paused");
            // Leave the temporary image up for more than five frame periods.
            // Neither the annotation time nor the segment count may advance.
            await Task.Delay(520,token);
            Card(cut==1?SKColors.Blue:SKColors.Yellow,"resume");
            board.Close();
            Check(paused==Status() && Find("继续")!=null && Find("暂停")==null &&
                Clips().Length==cut && Directory.GetFiles(session,"ink-*.png").Length==cut+1 && !File.Exists(movie),
                $"F09-10 pause {cut} held {boundary} frames across two different synthetic cards; {after} available");
            Press(Find("继续")!);
            await Wait(()=>Live() && Find(after)!=null,"resume "+cut);
        }
        await Task.Delay(1200,token);
        Press(Find("停止并剪辑")!);
        VideoExportDialog? Editor()=>app.Windows.OfType<VideoExportDialog>().SingleOrDefault(w=>w.IsVisible);
        await Wait(()=>Editor()!=null,"edit all three segments");
        var editor=Editor()!;
        await editor.ClipReady(token);
        KeepSegment();
        Check(counts.Count==3 && !File.Exists(movie),
            "F09-10 three sealed segments, earlier segments byte-identical: "+string.Join(",",counts));
        await editor.Export(movie).WaitAsync(token);
        await running.WaitAsync(token);
        if (editor.LastExport!=movie || lastRecording!=movie || RecordingToolbar.DropPatternInput!=null)
            throw new IOException("Unexpected pause export result");
        await InspectPauseMovie(movie,counts.ToArray(),token);
    }

    private static async Task InspectPauseMovie(string movie,int[] counts,CancellationToken token)
    {
        string rgb=movie+".rgb",pcm=movie+".pcm";
        var info=new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"env","bin","ffmpeg.exe"))
        {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,
            ArgumentList={"-nostdin","-n","-v","error","-protocol_whitelist","file","-i",movie,
                "-map","0:v:0","-an","-fps_mode","passthrough","-pix_fmt","rgb24","-f","rawvideo",rgb,
                "-map","0:a:0","-vn","-ac","1","-ar","48000","-f","s16le",pcm}
        };
        info.Environment.Remove("FFREPORT");
        if (!await FlyPin.Core.VideoExport.Encode(info,token)) throw new IOException("Cannot decode pause outputs");
        byte[] video=await File.ReadAllBytesAsync(rgb,token), audio=await File.ReadAllBytesAsync(pcm,token);
        File.Delete(rgb);
        File.Delete(pcm);
        const int stride=320*160*3;
        int frames=counts.Sum();
        Check(video.Length==frames*stride && Math.Abs(audio.Length/96000d-frames/12d)<.05,
            $"F09-10 decoded {video.Length/stride}/{frames} frames and {audio.Length/2} mono samples at 48 kHz");
        // Only the synthetic system source has a known continuous 800 Hz tone.
        // Probe both sides of the cut, including the frames excluded below.
        foreach (int cut in new[] { counts[0], counts[0]+counts[1] })
        {
            int quiet=0,longest=0,minimumPeak=int.MaxValue;
            for (int offset=-4800;offset<4800;offset+=240)
            {
                int peak=0;
                for (int j=0;j<240;j++)
                {
                    int pos=2*(cut*4000+offset+j);
                    int sample=BinaryPrimitives.ReadInt16LittleEndian(audio.AsSpan(pos,2));
                    peak=Math.Max(peak,Math.Abs(sample));
                }
                minimumPeak=Math.Min(minimumPeak,peak);
                quiet=peak<400 ? quiet+5 : 0;
                longest=Math.Max(longest,quiet);
            }
            Check(longest<=10,
                $"F09-10 cut {cut} +/-100 ms; 5 ms windows, minimum peak {minimumPeak}, longest quiet span {longest} ms");
        }
        // At 12 fps, use the central 75 ms of each interior video frame.
        // Both test tones have an integer number of cycles in this window.
        int Tone(int at,int hz)
        {
            double re=0,im=0;
            for (int i=0;i<3600;i++)
            {
                int sample=BinaryPrimitives.ReadInt16LittleEndian(audio.AsSpan((at*4000+200+i)*2,2));
                double phase=Math.Tau*hz*i/48000d;
                re+=sample*Math.Cos(phase);
                im+=sample*Math.Sin(phase);
            }
            return (int)(Math.Sqrt(re*re+im*im)/1800);
        }
        // A pause-time mute must also drop microphone samples from the
        // previous partial frame. Loopback still spans this same boundary.
        int mutedStart=counts[0];
        Check(Tone(mutedStart,800)>1000 && Tone(mutedStart,1200)<350,
            $"F09-10 muted first frame: 800 Hz {Tone(mutedStart,800)} / 1200 Hz {Tone(mutedStart,1200)}");
        int start=0;
        SKColor[] cards=[SKColors.Green,SKColors.Blue,SKColors.Yellow];
        for (int n=0;n<counts.Length;n++)
        {
            int end=start+counts[n];
            var expected=cards[n];
            for (int f=start;f<end;f++)
            for (int pos=f*stride;pos<(f+1)*stride;pos+=3)
            {
                int r=video[pos],g=video[pos+1],b=video[pos+2];
                if (Math.Abs(r-expected.Red)>20 || Math.Abs(g-expected.Green)>20 || Math.Abs(b-expected.Blue)>20)
                    throw new IOException($"F09-10 frame {f}, pixel {(pos%stride)/3}: RGB {r},{g},{b}, expected {expected}");
            }
            int[] ticks=Enumerable.Range(start+1,counts[n]-2).ToArray();
            int[] system=ticks.Select(i=>Tone(i,800)).ToArray();
            int[] mic=ticks.Select(i=>Tone(i,1200)).ToArray();
            Check(system.Min()>1000 && (n==1 ? mic.Max()<300 : mic.Min()>1000),
                $"F09-10 frames [{start},{end}) entirely {expected}; 800 Hz {system.Min()}..{system.Max()}, "+
                $"1200 Hz {mic.Min()}..{mic.Max()} excluding one boundary frame at each end");
            start=end;
        }
    }
}

internal sealed partial class RecordingInkBoard
{
    internal void PauseTestCard(SKColor argb)
    {
        uint color=(uint)argb.Alpha<<24 | (uint)argb.Red<<16 | (uint)argb.Green<<8 | argb.Blue;
        if (!IsVisible || overlay!=default || size!=new PixelSize(320,160) ||
            !Apply([new PinMark(PinTool.Cover,color,1,[new(0,0),new(size.Width,size.Height)])]))
            throw new IOException("Cannot publish paused test card");
    }
}
#endif
