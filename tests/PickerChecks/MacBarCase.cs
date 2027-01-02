#if CLASSIC_NATIVE
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    [DllImport("libMacStatusInput.dylib",EntryPoint="statusPoint")]
    private static extern int MacRecordingStatusPoint(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string tip,int bind,out int x,out int y);

    internal async Task CheckMacBar(IClassicDesktopStyleApplicationLifetime app)
    {
        static string? Env(string key)=>Environment.GetEnvironmentVariable(key);
        string mode=Env("FLYPIN_MAC_BAR") ?? "";
        bool full=mode=="full", narrow=mode=="narrow", compact=full || narrow;
        var rid=ProfileTestDesktop.RequireProfileDesktop();
        bool portrait=narrow && Env("FLYPIN_NATIVE_PORTRAIT")=="1";
        // Like 1.0.1 CaptureTools.cs:286, reserve a full toolbar on the
        // other monitor when recording the narrow secondary display.
        if (portrait) compact=false;
        bool mutedReconnect=Env("FLYPIN_MAC_MUTED_RECONNECT")=="1";
        bool micLoss=(portrait || mutedReconnect) && Env("FLYPIN_MAC_MULTI_ROUTE")=="micloss";
        bool encoder=portrait && Env("FLYPIN_MAC_MULTI_ROUTE")=="encoderchange";
        bool encoderAudio=Env("FLYPIN_MAC_ENCODER_AUDIO")=="1";
        if (encoderAudio && (!encoder || Env("FLYPIN_TEST_MIC")!="tone"))
            throw new IOException("Encoder audio requires the native portrait timer and virtual microphone");
        bool mutedRetake=Env("FLYPIN_MAC_MUTED_RETAKE")=="1";
        bool micFailure=Env("FLYPIN_TEST_MIC_OPEN")=="failure";
        bool micOpenTest=micFailure || Env("FLYPIN_TEST_MIC_OPEN")=="denied";
        if (micOpenTest && (mode!="normal" || Env("MAC_CASES")!="capture-mac-bar-normal" ||
            Env("FLYPIN_TEST_MIC")!="tone"))
            throw new IOException("Expected isolated Mac microphone open fixture");
        bool withMic=micLoss || encoderAudio || mutedRetake || micOpenTest;
        bool reconnect=portrait && Env("FLYPIN_MAC_MULTI_ROUTE")=="reconnect";
        bool quickLoss=portrait && Env("FLYPIN_MAC_QUICK_LOSS")=="1";
        bool quickBoard=Env("FLYPIN_MAC_QUICK_BOARD")=="1";
        if (quickBoard && (mode!="normal" || withMic || Env("MAC_CASES")!="capture-mac-bar-normal"))
            throw new IOException("Quick board requires the isolated normal Mac controller");
        bool disconnect=portrait && Env("FLYPIN_MAC_MULTI_ROUTE")=="recordchange";
        bool wholeSide=portrait && Env("FLYPIN_PORTRAIT_FULL")=="1";
        bool retinaBar=portrait && Env("FLYPIN_RETINA_BAR")=="1";
        bool retinaInk=retinaBar && Env("FLYPIN_RETINA_INK")=="1";
        bool wideRetina=retinaBar && rid=="osx-arm64";
        var native=MacPointer.ActiveDisplays();
        var monitor=Screens.All.SingleOrDefault(m=>portrait
            ? m.Bounds.Size==(wideRetina ? new PixelSize(800,600) : new PixelSize(390,840)) : m.Bounds.Position==default);
        if (!OperatingSystem.IsMacOS() || mode is not ("normal" or "full" or "narrow") || rid!=Env("RID") ||
            Path.GetFileName(Root)!="capture-mac-bar-"+mode ||
            Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)!=
                Path.Combine(Env("GITHUB_WORKSPACE")!,"artifacts","checks","bin","FlyPin.Save","release") ||
            app.MainWindow!=this || IsVisible || canReactivate || tray!=null || source!=null || capturing ||
            registered.Count!=0 || testRecordingPause!=null || recordingPause!=null || TestRecordDialog ||
            !RecordingToolbar.Available || RecordingHost.Fixture || Portable.Data!=Path.Combine(Root,"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any() || !MacPointer.MacPauseAllowed() ||
            monitor==null || Screens.All.Count!=(portrait?2:1) || native.Length!=Screens.All.Count ||
            !native.Contains(monitor.Bounds) || monitor.Scaling is not (1 or 2) ||
            retinaBar && wholeSide ||
            portrait && (!wideRetina && monitor.WorkingArea.Width>=446 || monitor.Bounds.Position==default))
            throw new IOException("Isolated Mac recording desktop required");
        // Require the preflight-only ScreenCaptureKit child and virtual mic
        // built by mac_pause_audio.py. No test on the user's installed app.
        string tools=Path.Combine(AppContext.BaseDirectory,"env","recorder");
        var hashes=File.ReadAllLines(Path.Combine(tools,"mac-pause-fixtures.txt"));
        foreach (var (file,index) in new[]{("FlyPin.Capture",0),("FlyPin.Microphone",1)})
        {
            var input=new FileInfo(Path.Combine(tools,file));
            if (input.LinkTarget!=null || Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(input.FullName)))!=hashes[index])
                throw new IOException("Expected the staged native "+file);
        }
        if (micOpenTest && File.ReadAllBytes(Path.Combine(tools,"FlyPin.Microphone")).AsSpan()
                .IndexOf("FLYPIN_TEST_MIC_OPEN"u8)<0)
            throw new IOException("Refusing a non-fixture microphone helper");
        var screen=monitor.Bounds;
        // Screen.Scaling on macOS describes desktop points. Verify the
        // requested display mode against both the backing and captured pixels.
        int scale=retinaBar ? 2 : (int)monitor.Scaling;
        if (retinaBar && (MacPointer.CombinedFrame(native,out var low)==null ||
            low.Length!=1 || low[0].Position!=default))
            throw new IOException("Expected mixed-density recording desktop");
        var work=monitor.WorkingArea;
        var controlsWork=portrait ? Screens.All.Single(m=>m.Bounds.Position==default).WorkingArea : work;
        bool simulated=narrow && work.Width>=446;
        if (narrow)
        {
            if (MacRecordingWorkspace.TestWork!=null || work.Width<300 || work.Height<480 || !screen.Contains(work))
                throw new IOException($"Unexpected narrow test work area {work}");
            if (simulated)
            {
                int h=Math.Min(600,work.Height-24);
                work=new PixelRect(work.X+(work.Width-390)*2/3,work.Y+(work.Height-h)/3,390,h);
            }
            Console.WriteLine($"::notice title=Mac F09-09 work::screen={screen} actual={monitor.WorkingArea} "+
                $"effective={work} simulated={simulated} {MacPointer.MacModeSummary()}");
        }
        var area=full || wholeSide ? screen : narrow ? new PixelRect(work.X+(work.Width-260)/2,work.Bottom-240,260,128)
            : new PixelRect(work.X+52,work.Y+65,320,128);
        var pixels=new PixelRect((area.X-screen.X)*scale,(area.Y-screen.Y)*scale,area.Width*scale,area.Height*scale);
        var size=new PixelSize(screen.Width*scale,screen.Height*scale);
        bool scope=!quickBoard && Env("FLYPIN_MAC_BAR_SCOPE")=="1";
        bool stages=Env("FLYPIN_MAC_BAR_STAGES")=="1";
        bool nativeSpace=!quickBoard && Env("FLYPIN_MAC_BAR_NATIVE_FULLSCREEN")=="1";
        bool drag=Env("FLYPIN_MAC_BAR_DRAG")=="1";
        bool confirms=Env("FLYPIN_MAC_BAR_CONFIRM")=="1";
        bool inkCancel=Env("FLYPIN_MAC_BAR_INK_CANCEL")=="1";
        if (inkCancel && (!confirms || Env("MAC_CASES")!="capture-mac-bar-full"))
            throw new IOException("Ink cancellation requires the native full-screen confirmation case");
        bool trayPause=Env("FLYPIN_MAC_TRAY_PAUSE")=="1";
        bool emptyResume=Env("FLYPIN_MAC_EMPTY_RESUME")=="1";
        if (mutedReconnect && (!micLoss || mutedRetake || !simulated || portrait || scope || stages || drag || confirms ||
            trayPause || emptyResume || Env("FLYPIN_TEST_MIC")!="tone" || Env("MAC_CASES")!="capture-mac-bar-narrow"))
            throw new IOException("Muted reconnect requires a private virtual microphone");
        if (mutedRetake && (!simulated || portrait || scope || stages || drag || confirms || trayPause || emptyResume ||
            Env("FLYPIN_TEST_MIC")!="tone" || Env("MAC_CASES")!="capture-mac-bar-narrow"))
            throw new IOException("Muted retake requires the isolated virtual microphone");
        if (emptyResume && (trayPause || !simulated || portrait || scope || stages || drag || confirms ||
            Env("MAC_CASES")!="capture-mac-bar-narrow"))
            throw new IOException("Resume EOF requires the isolated single-screen narrow case");
        if (trayPause && (!simulated || portrait || scope || stages || drag || confirms ||
            Env("MAC_CASES")!="capture-mac-bar-narrow"))
            throw new IOException("Tray pause requires the isolated single-screen narrow case");
        if (confirms && (!full || !nativeSpace || !scope || drag))
            throw new IOException("Native full-screen confirmation route required");
        bool sideDrag=drag && wholeSide;
        if (drag && !nativeSpace && !sideDrag) throw new IOException("Native drag requires a full display");
        if (nativeSpace && (!scope || !full || stages))
            throw new IOException("Native fullscreen requires the full-display controller probe");
        bool sideStages=wholeSide && !simulated && !withMic && !encoder && !reconnect &&
            !quickLoss && !disconnect && Env("MAC_CASES")=="capture-mac-bar-narrow";
        if (stages && (scope || scale!=1 || !(full && screen.Position==default || sideStages)))
            throw new IOException("Stage comparison requires silent full-display capture on a real 1x display");
        var control=new PixelRect(screen.Width/2-223,screen.Height/2-96,446,192);
        int pastEdge=screen.X<0 ? -32 : 32;
        if (sideDrag)
        {
            // Drag to the last safe position on the primary screen and then
            // try to put 32 points of the real controller into the movie.
            control=new PixelRect(pastEdge<0 ? controlsWork.X : controlsWork.Right-446,
                controlsWork.Y+(controlsWork.Height-192)/2,446,192);
            if (!controlsWork.Contains(control) || control.Intersects(area) ||
                !new PixelRect(control.X+pastEdge,control.Y,446,192).Intersects(area))
                throw new IOException($"No adjacent controller edge: {controlsWork}, {area}");
        }
        if (scope && (!full || screen.Position!=default || scale!=1 || screen.Width%2!=0 ||
            screen.Height%2!=0 || !work.Contains(new PixelRect(control.X-16,control.Y-16,478,224))))
            throw new IOException("Expected one unscaled full screen with room for the test controller");
        var layout=RecordingToolbar.Layout(screen,size,pixels,1);
        if ((!full && !wholeSide && !work.Contains(area)) || layout.Actual!=area || !narrow && (layout.Placement==null)!=full ||
            (pixels.Width&1)!=0 || (pixels.Height&1)!=0)
            throw new IOException($"Mac recording geometry {screen} work={work} area={area} layout={layout}");
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(32));
        var token=timeout.Token;
        string label="F09-09 Mac "+mode+(simulated ? " simulated work" : "");
        var movie=Path.Combine(Root,"toolbar.mp4");
        var page=new Window { Title="FlyPin Mac recording source",WindowDecorations=WindowDecorations.None,
            WindowStartupLocation=WindowStartupLocation.Manual,Position=area.Position,
            Width=area.Width,Height=area.Height,CanResize=false,Background=Brushes.Blue };
        if (nativeSpace)
        {
            // Start as a normal, visibly smaller document. A screen-sized
            // borderless overlay alone must not satisfy the fullscreen test.
            page.WindowDecorations=WindowDecorations.Full;
            page.CanResize=true;
            page.Position=new PixelPoint(work.X+90,work.Y+90);
            page.Width=work.Width-180;
            page.Height=work.Height-180;
        }
        Window? bar=null;
        string? inkOpened=null;
        int positives=0;
        var presence=new List<(int Segment,long Time,bool Visible)>();
        nint controlNumber=0;
        using var observer=Window.WindowOpenedEvent.AddClassHandler<Window>((w,_)=>{
            if (w.Title==(quickLoss || quickBoard?"FlyPin · 快速 MP4":"FlyPin · 录屏")) bar??=w;
            if (scope && w==bar)
            {
                if (!drag) w.Position=control.Position;
                controlNumber=MacPointer.MacBarIdentity(w);
            }
            if (full && w is RecordingInkBoard) inkOpened=$"{w.Position}/{w.ClientSize}";
        },RoutingStrategies.Direct,true);
        string State()=>bar?.GetVisualDescendants().OfType<TextBlock>()
            .FirstOrDefault(t=>t.Name=="recordingStatus")?.Text?.Replace(" ","") ?? "";
        T? Visible<T>() where T:Window=>app.Windows.OfType<T>().SingleOrDefault(w=>w.IsVisible);
        bool OwnsSource()=>page.IsVisible && page.PointToScreen(default)==area.Position &&
            PixelSize.FromSize(page.ClientSize,1)==area.Size &&
            (retinaInk && Visible<RecordingInkBoard>() is { IsHitTestVisible:false, HasMarks:true } marks
                ? MacPointer.RetinaInkAbove(page,marks,area,screen)
                : MacPointer.MacPauseOwns(page,area,portrait,wideRetina ? screen : null));
        bool InSpace()=>MacPointer.MacBarNativeSpace(page) && MacPointer.MacBarNormalSource(page) &&
            page.PointToScreen(default)==screen.Position && PixelSize.FromSize(page.ClientSize,1)==screen.Size;
        void SpaceState(string stage)
        {
            if (!nativeSpace) return;
            Console.WriteLine($"::notice title=Mac F09-09 Space::{stage} native={InSpace()} "+
                $"state={page.WindowState} active={page.IsActive} frame={MacPointer.MacBarWindowBox(page)} "+
                $"client={page.PointToScreen(default)}/{page.ClientSize} {MacPointer.MacBarSpaceState(page)}");
        }
        string InkState()
        {
            if (!full || inkOpened==null) return "";
            var layer=app.Windows.OfType<RecordingInkBoard>().FirstOrDefault(w=>w.IsVisible);
            return layer==null ? $" opened={inkOpened} ink=hidden" :
                $" opened={inkOpened} ink={layer.PointToScreen(default)}/{layer.ClientSize} input={layer.IsHitTestVisible} "+
                MacPointer.MacBarLayer(layer,bar,screen);
        }
        void Trace(string step)=>File.AppendAllText(Path.Combine(Root,"steps.txt"),
            $"{step} page={page.Position}/{page.ClientSize}/{page.IsActive} bar={bar?.Position}/{bar?.IsVisible}/{bar?.IsActive} "+
            $"registered={recordingPause!=null} state={State()}{InkState()}\n");
        var samples=new Dictionary<string,List<string>>();
        var bars=new HashSet<PixelRect>();
        var timeline=new List<BarSnapshot>();
        [DllImport("libSystem.B.dylib")]
        static extern ulong mach_absolute_time();
        [DllImport("libSystem.B.dylib")]
        static extern int mach_timebase_info(out ulong ratio);
        if (mach_timebase_info(out ulong ratio)!=0) throw new IOException("No timebase");
        long Now()=>(long)(mach_absolute_time()*(double)(uint)ratio/(ratio>>32)/1e6);
        int segment=-1;
        var stops=new long[2];
        var layerTimer=new Avalonia.Threading.DispatcherTimer { Interval=TimeSpan.FromMilliseconds(40) };
        void Snapshot()
        {
            if (!full || segment<0) return;
            var surfaces=new List<BarSurface>();
            long begin=Now();
            bool found=MacPointer.MacBarCoverage(page,screen,out _,surfaces)=="found";
            if (nativeSpace) found &= InSpace();
            timeline.Add(new(segment,begin,Now(),found,MacPointer.InkCursor(),surfaces));
            if (scope && controlNumber>0)
                presence.Add((segment,Now(),MacPointer.MacBarOnScreen(controlNumber)));
        }
        layerTimer.Tick+=(_,_)=>Snapshot();
        var baseline=new HashSet<PixelRect>();
        HashSet<PixelRect>? recordingOverlays=null;
        void Sample(string phase)
        {
            if (!full && !wholeSide) return;
            string state=MacPointer.MacBarCoverage(page,screen,out var system);
            if (phase=="before") baseline=system;
            else
            {
                system.ExceptWith(baseline);
                if (recordingOverlays==null) recordingOverlays=system;
                else recordingOverlays.IntersectWith(system);
            }
            if (!samples.TryGetValue(state,out var times)) samples.Add(state,times=[]);
            times.Add(phase);
            Trace(phase+" "+state);
        }
        page.Show();
        try
        {
            if (trayPause) InstallTray();
            if (nativeSpace)
            {
                page.Activate();
                await InkUndoCase.Until(()=>page.IsActive && page.ClientSize.Width>0 &&
                    page.ClientSize.Width<screen.Width && !MacPointer.MacBarNativeSpace(page),"normal source",token);
                SpaceState("before");
                var center=new PixelPoint(screen.Width/2,screen.Height/2);
                MacPointer.InkMouse(5,center,()=>{
                    if (!page.IsActive || MacPointer.ScrollWindowAt(center)!=MacPointer.MacBarIdentity(page))
                        throw new IOException("Source does not own the native pointer");
                });
                page.WindowState=WindowState.FullScreen;
                for (int i=0;i<120 && (!InSpace() || !page.IsActive);i++) await Task.Delay(50,token);
                await Task.Delay(950,token);
                SpaceState("entered");
                Check(InSpace() && page.IsActive && MacPointer.MacBarWindowBox(page)==screen,
                    "F09-09 native AppKit fullscreen style, active Space and display-sized client");
            }
            else if (full || wholeSide) MacPointer.MacBarBackdrop(page,screen,true);
            else page.Position=area.Position;
            await Task.Delay(450,token);
            Trace("source");
            if (retinaBar)
                Check(page.RenderScaling==2 && MacPointer.BarBacking(page)==2,
                    $"F09-09 2x source {area} on {screen}, render={page.RenderScaling}, backing={MacPointer.BarBacking(page)}");
            if (!OwnsSource()) throw new IOException("Recording source must cover the complete original rectangle");
            Sample("before");
            using var preview=await DesktopCapture.Grab(area,true,token) ?? throw new IOException("Missing source");
            if (!OwnsSource() || preview.Width!=pixels.Width || preview.Height!=pixels.Height)
                throw new IOException("Recording source dimensions changed");
            foreach (int x in new[]{0,preview.Width/2,preview.Width-1})
            foreach (int y in new[]{0,preview.Height/2,preview.Height-1})
            {
                var c=preview.GetPixel(x,y);
                if (c.Blue<240 || c.Red>15 || c.Green>15)
                    throw new IOException($"Mac recording source edge not covered at {x},{y} {c}");
            }
            if (!nativeSpace && (full || wholeSide)) MacPointer.MacBarBackdrop(page,screen,false);
            // RecordingToolbar expects a full-size preview. Only the owned
            // window is captured for the ordinary rectangle.
            using var frame=full || wholeSide ? preview : new SkiaSharp.SKBitmap(size.Width,size.Height);
            if (!full && !wholeSide)
            {
                frame.Erase(SkiaSharp.SKColors.Black);
                using var canvas=new SkiaSharp.SKCanvas(frame);
                canvas.DrawBitmap(preview,pixels.X,pixels.Y);
                preview.Dispose();
            }
            if (simulated) MacRecordingWorkspace.TestWork=work;
            if (narrow && (MacRecordingWorkspace.Narrow(this,screen)!=work ||
                RecordingControlsWin.Locate(this,area,false) is not { } expectedBar ||
                (expectedBar.Placement==null)!=compact))
                throw new IOException("Unexpected narrow controller placement");
            // Compare the actual interleaved PCM with the decoded AAC. Do not
            // downmix, resample or pad either stream at the segment boundary.
            async Task CheckMuteCut(string file,int frames,int cut,bool encoded)
            {
                var info=new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"env","bin","ffmpeg"))
                {
                    UseShellExecute=false,RedirectStandardOutput=true,
                    ArgumentList={"-nostdin","-v","error","-xerror","-i",file,"-map","0:a:0","-c:a",
                        encoded?"pcm_s16le":"copy","-f","s16le","pipe:1"}
                };
                using var decoder=Process.Start(info)!;
                using var pcm=new MemoryStream();
                await decoder.StandardOutput.BaseStream.CopyToAsync(pcm,token);
                await decoder.WaitForExitAsync(token);
                var bytes=pcm.ToArray();
                int count=bytes.Length/4;
                if (decoder.ExitCode!=0 || frames<5 || bytes.Length%4!=0 ||
                    Math.Abs(count-frames*4000)>(encoded?1023:0))
                    throw new IOException($"Unexpected 48 kHz stereo audio length {count} for {frames} frames");
                for (int channel=0;channel<2;channel++)
                {
                    int first=-1,last=-1,peak=0;
                    for (int i=cut;i<count;i++)
                    {
                        int sample=Math.Abs((int)BitConverter.ToInt16(bytes,i*4+channel*2));
                        if (sample==0) continue;
                        if (first<0) first=i-cut;
                        last=i-cut;
                        peak=Math.Max(peak,sample);
                    }
                    string span=first<0?"none":$"{first}..{last}";
                    string result=$"F09-15 {(encoded?"AAC":"resumed PCM")} channel={channel} samples={count} cut={cut} nonzero offsets={span} peak={peak}";
                    Console.WriteLine("::notice title=Mac mute cut::"+result);
                    Check(encoded ? last<count-cut-48000 : peak==0,result);
                }
            }

            async Task VerifyMicTrack(string? sourceClip=null)
            {
                var info=new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"env","bin","ffmpeg"))
                {
                    UseShellExecute=false,RedirectStandardOutput=true,
                    ArgumentList={"-nostdin","-v","error","-i",sourceClip ?? movie,"-map","0:a:0","-ac","1","-ar","48000","-f","s16le","pipe:1"}
                };
                using var decoder=Process.Start(info)!;
                using var pcm=new MemoryStream();
                await decoder.StandardOutput.BaseStream.CopyToAsync(pcm,token);
                await decoder.WaitForExitAsync(token);
                var pcmBytes=pcm.ToArray();
                double Amplitude(int begin,int length=24000)
                {
                    double sine=0,cos=0;
                    for(int i=0;i<length;i++)
                    {
                        var a=BitConverter.ToInt16(pcmBytes,(begin+i)*2);
                        sine+=a*Math.Sin(i*Math.PI/20);
                        cos+=a*Math.Cos(i*Math.PI/20);
                    }
                    return Math.Sqrt(sine*sine+cos*cos)*2/length;
                }
                if (mutedRetake)
                {
                    if (decoder.ExitCode!=0 || pcmBytes.Length<96000) throw new IOException("Missing recorded audio");
                    int peak=0;
                    for(int i=0;i<pcmBytes.Length;i+=2)
                        peak=Math.Max(peak,Math.Abs((int)BitConverter.ToInt16(pcmBytes,i)));
                    double tone=Amplitude(6000);
                    Check(sourceClip!=null ? tone>1800 : peak==0,
                        $"F09-15 {(sourceClip!=null?"original":"muted replacement")} 1200 Hz={tone:F0}, peak={peak}, samples={pcmBytes.Length/2}");
                    return;
                }
                if (decoder.ExitCode!=0 || pcmBytes.Length<48000*(quickLoss?1:3)*2) throw new IOException("Missing mic track");
                if (mutedReconnect)
                {
                    double before=Amplitude(12000);
                    int peak=0;
                    for (int i=pcmBytes.Length-96000;i<pcmBytes.Length;i+=2)
                        peak=Math.Max(peak,Math.Abs((int)BitConverter.ToInt16(pcmBytes,i)));
                    Check(before>1800 && peak==0,$"F09-15 before disconnect 1200 Hz={before:F0}, final second peak={peak}");
                    return;
                }
                if (encoderAudio)
                {
                    // VerifyBarPixels has already verified every pixel. Decode one 2x2 block per
                    // stored frame without rate conversion to locate the exact blue/green cut.
                    var video=new ProcessStartInfo(info.FileName)
                    {
                        UseShellExecute=false,RedirectStandardOutput=true,
                        ArgumentList={"-nostdin","-v","error","-xerror","-i",movie,"-map","0:v:0",
                            "-vf","crop=2:2:0:0","-fps_mode","passthrough","-pix_fmt","rgb24","-f","rawvideo","pipe:1"}
                    };
                    using var frames=Process.Start(video) ?? throw new IOException("No encoder audio video decoder");
                    var block=new byte[12];
                    int blue=0,green=0;
                    try
                    {
                        var stream=frames.StandardOutput.BaseStream;
                        while (await stream.ReadAsync(block.AsMemory(0,1),token)>0)
                        {
                            await stream.ReadExactlyAsync(block.AsMemory(1),token);
                            if (block[1]>240 && block[2]<15) green++;
                            else if (block[2]>240 && block[1]<15 && green==0) blue++;
                            else throw new IOException("Unexpected frame at encoder recovery cut");
                        }
                        await frames.WaitForExitAsync(token);
                        if (frames.ExitCode!=0 || blue<5 || (quickLoss ? green!=0 : green<5))
                            throw new IOException($"Invalid encoder recovery frames {blue}+{green}");
                    }
                    finally { if (!frames.HasExited) frames.Kill(); }

                    const int samplesPerFrame=48000/12, window=2400; // 50 ms, 60 cycles
                    int pcmCount=pcmBytes.Length/2,cut=blue*samplesPerFrame;
                    int expected=cut+green*samplesPerFrame;
                    int end=Math.Min(pcmCount,expected);
                    if (pcmBytes.Length%2!=0 || Math.Abs(pcmCount-expected)>1024)
                        throw new IOException($"Encoder recovery PCM {pcmCount}, expected {expected} from {blue}+{green} frames");
                    // Exclude final AAC padding. Include a full window against each segment
                    // boundary, even when the cut is not a whole number of 50 ms windows.
                    double Minimum(int start,int stop)
                    {
                        double low=Amplitude(stop-window,window);
                        for (int i=start;i+window<=stop;i+=window)
                            low=Math.Min(low,Amplitude(i,window));
                        return low;
                    }
                    double before=Minimum(0,quickLoss?end:cut),tail=Amplitude(end-window,window);
                    if (quickLoss)
                    {
                        string trace=Path.Combine(Root,"audio-stages.txt");
                        var windows=Enumerable.Range(0,end/window).Select(i=>(int)Amplitude(i*window,window));
                        Console.WriteLine($"::notice title=Quick PCM::50ms amplitudes={string.Join(",",windows)}");
                        if (File.Exists(trace)) Console.WriteLine("::notice title=Quick source::"+string.Join(" / ",File.ReadAllLines(trace)));
                    }
                    double minimum=before;
                    string join="";
                    if (!quickLoss)
                    {
                        double after=Minimum(cut,end);
                        minimum=Math.Min(before,after);
                        join=$" secondMin={after:F0} cut={Amplitude(cut-window,window):F0}/{Amplitude(cut,window):F0}";
                    }
                    string summary=$"F09-15 encoder audio quick={quickLoss} frames={blue}+{green} samples={pcmCount} "+
                        $"delta={pcmCount-expected} 1200Hz 50ms firstMin={before:F0}{join} tail={tail:F0}";
                    Console.WriteLine("::notice title=Mac F09-15::"+summary);
                    Check(minimum>1800,summary);
                    return;
                }
                double first=Amplitude(quickLoss?12000:24000),last=Amplitude(pcmBytes.Length/2-(quickLoss?36000:48000));
                if (quickLoss)
                {
                    var tail=Enumerable.Range(0,20).Select(i=>Amplitude(pcmBytes.Length/2-48000+i*2400,2400).ToString("F0"));
                    Console.WriteLine($"::notice title=Mac F09-15::last second 50ms windows at 1200Hz {string.Join(",",tail)}");
                }
                Check(first>1800 && last>1800,$"F09-15 virtual mic 1200Hz {first:F0}/{last:F0}");
                Console.WriteLine($"::notice title=Mac F09-15::selected virtual microphone, quick={quickLoss}, samples={pcmBytes.Length/2} 1200Hz={first:F0}/{last:F0}");
            }
            var home=drag ? RecordingControlsWin.Locate(this,area,false)?.Position : null;
            var run=RecordingToolbar.Run(this,screen,pixels,1,Root,null,frame,false);
            async Task Until(Func<bool> ready,string step)
            {
                Trace(step);
                while (!ready())
                {
                    if (run.IsCompleted) throw new IOException(step+" finished early: "+await run);
                    if (token.IsCancellationRequested)
                    {
                        Trace("timeout "+step);
                        throw new IOException(step+" "+State()+" "+Message.Text);
                    }
                    await Task.Delay(25);
                }
            }
            await Until(()=>Visible<RecordingOptions>()?.ClientSize.Width>0,"options");
            var dialog=Visible<RecordingOptions>()!;
            if (wholeSide)
                dialog.Closed+=(_,_)=>MacPointer.MacBarBackdrop(page,screen,true,activate:false);
            dialog.UpdateLayout();
            T Field<T>(string name) where T:Control=>dialog.GetVisualDescendants().OfType<T>().Single(c=>c.Name==name);
            if (quickLoss || quickBoard) dialog.ChooseQuickPath=()=>Task.FromResult<string?>(movie);
            Field<CheckBox>("quick").IsChecked=quickLoss || quickBoard;
            Field<CheckBox>("inputCues").IsChecked=false;
            if (withMic)
            {
                var mic=Field<CheckBox>("microphone");
                mic.IsChecked=true;
                var device=Field<ComboBox>("microphoneDevice");
                await Until(()=>device.ItemCount==3 && device.IsEffectivelyEnabled,"two same-name microphones");
                device.SelectedIndex=micFailure ? 0 : 1;
            }
            var notice=Field<TextBlock>("deviceNotice").Text ?? "";
            Check(dialog.Source==(withMic?2:0) && dialog.Camera==null && Field<Button>("start").IsEffectivelyEnabled &&
                (!compact || notice.Contains("F8")),label+" x"+scale+" "+pixels+" "+notice);
            if (narrow)
            {
                await Task.Delay(220,token);
                var frameBox=MacPointer.MacBarWindowBox(dialog);
                var client=new PixelRect(dialog.PointToScreen(default),PixelSize.FromSize(dialog.ClientSize,1));
                var inset=new PixelRect(client.X+8,client.Y+8,client.Width-16,client.Height-16);
                Check(frameBox is { } actual && work.Contains(actual) && work.Contains(client) &&
                    client.Width==work.Width && client.Height==(int)Math.Floor(work.Width/455d*406) &&
                    MacPointer.MacPauseOwns(dialog,inset,portrait,wideRetina ? screen : null) &&
                    new[]{Field<Button>("start"),Field<Button>("cancel")}.All(b=>Accessible(dialog,b)),
                    $"{label} options native={frameBox} client={client} in {work}, start and cancel");
            }
            bool Accessible(Window host,Button button)
            {
                if (TopLevel.GetTopLevel(button)!=host || !button.IsEffectivelyVisible ||
                    !button.IsEffectivelyEnabled || button.Bounds.Width<=0 || button.Bounds.Height<=0) return false;
                var point=button.PointToScreen(new(button.Bounds.Width/2,button.Bounds.Height/2));
                return (host==dialog || !portrait ? work : controlsWork).Contains(point) && MacPointer.MacBarTarget(host,point);
            }
            Button? ButtonFor(string caption)=>bar?.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(b=>b.Content as string==caption && b.IsEffectivelyVisible && b.IsEffectivelyEnabled);
            void Press(string caption)
            {
                var button=ButtonFor(caption) ?? throw new IOException("Missing "+caption+" in "+State());
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            void Geometry(string caption)
            {
                var visible=bar ?? throw new IOException("Missing recording toolbar");
                if (retinaBar)
                {
                    var layout=RecordingBarLayout.Verify(visible,caption);
                    var panel=visible.GetVisualDescendants().OfType<Canvas>().Single(c=>c.Name=="recordingInkTools");
                    Check(panel.Children.Count==11 && panel.Children.OfType<Button>().All(b=>
                        !string.IsNullOrWhiteSpace(Avalonia.Automation.AutomationProperties.GetName(b))),layout);
                }
                var box=new PixelRect(visible.PointToScreen(default),PixelSize.FromSize(visible.ClientSize,1));
                if (full) bars.Add(new(box.X*scale,box.Y*scale,box.Width*scale,box.Height*scale));
                var inside=new PixelRect(box.X+8,box.Y+8,box.Width-16,box.Height-16);
                var expected=narrow && !portrait ? new PixelSize(work.Width,(int)Math.Floor(work.Width/446d*192)) : new PixelSize(446,192);
                Check((!retinaBar || visible.RenderScaling==1 && MacPointer.BarBacking(visible)==1) &&
                    visible.IsVisible && visible.Topmost && (portrait ? controlsWork : screen).Contains(box) && box.Size==expected &&
                    (compact || !box.Intersects(area)) && MacPointer.MacPauseOwns(visible,inside,portrait) &&
                    (!narrow || (portrait ? controlsWork : work).Contains(box) && MacPointer.MacBarWindowBox(visible)==box &&
                        box.Intersects(area)==compact && (caption=="暂停" ||
                        new[]{"继续","重录","停止并剪辑","画笔","箭头","操作桌面"}.All(name=>
                            ButtonFor(name) is { } b && Accessible(visible,b)))) &&
                    State().Contains($"{pixels.Width}×{pixels.Height}") && State().Contains(':') &&
                    ButtonFor(caption)!=null && ButtonFor("重录")!=null && ButtonFor("停止并剪辑")!=null &&
                    ButtonFor("画笔")!=null && ButtonFor("箭头")!=null,
                    $"{label} {caption} {State()} at {box}");
            }
            async Task ClickNative(Window host,Button tool,string caption,bool ink,string? expectedState=null)
            {
                var at=tool.PointToScreen(new(tool.Bounds.Width/2,tool.Bounds.Height/2));
                void Guard()
                {
                    token.ThrowIfCancellationRequested();
                    var bounds=portrait && host!=dialog ? controlsWork : narrow ? work : screen;
                    if ((!compact && !portrait && !quickBoard && !micOpenTest) || recordingPause!=null || !tool.IsEffectivelyVisible || !tool.IsEffectivelyEnabled ||
                        (host==dialog ? !(narrow || confirms || quickBoard || micOpenTest) || tool!=Field<Button>("start") :
                            (confirms || mutedRetake) && host!=bar ? host.Owner!=bar || !host.IsActive ||
                                host.Title is not ("重新录制" or "退出录屏") || tool.Content as string!=caption :
                            host!=bar || !State().StartsWith(expectedState ?? (caption=="暂停" ? "录制中" : micLoss ? "音频设备中断" : encoder ? "编码器中断" : reconnect && caption=="继续" ? "屏幕布局已恢复" : disconnect && caption=="停止并剪辑" ? "屏幕布局已变化" : "已暂停")) || ButtonFor(caption)!=tool) ||
                        TopLevel.GetTopLevel(tool)!=host || !bounds.Contains(at) ||
                        !new Rect(tool.Bounds.Size).Contains(tool.PointToClient(at)) ||
                        !MacPointer.MacBarTarget(host,at,retinaInk && host==bar && (ink || caption=="撤销") ? Visible<RecordingInkBoard>() : null))
                        throw new IOException($"Unsafe paused toolbar target {caption} at {at}");
                }
                Trace("click "+caption);
                MacPointer.InkMouse(5,at,Guard);
                await Until(()=>tool.IsPointerOver && MacPointer.InkCursor()==at,"hover "+caption);
                int clicks=0;
                void Count(object? sender,RoutedEventArgs e)=>clicks++;
                tool.Click+=Count;
                try
                {
                    MacPointer.InkMouse(1,at,Guard);
                    MacPointer.InkMouse(2,at,Guard);
                    await Until(()=>clicks==1 && MacPointer.InkCursor()==at && (!ink || tool.Classes.Contains("accent")),
                        "single click "+caption);
                }
                finally { tool.Click-=Count; }
            }
            Task ClickTool(string caption)=>ClickNative(bar ?? throw new IOException("No toolbar"),
                ButtonFor(caption) ?? throw new IOException("Missing "+caption),caption,true);
            int hiddenAfterUndo=0;
            async Task DrawRetinaMarks(RecordingInkBoard layer)
            {
                Check(layer.RenderScaling==2 && MacPointer.BarBacking(layer)==2 &&
                    pixels.Size==new PixelSize(520,256),"2x annotation layer above video");
                async Task DragAt(int y)
                {
                    PixelPoint At(int x)=>new(area.X+x,area.Y+y);
                    void Post(uint kind,PixelPoint at)=>MacPointer.InkMouse(kind,at,()=>{
                        if (!layer.IsVisible || !layer.IsHitTestVisible || layer.MacRecordingArea!=area ||
                            !area.Contains(at) || !MacPointer.MacPauseAllowed() ||
                            !MacPointer.ActiveDisplays().Contains(screen) ||
                            MacPointer.ScrollWindowAt(at)!=MacPointer.MacBarIdentity(layer))
                            throw new IOException("Lost Retina drawing target "+at);
                    });
                    Post(5,At(50));
                    await Until(()=>MacPointer.InkCursor()==At(50) && layer.IsPointerOver,"ink hover");
                    var cursor=At(50);
                    Post(1,cursor);
                    try
                    {
                        await Task.Delay(90,token);
                        for (int x=70;x<=210;x+=20)
                        {
                            cursor=At(x);
                            Post(6,cursor);
                            await Task.Delay(32,token);
                        }
                        await Until(()=>MacPointer.InkCursor()==At(210),"ink endpoint");
                    }
                    finally { Post(2,cursor); }
                    await Until(()=>layer.CanUndo && ButtonFor("撤销")!=null,"native stroke committed");
                }
                async Task Inspect(bool pen)
                {
                    await Task.Delay(300,token);
                    using var shot=await DesktopCapture.Grab(area,true,token) ?? throw new IOException("Missing ink frame");
                    int Red(int y)
                    {
                        int count=0;
                        for (int x=110;x<370;x++)
                        {
                            var pixel=shot.GetPixel(x,y);
                            if (pixel.Red>140 && pixel.Green<140 && pixel.Blue<132) count++;
                        }
                        return count;
                    }
                    Check(shot.Width==520 && shot.Height==256 && Red(128)>=250 && Red(60)==(pen?260:0),
                        $"Retina arrow={Red(128)} pen={Red(60)} expectedPen={pen}");
                }
                await DragAt(64);
                await ClickTool("画笔");
                await DragAt(30);
                await Inspect(true);
                Window KeyTarget()=>layer.IsActive ? layer : bar ?? throw new IOException("No toolbar");
                var target=KeyTarget();
                Trace($"Retina Cmd+Z after native drag, key window={(target==layer ? "ink" : "bar")}");
                MacPointer.MacBarUndo(target);
                await Until(()=>layer.CanRedo && layer.HasMarks,"undo pen, retain arrow");
                await Inspect(false);
                MacPointer.MacBarEscape(KeyTarget());
                await Until(()=>bar is { IsActive:true } && !layer.IsActive &&
                    !layer.IsHitTestVisible && layer.HasMarks && layer.CanRedo &&
                    ButtonFor("操作桌面")?.Classes.Contains("accent")==true && ButtonFor("继续")!=null,
                    "Retina Escape returns to desktop while paused with arrow and redo intact");
                Check(ButtonFor("继续") is { } resume && Accessible(bar!,resume) &&
                    ButtonFor("重做") is { } redo && Accessible(bar!,redo),
                    "Escape restored native key window, resume and redo targets");
                layer.PropertyChanged+=(_,change)=>{
                    if (change.Property==IsVisibleProperty && !layer.IsVisible) hiddenAfterUndo++;
                };
            }
            async Task MoveController(Window host)
            {
                // Do not give the test a better starting position than a real F8 pause.
                var origin=host.Position;
                var box=new PixelRect(origin,control.Size);
                var status=host.GetVisualDescendants().OfType<TextBlock>().Single(t=>t.Name=="recordingStatus");
                // MoveBy captures the transparent Border. The glyphs in its
                // child TextBlock need not cover the center of the header.
                var grip=status.GetVisualParent() as Border ?? throw new IOException("No native drag grip");
                var start=grip.PointToScreen(new(grip.Bounds.Width/2,grip.Bounds.Height/2));
                var phase=sideDrag ? "录制中" : "已暂停";
                Check(home==origin && origin!=control.Position && MacPointer.MacBarWindowBox(host)==box &&
                    (sideDrag ? controlsWork : screen).Contains(box) && MacPointer.MacBarTarget(host,start) &&
                    new[]{sideDrag ? "暂停":"继续","重录","停止并剪辑","画笔","箭头","操作桌面"}.All(name=>
                        ButtonFor(name) is { } b && MacPointer.MacBarTarget(host,b.PointToScreen(new(b.Bounds.Width/2,b.Bounds.Height/2)))),
                    $"F09-09 {phase} at default edge {box}, expected {home}, all controls reachable");
                var point=start;
                void OwnsGrip()
                {
                    if (!State().StartsWith(phase) || recordingPause!=null ||
                        !MacPointer.MacBarTarget(host,point) || !(sideDrag ? OwnsSource() : InSpace()))
                        throw new IOException($"Lost controller at {point} in {host.Position}");
                }
                Trace($"edge {origin} grip {start}");
                MacPointer.InkMouse(5,start,OwnsGrip);
                await Until(()=>MacPointer.InkCursor()==start,"pointer at drag grip");
                var hit=host.InputHitTest(host.PointToClient(start));
                Trace($"drag target={hit?.GetType().Name} grip={grip.IsPointerOver} status={status.IsPointerOver} cursor={MacPointer.InkCursor()}");
                if (hit!=grip && hit!=status) throw new IOException($"Unexpected grip hit {hit} at {start}");
                IPointer? pointer=null;
                void Down(object? sender,PointerPressedEventArgs e)=>pointer=e.Pointer;
                grip.AddHandler(InputElement.PointerPressedEvent,Down,RoutingStrategies.Bubble,true);
                MacPointer.InkMouse(1,start,OwnsGrip);
                try
                {
                    await Until(()=>pointer?.Captured==grip,"native press captured by drag grip");
                    // Await each native move before using its new hit-test coordinates.
                    for (int i=1;i<=10;i++)
                    {
                        int dx=(control.X-origin.X)*i/10,dy=(control.Y-origin.Y)*i/10;
                        var next=new PixelPoint(start.X+dx,start.Y+dy);
                        var expected=new PixelPoint(origin.X+dx,origin.Y+dy);
                        Trace($"drag {i} to {expected}");
                        MacPointer.InkMouse(6,next,OwnsGrip);
                        point=next;
                        await Until(()=>host.Position==expected && MacPointer.InkCursor()==point,"drag "+i);
                    }
                    if (sideDrag)
                    {
                        var beyond=new PixelPoint(point.X+pastEdge,point.Y);
                        MacPointer.InkMouse(6,beyond,OwnsGrip);
                        await Until(()=>MacPointer.InkCursor()==beyond,"drag across display boundary");
                        await Task.Delay(280,token);
                        Check(pointer?.Captured==grip && MacPointer.MacBarWindowBox(host)==control &&
                            host.Position==control.Position && State().StartsWith(phase),
                            $"F09-09 live drag {pastEdge}pt past seam retained {control}, recording {area}");
                    }
                }
                finally
                {
                    grip.RemoveHandler(InputElement.PointerPressedEvent,Down);
                    if (MacPointer.InkCursor() is { } cursor && MacPointer.MacBarTarget(host,cursor))
                        MacPointer.InkMouse(2,cursor,()=> {
                            if (!MacPointer.MacBarTarget(host,cursor)) throw new IOException("Lost drag release target");
                        });
                }
                Console.WriteLine($"::notice title=Mac F09-09 drag::{phase} {box} to {host.Position} via native pointer");
            }
            if (micOpenTest)
            {
                bool NoMicDraft()=>!Directory.EnumerateDirectories(Portable.Workspace("temp"),".FlyPin-*").Any() &&
                    !File.Exists(movie) && recordingPause==null && Visible<VideoExportDialog>()==null && bar?.IsVisible!=true;
                async Task RejectMic(bool restricted)
                {
                    var initial=dialog;
                    var selector=Field<ComboBox>("microphoneDevice");
                    if (restricted) selector.SelectedIndex=0;
                    var expectedIndex=restricted || micFailure ? 0 : 1;
                    var reason=micFailure?"麦克风打开失败":restricted?"麦克风受限":"麦克风未授权";
                    var guidance=restricted?"系统限制":"系统设置";
                    var goMic=Field<Button>("start");
                    Check(dialog.Source==2 && selector.IsEffectivelyEnabled && selector.SelectedIndex==expectedIndex &&
                        selector.ItemCount==3 && dialog.Camera==null && Field<CheckBox>("quick").IsChecked!=true,
                        $"F09-07 virtual microphone index {expectedIndex} before {reason}");
                    dialog.Activate();
                    await Until(()=>dialog.IsActive && Accessible(dialog,goMic),"native microphone start "+reason);
                    await ClickNative(dialog,goMic,"开始录制",false);
                    await Until(()=>Visible<RecordingOptions>() is { } next && next!=initial && next.ClientSize.Width>0,
                        "reopen after "+reason);
                    dialog=Visible<RecordingOptions>()!;
                    dialog.UpdateLayout();
                    var warning=Field<TextBlock>("deviceNotice");
                    var detail=ToolTip.GetTip(warning) as string;
                    var current=Field<ComboBox>("microphoneDevice");
                    Check(!initial.IsVisible && initial.Audio.Output==null &&
                        (expectedIndex==0 ? initial.Audio.Mic==null : initial.Audio.Mic?.StartsWith("av:")==true) &&
                        dialog.Source==2 && current.SelectedIndex==expectedIndex && current.IsEffectivelyEnabled &&
                        Field<Button>("cancel").IsEffectivelyEnabled && warning.IsEffectivelyVisible &&
                        warning.Text?.Contains(reason)==true && detail!=null && (micFailure ?
                            detail.Contains("输入设备") && !new[]{"未授权","受限","系统限制","拒绝","系统设置"}.Any(term=>
                                detail.Contains(term) || warning.Text?.Contains(term)==true) : detail.Contains(guidance)) && NoMicDraft(),
                        $"F09-07 {reason} index={current.SelectedIndex} notice={warning.Text} tooltip={detail}, no draft");
                }
                if (micFailure)
                {
                    await RejectMic(false);
                    Field<CheckBox>("microphone").IsChecked=false;
                    var retryStart=Field<Button>("start");
                    var updated=Field<TextBlock>("deviceNotice");
                    Check(dialog.Source==0 && !Field<ComboBox>("microphoneDevice").IsEffectivelyEnabled &&
                        retryStart.IsEffectivelyEnabled && updated.Text?.Contains("麦克风打开失败")!=true &&
                        (ToolTip.GetTip(updated) as string)?.Contains("麦克风打开失败")!=true,
                        "F09-07 disabling the failed default mic clears its warning and enables silent recording");
                    dialog.Activate();
                    await Until(()=>dialog.IsActive && Accessible(dialog,retryStart),"native silent retry");
                    await ClickNative(dialog,retryStart,"开始录制",false);
                    await Until(()=>State().StartsWith("录制中") && OwnsSource() && bar is { IsVisible:true } &&
                        ButtonFor("停止并剪辑") is { } stopSilent && Accessible(bar,stopSilent),"silent recording on original area");
                    Geometry("暂停");
                    Check(dialog.Audio==new RecordingAudioSelection() &&
                        !bar!.GetVisualDescendants().OfType<Button>().Any(b=>b.IsEffectivelyVisible &&
                            (b.Classes.Contains("audioWarning") || b.Content as string is "关闭麦克风" or "开启麦克风")),
                        $"F09-07 silent retry retained {area} and source {pixels}, no active microphone");
                    await Task.Delay(1500,token);
                    await ClickNative(bar!,ButtonFor("停止并剪辑")!,"停止并剪辑",false,"录制中");
                    await Until(()=>Visible<VideoExportDialog>()!=null,"silent recording editor");
                    var silentEditor=Visible<VideoExportDialog>()!;
                    await silentEditor.ClipReady(token);
                    await silentEditor.Export(movie).WaitAsync(token);
                    Check(await run.WaitAsync(token)==movie && File.Exists(movie) && recordingPause==null &&
                        !Directory.EnumerateDirectories(Portable.Workspace("temp"),".FlyPin-*").Any(),
                        "F09-07 silent recording exported after default microphone failure without leftover session");
                    using var inspectSilent=Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"env","bin","ffmpeg"))
                    {
                        UseShellExecute=false,RedirectStandardError=true,
                        ArgumentList={"-hide_banner","-nostdin","-i",movie,"-map","0","-c","copy","-f","null","-"}
                    }) ?? throw new IOException("Cannot inspect silent MP4");
                    try
                    {
                        var report=await inspectSilent.StandardError.ReadToEndAsync(token);
                        await inspectSilent.WaitForExitAsync(token);
                        Check(inspectSilent.ExitCode==0 && report.Contains("Video:") &&
                            report.Contains($"{pixels.Width}x{pixels.Height}") && !report.Contains("Audio:"),
                            "F09-07 exported original dimensions, video stream only");
                    }
                    finally { if (!inspectSilent.HasExited) inspectSilent.Kill(); }
                    await VerifyBarPixels(movie,"Mac default mic failure",pixels,token,blueOnly:true);
                    return;
                }
                try
                {
                    await RejectMic(false);
                    Environment.SetEnvironmentVariable("FLYPIN_TEST_MIC_OPEN","restricted");
                    await RejectMic(true);
                    Field<Button>("cancel").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(await run.WaitAsync(token)==null && Visible<RecordingOptions>()==null && NoMicDraft(),
                        "F09-07 cancellation after two microphone permission failures left no recording session");
                }
                finally { Environment.SetEnvironmentVariable("FLYPIN_TEST_MIC_OPEN","denied"); }
                return;
            }
            if (quickBoard)
            {
                var beginQuick=Field<Button>("start");
                await Until(()=>dialog.IsActive && Accessible(dialog,beginQuick),"native quick options");
                await ClickNative(dialog,beginQuick,"开始录制",false);
                await Until(()=>bar is { IsVisible:true } && State().StartsWith("录制中") && OwnsSource() &&
                    ButtonFor("提示…") is { } prompt && Accessible(bar,prompt),"visible quick controller");
                var controller=bar!;
                async Task QuickAction(string caption,string phase)
                {
                    await Until(()=>controller==bar && State().StartsWith(phase) && OwnsSource() &&
                        ButtonFor(caption) is { } action && Accessible(controller,action) &&
                        ButtonFor("停止并保存") is { } save && Accessible(controller,save),"quick "+caption);
                    var saveButton=ButtonFor("停止并保存")!;
                    var saveAt=saveButton.PointToScreen(default)-controller.PointToScreen(default);
                    var paused=phase=="已暂停";
                    var visibleButtons=controller.GetVisualDescendants().OfType<Button>()
                        .Where(b=>b.IsEffectivelyVisible).Select(b=>b.Content as string).ToArray();
                    Check(recordingPause==null && dialog.FastPath==movie && !File.Exists(movie) &&
                        controller.ClientSize==new Size(446,192) && saveAt.X==155 && saveAt.Y==28 &&
                        saveButton.Bounds.Size==new Size(150,34) && !visibleButtons.Contains("重录") &&
                        !visibleButtons.Contains("暂停") && visibleButtons.Contains("继续")==paused,
                        $"F09-09 Mac quick {phase} before {caption}, save at {saveAt}, controls {controller.ClientSize}");
                    await ClickNative(controller,ButtonFor(caption)!,caption,false,phase);
                }
                await Task.Delay(1450,token);
                await QuickAction("提示…","录制中");
                await Until(()=>State().StartsWith("已暂停") &&
                    Visible<RecordingInkBoard>() is { IsActive:true },"quick board paused");
                var quickCanvas=Visible<RecordingInkBoard>()!;
                page.Background=Brushes.Magenta;
                await Task.Delay(400,token);
                MacPointer.MacBarEscape(quickCanvas);
                await Until(()=>!quickCanvas.IsVisible && OwnsSource() && State().StartsWith("已暂停"),
                    "Escape closed board while paused");
                Check(ButtonFor("继续")!=null && ButtonFor("停止并保存")!=null,
                    "F09-09 quick board left an enabled Continue and Stop and save");
                page.Background=Brushes.Lime;
                await Task.Delay(400,token);
                await QuickAction("继续","已暂停");
                await Until(()=>State().StartsWith("录制中") && OwnsSource(),"quick resume");
                await Task.Delay(1450,token);
                await QuickAction("停止并保存","录制中");
                Check(await run.WaitAsync(token)==movie && File.Exists(movie) &&
                    Visible<VideoExportDialog>()==null && recordingPause==null &&
                    Directory.GetDirectories(Root,".FlyPin-*").Length==0,
                    "F09-09 native quick board resume saved one MP4 without editor or draft");
                await VerifyBarPixels(movie,"Mac quick board",pixels,token);
                return;
            }
            if (confirms)
            {
                // Avalonia has laid out the client before AppKit has assigned
                // key-window status. Require both native targets before input.
                await Task.Delay(300,token);
                var go=Field<Button>("start");
                var pt=go.PointToScreen(new(go.Bounds.Width/2,go.Bounds.Height/2));
                Console.WriteLine($"::notice title=Mac options::active={dialog.IsActive} {MacPointer.MacBarSpaceState(dialog)} hit={MacPointer.ScrollWindowAt(pt)} expected={MacPointer.MacBarIdentity(dialog)} at {pt}");
                await Until(()=>Accessible(dialog,Field<Button>("start")) && Accessible(dialog,Field<Button>("cancel")),
                    "full screen native option buttons");
                await Task.Delay(220,token);
                Check(Accessible(dialog,Field<Button>("start")) && Accessible(dialog,Field<Button>("cancel")),
                    "F09-09 native full screen options start and cancel stable");
            }
            async Task Confirm(string trigger,string title,string choice)
            {
                await ClickNative(bar!,ButtonFor(trigger)!,trigger,false);
                Window? Modal()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.IsActive && w.Owner==bar && w.Title==title);
                await Until(()=>Modal()!=null,"open "+title);
                var modal=Modal()!;
                Button Action(string name)=>modal.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string==name);
                await Until(()=>Accessible(modal,Action("否")) && Accessible(modal,Action("是")),"buttons "+title);
                if (inkCancel && title=="重新录制")
                    Check(Visible<RecordingInkBoard>()==null && ButtonFor("画笔")==null,
                        "F09-09 retake prompt suspended the pen layer and controls");
                Check(Action("是").IsDefault && !Action("是").IsCancel && Action("否").IsCancel && !Action("否").IsDefault &&
                    Action("否").PointToScreen(default).X < Action("是").PointToScreen(default).X,"F09-09 classic No / Yes, default Yes "+title);
                await ClickNative(modal,Action(choice),choice,false);
            }
            async Task CheckPausedPen(string phase)
            {
                // The scope fixture puts the controls at the screen centre.
                var sample=new PixelRect(control.X-16,control.Y+control.Height/2-8,16,16);
                await Until(()=>InSpace() && bar!.IsActive && ButtonFor("画笔")?.Classes.Contains("accent")==true &&
                    ButtonFor("重录") is { } retry && Accessible(bar,retry) &&
                    Visible<RecordingInkBoard>() is { IsHitTestVisible:true } board &&
                    board.MacRecordingArea==area && board.PointToScreen(default)==area.Position &&
                    PixelSize.FromSize(board.ClientSize,1)==area.Size && MacPointer.MacPauseOwns(board,sample),
                    phase+" full-screen pen");
                Geometry("继续");
                Check(recordingPause==null && State().StartsWith("已暂停"),"F09-09 "+phase+" active pen above paused source"+InkState());
            }
            string? firstClip=null;
            byte[]? sealedHash=null;
            DateTime sealedTime=default;
            bool SameFirstClip()=>firstClip!=null && File.Exists(firstClip) &&
                File.GetLastWriteTimeUtc(firstClip)==sealedTime && sealedHash!=null &&
                SHA256.HashData(File.ReadAllBytes(firstClip)).SequenceEqual(sealedHash);
            for (int pass=0;pass<2;pass++)
            {
                if (full)
                {
                    segment=pass;
                    Snapshot();
                    layerTimer.Start();
                }
                if ((confirms || mutedRetake) && pass==1) await Confirm("重录","重新录制","是");
                else if ((narrow || confirms) && pass==0) await ClickNative(dialog,Field<Button>("start"),"开始录制",false);
                else if (pass!=0 && (narrow || drag))
                {
                    if (emptyResume)
                    {
                        // Repainting the simulated desktop can change AppKit's
                        // key window after the initial paused-state checks.
                        bar!.Activate();
                        await Until(()=>ButtonFor("继续") is { } resume && Accessible(bar,resume) &&
                            ButtonFor("停止并剪辑") is { } stop && Accessible(bar,stop),
                            "recheck native controls after desktop repaint");
                    }
                    await ClickNative(bar!,ButtonFor("继续")!,"继续",false,emptyResume ? "续录未开始" : null);
                }
                else if (pass==0) Field<Button>("start").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                else Press("继续");
                await Until(()=>bar!=null,"controller");
                if (compact)
                {
                    await Until(()=>!bar!.IsVisible && recordingPause!=null,"hidden with F8");
                    if (scope)
                    {
                        // No raised cover over the bar in this probe. Leave menu and Dock untouched.
                        if (!nativeSpace) MacPointer.MacBarBackdrop(page,screen,false);
                        page.Activate();
                        if (controlNumber<=0) controlNumber=MacPointer.MacBarIdentity(bar!);
                        if (controlNumber<=0 || !MacPointer.MacBarNormalSource(page))
                            throw new IOException("Missing controller ID or elevated background");
                        Snapshot();
                    }
                    else if (full) MacPointer.MacBarBackdrop(page,screen,true);
                    else page.Activate(); // The test's own source is the only allowed key target.
                }
                await Until(()=>State().StartsWith("录制中") &&
                    (!nativeSpace || InSpace()) &&
                    (scope ? MacPointer.MacPauseOwns(page,control) : OwnsSource()) &&
                    (compact ? !bar!.IsVisible && recordingPause!=null && page.IsActive : ButtonFor(quickLoss?"停止并保存":"暂停")!=null),
                    "recording "+pass);
                SpaceState("recording "+pass);
                if (sideDrag)
                {
                    Geometry("暂停");
                    if (pass==0) await MoveController(bar!);
                    Check(MacPointer.MacBarWindowBox(bar!)==control && !area.Intersects(control) &&
                        MacPointer.MacBarOnScreen(MacPointer.MacBarIdentity(bar!)),
                        $"F09-09 live primary controller {control} outside secondary {area}, pass {pass}");
                }
                if (full || wholeSide)
                {
                    var elapsed=Stopwatch.StartNew();
                    foreach (int ms in new[]{0,190,620,1100})
                    {
                        await Task.Delay(Math.Max(0,ms-(int)elapsed.ElapsedMilliseconds),token);
                        Sample($"{pass}@{ms}");
                    }
                    await Task.Delay(Math.Max(0,1150-(int)elapsed.ElapsedMilliseconds),token);
                }
                else await Task.Delay(1150,token);
                if (mutedReconnect)
                {
                    await Until(()=>State().StartsWith("音频设备中断") && recordingPause==null && bar!.IsVisible &&
                        ButtonFor("继续")!=null && ButtonFor("停止并剪辑")!=null,"automatic mic pause");
                    bar!.Activate();
                    string caption=pass==0?"麦克风断开·关麦":"麦克风断开·开麦";
                    await Until(()=>ButtonFor(caption) is { } button && Accessible(bar,button),"microphone action "+caption);
                    if (pass==1) break;
                    await ClickNative(bar,ButtonFor(caption)!,caption,false);
                    await Until(()=>ButtonFor("麦克风断开·开麦")!=null,"mute while disconnected");
                    page.Background=Brushes.Lime;
                    await Task.Delay(320,token);
                    bar.Activate();
                    await Until(()=>ButtonFor("继续") is { } resume && Accessible(bar,resume),"retry target");
                    continue;
                }
                if (compact)
                {
                    if (bar!.IsVisible || recordingPause==null || nativeSpace && !InSpace() ||
                        !(scope ? MacPointer.MacPauseOwns(page,control) : OwnsSource())) throw new IOException("F8 route changed");
                    bool statusClick=trayPause && pass==0;
                    Trace((statusClick ? "NSStatusBarButton " : "F8 ")+pass);
                    if (full) { Snapshot(); stops[pass]=Now(); }
                    if (statusClick)
                    {
                        if (tray is not { IsVisible:true, ToolTipText:{ Length:>0 } tip } icon ||
                            macTrayClick==null || TrayIcon.GetIcons(Application.Current!) is not [var only] || only!=icon)
                            throw new IOException("Missing native recording status item");
                        PixelPoint ButtonPoint(int bind)
                        {
                            int hit=MacRecordingStatusPoint(tip,bind,out int x,out int y);
                            if (hit is not (1 or 2)) throw new IOException($"Unverified recording status item {hit}");
                            return new(x,y);
                        }
                        var point=ButtonPoint(1);
                        var route=recordingPause;
                        void Guard()
                        {
                            token.ThrowIfCancellationRequested();
                            if (tray!=icon || !icon.IsVisible || icon.ToolTipText!=tip || recordingPause!=route ||
                                bar!.IsVisible || !State().StartsWith("录制中") || !OwnsSource() || ButtonPoint(0)!=point)
                                throw new IOException("Recording status item or active segment changed");
                        }
                        MacPointer.InkMouse(5,point,Guard);
                        await Until(()=>MacPointer.InkCursor()==point,"hover status item");
                        MacPointer.InkMouse(1,point,Guard);
                        MacPointer.InkMouse(2,point,Guard);
                    }
                    else MacPointer.MacBarF8(page);
                    await Until(()=>recordingPause==null && bar.IsVisible,statusClick ? "status item restore" : "F8 restore");
                    if (statusClick)
                        Check(!IsVisible && !capturing && Visible<VideoExportDialog>()==null,
                            "F09-09 native status click restored recording controls and released F8 without a capture");
                    if (full) { layerTimer.Stop(); Snapshot(); segment=-1; }
                    if (full && !nativeSpace) MacPointer.MacBarBackdrop(page,screen,false);
                }
                else
                {
                    if (reconnect && pass==0)
                    {
                        await MacDisconnect.Run(token);
                        await Until(()=>Screens.All.Count==1 && State().StartsWith("屏幕布局已变化") &&
                            ButtonFor("停止并剪辑")!=null,"automatic pause before reconnection");
                        Check(ButtonFor("继续")==null && ButtonFor("重录")==null,"F09-15 blocked during loss");
                        page.Background=Brushes.Magenta;
                        var request=Env("FLYPIN_TEST_REMOVE_DISPLAY")!;
                        using (File.Open(request+".return",FileMode.CreateNew,FileAccess.Write)) { }
                        await Until(()=>File.Exists(request+".second.ready") && Screens.All.Count==2 &&
                            MacPointer.ActiveDisplays().Contains(screen) && State().StartsWith("屏幕布局已恢复") &&
                            ButtonFor("继续")!=null,"original layout restored");
                        page.Position=area.Position;
                        await Task.Delay(450,token);
                        page.Background=Brushes.Lime;
                        bar!.Activate();
                        await Until(()=>bar.IsActive && OwnsSource(),"restored source and controls");
                        await Task.Delay(300,token);
                        Check(State().StartsWith("屏幕布局已恢复"),"F09-15 did not resume before click");
                        continue;
                    }
                    if (quickLoss)
                    {
                        if (disconnect) await MacDisconnect.Run(token);
                        else if (!encoder && !micLoss) throw new IOException("No interruption requested");
                        Window? Notice()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="快速 MP4");
                        await Until(()=>Notice()!=null,"automatic publication");
                        var alert=Notice()!;
                        string expected=disconnect?"屏幕布局已变化。已保存仍可读取的画面和声音。":
                            "录制设备或编码器中断。已保存仍可读取的画面和声音。";
                        var visibleText=string.Join(" / ",alert.GetVisualDescendants().OfType<TextBlock>().Select(t=>t.Text));
                        Console.WriteLine($"::notice title=Mac F09-15 quick::text={visibleText}, movie={File.Exists(movie)}, temp={Directory.GetDirectories(Root,".FlyPin-*").Length}, editor={Visible<VideoExportDialog>()!=null}");
                        Check(alert.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.Text==expected) &&
                            Visible<VideoExportDialog>()==null && File.Exists(movie) &&
                            Directory.GetDirectories(Root,".FlyPin-*").Length==0 &&
                            (!encoder || Directory.GetFiles(Root,"armed-*.part.mkv").Length==1),
                            "F09-15 saved before notice "+expected);
                        var before=File.ReadAllBytes(movie);
                        var stamp=File.GetLastWriteTimeUtc(movie);
                        var ok=alert.GetVisualDescendants().OfType<Button>().Single(b=>Equals(b.Content,"确定"));
                        ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Check(await run.WaitAsync(token)==movie && Notice()==null &&
                            File.GetLastWriteTimeUtc(movie)==stamp && File.ReadAllBytes(movie).SequenceEqual(before),
                            "F09-15 no rewrite after notice");
                        await VerifyBarPixels(movie,"Mac quick",pixels,token,blueOnly:true);
                        if (withMic) await VerifyMicTrack();
                        Console.WriteLine($"::notice title=Mac F09-15::quick saved {before.Length} bytes before confirmation, no rewrite, {expected}");
                        return;
                    }
                    Geometry("暂停");
                    if (encoder || micLoss)
                    {
                        await Until(()=>State().StartsWith(micLoss?"音频设备中断·重连后":"编码器中断·重连后") &&
                            ButtonFor("继续")!=null && ButtonFor("停止并剪辑")!=null,"encoder loss "+pass);
                        if (!micLoss) Check(Directory.GetFiles(Root,"armed-*.part.mkv").Length==pass+1,
                            "F09-15 timer armed on live encoder "+pass);
                        bar!.Activate();
                        await Until(()=>bar.IsActive,"interrupted controls");
                        if (pass==1) break;
                        page.Background=Brushes.Magenta;
                        await Task.Delay(450,token);
                        page.Background=Brushes.Lime;
                        await Task.Delay(300,token);
                        continue;
                    }
                    if (disconnect && pass==1)
                    {
                        Trace("removing side display");
                        await MacDisconnect.Run(token);
                        await Until(()=>Screens.All.Count==1 && MacPointer.ActiveDisplays().Length==1 &&
                            State().StartsWith("屏幕布局已变化") && ButtonFor("停止并剪辑")!=null,"automatic pause on removal");
                        controlsWork=Screens.All.Single().WorkingArea;
                        Check(ButtonFor("继续")==null && ButtonFor("重录")==null && recordingPause==null,
                            "F09-15 layout lost, no resume or restart");
                        bar!.Activate();
                        await Until(()=>bar.IsActive && controlsWork.Contains(bar.Position),"controls survived");
                        await Task.Delay(400,token);
                        break;
                    }
                    if (portrait) await ClickNative(bar!,ButtonFor("暂停")!,"暂停",false);
                    else Press("暂停");
                }
                await Until(()=>State().StartsWith("已暂停") && recordingPause==null && ButtonFor("继续")!=null,"pause");
                await Task.Delay(190,token);
                if (mutedRetake)
                {
                    var clip=Directory.GetFiles(Portable.Workspace("temp"),"clip-*.mkv",SearchOption.AllDirectories).Single();
                    if (pass==0)
                    {
                        firstClip=clip;
                        await VerifyMicTrack(clip);
                        await Until(()=>ButtonFor("关闭麦克风")!=null,"live microphone action");
                        await ClickNative(bar!,ButtonFor("关闭麦克风")!,"关闭麦克风",false);
                        await Until(()=>ButtonFor("开启麦克风")!=null,"mute acknowledged");
                        page.Background=Brushes.Lime;
                        await Task.Delay(320,token);
                        bar!.Activate();
                        await Until(()=>bar.IsActive && ButtonFor("重录")!=null && ButtonFor("开启麦克风")!=null,"muted retake actions");
                        continue;
                    }
                    Check(firstClip!=null && !File.Exists(firstClip) && clip!=firstClip && ButtonFor("开启麦克风")!=null,
                        "F09-15 retake kept microphone muted in new session");
                    break;
                }
                if (confirms)
                {
                    await Until(()=>bar!.IsActive && Accessible(bar,ButtonFor("重录")!) && Accessible(bar,ButtonFor("×")!),"paused actions");
                    Geometry("继续");
                    var clips=Directory.GetFiles(Portable.Workspace("temp"),"clip-*.mkv",SearchOption.AllDirectories);
                    string clip=clips.Single();
                    if (new FileInfo(clip).Length==0) throw new IOException("No paused media");
                    if (pass==0)
                    {
                        firstClip=clip;
                        byte[] before=SHA256.HashData(File.ReadAllBytes(clip));
                        var stamp=File.GetLastWriteTimeUtc(clip);
                        if (inkCancel)
                        {
                            await ClickTool("画笔");
                            await CheckPausedPen("before retake");
                        }
                        await Confirm("重录","重新录制","否");
                        await Until(()=>bar!.IsActive && ButtonFor("继续")!=null && ButtonFor("重录")!=null,"cancel returns");
                        Check(State().StartsWith("已暂停") && recordingPause==null && stamp==File.GetLastWriteTimeUtc(clip) &&
                            before.SequenceEqual(SHA256.HashData(File.ReadAllBytes(clip))),"F09-09 native start, F8, cancel retake preserved original clip and pause");
                        if (!inkCancel)
                        {
                            page.Background=Brushes.Lime;
                            await Task.Delay(300,token);
                            continue;
                        }
                        await CheckPausedPen("after cancellation");
                        MacPointer.MacBarEscape(bar!);
                        await Until(()=>Visible<RecordingInkBoard>()==null && bar!.IsActive &&
                            ButtonFor("操作桌面")?.Classes.Contains("accent")==true &&
                            ButtonFor("画笔")?.Classes.Contains("accent")==false &&
                            ButtonFor("×") is { } close && Accessible(bar,close),"Escape returned to desktop");
                        Check(InSpace() && State().StartsWith("已暂停") && recordingPause==null,
                            "F09-09 Escape returned to desktop without resuming or leaving the full-screen Space");
                    }
                    else Check(firstClip!=null && firstClip!=clip && !File.Exists(firstClip),"F09-09 native retake, F8 reached new clip only");
                    await Confirm("×","退出录屏","是");
                    Check(await run.WaitAsync(token)==null && !File.Exists(clip) && recordingPause==null &&
                        Visible<VideoExportDialog>()==null,"F09-09 native discard cleans clip, no editor or pause shortcut");
                    return;
                }
                if (scope)
                {
                    if (drag)
                    {
                        await Until(()=>bar!.IsActive && MacPointer.MacBarWindowBox(bar)!=null,"active F8 toolbar");
                        if (pass==0) await MoveController(bar!);
                        else Check(bar!.Position==control.Position,$"F09-09 second F8 retained drag at {bar.Position}");
                    }
                    else if (bar!.Position!=control.Position) bar.Position=control.Position;
                    await Until(()=>bar!.IsActive && MacPointer.MacBarWindowBox(bar)==control,"centered paused controller");
                    await Task.Delay(240,token);
                    SpaceState("paused "+pass);
                    Geometry("继续");
                    controlNumber=MacPointer.MacBarIdentity(bar!);
                    if (!MacPointer.MacBarOnScreen(controlNumber) || !MacPointer.MacBarNormalSource(page))
                        throw new IOException("Visible native controller over normal source required");
                    using var positive=await DesktopCapture.Grab(control,true,token) ??
                        throw new IOException("Missing paused controller positive");
                    int changed=0;
                    if (positive.Width!=control.Width || positive.Height!=control.Height)
                        throw new IOException("Positive controller bounds changed");
                    for (int y=0;y<control.Height;y++)
                    for (int x=0;x<control.Width;x++)
                    {
                        var c=positive.GetPixel(x,y);
                        if (c.Red>12 || Math.Abs(c.Blue-(pass==0?255:0))>12 ||
                            Math.Abs(c.Green-(pass==0?0:255))>12) changed++;
                    }
                    Check(changed>control.Width*control.Height/2 && MacPointer.MacBarOnScreen(controlNumber),
                        $"F09-09 positive {pass} live controller id={controlNumber} box={control} changed={changed}");
                    Console.WriteLine($"::notice title=Mac F09-09 positive::pass={pass} id={controlNumber} box={control} changed={changed} sourceLevel=0");
                    positives++;
                    if (pass==1) break;
                    page.Background=Brushes.Lime;
                    await Task.Delay(380,token);
                    continue;
                }
                Geometry("继续");
                if (pass==1) break;
                if (wholeSide) MacPointer.MacBarBackdrop(page,screen,false);
                if (emptyResume)
                {
                    firstClip=Directory.GetFiles(Portable.Workspace("temp"),"clip-*.mkv",SearchOption.AllDirectories).Single();
                    sealedHash=SHA256.HashData(File.ReadAllBytes(firstClip));
                    sealedTime=File.GetLastWriteTimeUtc(firstClip);
                    page.Background=Brushes.Magenta;
                    await Task.Delay(320,token);
                    await ClickNative(bar!,ButtonFor("继续")!,"继续",false);
                    await Until(()=>File.Exists(Path.Combine(Root,"resume-eof")) &&
                        State().StartsWith("续录未开始") && recordingPause==null && bar!.IsVisible &&
                        ButtonFor("继续")!=null && ButtonFor("停止并剪辑")!=null,"empty resume returned paused");
                    await Task.Delay(450,token);
                    Check(SameFirstClip() && !File.Exists(Path.Combine(Root,"resume-retry")) &&
                        Directory.GetFiles(Path.GetDirectoryName(firstClip)!,"*.mkv").Single()==firstClip &&
                        Accessible(bar!,ButtonFor("继续")!) && Accessible(bar!,ButtonFor("停止并剪辑")!),
                        "F09-15 no-output EOF kept first clip and mtime, released F8 and allowed explicit resume or edit");
                }
                else if ((compact || portrait) && !wholeSide && !disconnect)
                {
                    await ClickTool("画笔");
                    var sample=narrow ? new PixelRect(area.X+80,area.Y+12,16,16)
                        : new PixelRect(screen.Width/2-8,screen.Height/2-8,16,16);
                    await Until(()=>Visible<RecordingInkBoard>() is { IsHitTestVisible:true } board &&
                        board.PointToScreen(default)==area.Position && PixelSize.FromSize(board.ClientSize,1)==area.Size &&
                        MacPointer.MacPauseOwns(board,sample,portrait,wideRetina ? screen : null),"native drawing layer");
                    Geometry("继续");
                    Check(Visible<RecordingInkBoard>()?.MacRecordingArea==area,label+" full-size layer"+InkState());
                    if (narrow) await ClickTool("箭头");
                    if (retinaInk) await DrawRetinaMarks(Visible<RecordingInkBoard>()!);
                    else await ClickTool("操作桌面");
                    if (retinaInk)
                        await Until(()=>Visible<RecordingInkBoard>() is { IsHitTestVisible:false, HasMarks:true }
                            && OwnsSource(),"retained marks above original desktop");
                    else await Until(()=>Visible<RecordingInkBoard>()==null,"empty overlay gone");
                    Geometry("继续");
                    Check(ButtonFor("画笔")?.Classes.Contains("accent")==false,
                        label+" native pen, foreground controls above ink, return to desktop");
                }
                page.Background=Brushes.Magenta;
                await Task.Delay(460,token);
                page.Background=Brushes.Lime;
                if (wholeSide) MacPointer.MacBarBackdrop(page,screen,true,activate:false);
                await Task.Delay(320,token);
            }
            if (retinaInk) Check(hiddenAfterUndo==0,$"committed marks hidden {hiddenAfterUndo} times before stop");
            if (wholeSide) MacPointer.MacBarBackdrop(page,screen,false);
            if (narrow || drag) await ClickNative(bar!,ButtonFor("停止并剪辑")!,"停止并剪辑",false);
            else Press("停止并剪辑");
            await Until(()=>Visible<VideoExportDialog>()!=null,"editor");
            if (sideDrag) Console.WriteLine($"::notice title=Mac F09-09 secondary::live drag stopped at {control}, secondary {screen}, real pause/resume and stop reached editor");
            else if (drag) Console.WriteLine("::notice title=Mac F09-09 interaction::native drag, resume, second F8 at dragged position, stop and edit reached editor");
            var editor=Visible<VideoExportDialog>()!;
            await editor.ClipReady(token);
            if (emptyResume)
                Check(SameFirstClip() && File.Exists(Path.Combine(Root,"resume-retry")) &&
                    Directory.GetFiles(Path.GetDirectoryName(firstClip!)!,"clip-*.mkv").Length==2,
                    "F09-15 native retry sealed only the new clip in the same recording");
            // The editor removes sealed clips on success. Decode them while
            // still held, retaining only the positions of errors above 12.
            var masks=new List<byte[]>();
            int split=0;
            int audioFrames=0,inkFrames=0;
            if (mutedReconnect || stages || nativeSpace || retinaInk)
            {
                var session=Directory.GetDirectories(Portable.Workspace("temp"),".FlyPin-*").Single();
                var clips=Directory.GetFiles(session,"clip-*.mkv").Order(StringComparer.Ordinal).ToArray();
                if (clips.Length!=2) throw new IOException("Expected two sealed clips");
                foreach (var clip in clips)
                {
                    int count=int.Parse(Path.GetFileNameWithoutExtension(clip).Split('-').Last());
                    if (mutedReconnect)
                    {
                        if (split>0) await CheckMuteCut(clip,count,0,false);
                        audioFrames+=count;
                    }
                    else if (retinaInk) inkFrames+=count;
                    else await ReadBarStage(clip,pixels,masks,split==0?count:0,count,false,token);
                    if (split==0) split=count;
                }
            }
            await editor.Export(movie).WaitAsync(token);
            Check(await run.WaitAsync(token)==movie && File.Exists(movie) && recordingPause==null,
                label+(withMic?" final mic MP4":" final silent MP4")+
                (mutedReconnect?", two automatic pauses released F8":trayPause?", native status click then F8 released":compact?", two real F8 events released":""));
            if (mutedReconnect) await CheckMuteCut(movie,audioFrames,split*4000,true);
            bool stagesClean=true;
            if (stages)
            {
                await ReadBarStage(movie,pixels,masks,split,masks.Count,true,token);
                // Stage masks are local to the captured display, including
                // when its desktop origin is negative. Never crop the corner.
                stagesClean=CompareBarStages(pixels,masks,split);
            }
            foreach (var (state,phases) in samples)
                Console.WriteLine($"::notice title=Mac F09-09 source::{string.Join(',',phases)} {state}");
            try
            {
                if (scope)
                {
                    if (positives!=2 || !bars.SetEquals([control]))
                        throw new IOException("Both positive controls required");
                    await DescribeMacBarError(movie,pixels,scale,bars,[],timeline,stops,token,presence,
                        nativeSpace ? masks : null);
                    return;
                }
                if (mutedRetake)
                {
                    await VerifyMicTrack();
                    Console.WriteLine("::notice title=Mac F09-15::native microphone off, retake confirmed, replacement MP4 silent throughout");
                    return;
                }
                if (retinaInk)
                {
                    await VerifyRecordedArrow(movie,split,inkFrames,token);
                    return;
                }
                await VerifyBarPixels(movie,"Mac "+mode,pixels,token);
                if (emptyResume)
                    Console.WriteLine("::notice title=Mac F09-15::first resume EOF before output, explicit retry then stop and edit, original and new frames decoded");
                if (stages && !stagesClean)
                    throw new IOException("SCK or FFV1 exceeded the full-frame RGB threshold of 12");
                if (withMic) await VerifyMicTrack();
                else if (reconnect) Console.WriteLine("::notice title=Mac F09-15::original layout restored, explicit resume click, both segments verified");
                else if (encoder) Console.WriteLine("::notice title=Mac F09-15::two real encoder exits, resume then stop and edit, all MP4 pixels checked");
                else if (disconnect) Console.WriteLine($"::notice title=Mac F09-15::disconnected {area}, auto paused, primary {controlsWork}, stop and edit, complete blue and green MP4");
                else if (portrait) Console.WriteLine($"::notice title=Portrait F09-09::source={area}, pixels={pixels}, scale={scale}, simulatedWork={simulated}, options on {work}, toolbar 446x192 within {controlsWork}, native start/pause/resume/stop, ink={!wholeSide}, all MP4 pixels checked");
            }
            catch (IOException error) when ((full || wholeSide) && error.Message.Contains("contamination frame"))
            {
                // Keep the original all-pixel assertion. Diagnose the whole
                // video separately so a failing edge pixel cannot hide a bar.
                using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(12));
                try { await DescribeMacBarError(movie,pixels,scale,bars,
                    (recordingOverlays ?? []).Select(r=>new PixelRect(r.X-screen.X,r.Y-screen.Y,r.Width,r.Height)).ToHashSet(),timeline,stops,limit.Token); }
                catch (Exception cause) { Console.WriteLine("::warning title=Mac F09-09 analysis::"+cause.Message); }
                throw;
            }
        }
        finally
        {
            layerTimer.Stop();
            if (trayPause) RemoveTray();
            if (simulated) MacRecordingWorkspace.TestWork=null;
            page.Close();
        }
    }

    private static async Task ReadBarStage(string path,PixelRect pixels,List<byte[]> masks,
        int blue,int expected,bool exported,CancellationToken token)
    {
        using var decoder=Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"env","bin","ffmpeg")){
            UseShellExecute=false,RedirectStandardOutput=true,
            ArgumentList={"-nostdin","-v","error","-xerror","-i",path,"-map","0:v:0","-threads","1",
                "-fps_mode","passthrough","-pix_fmt","rgb24","-f","rawvideo","pipe:1"}
        }) ?? throw new IOException("No stage decoder");
        try
        {
            using var rows=pixels.Width==1024 && pixels.Height==768 &&
                Environment.GetEnvironmentVariable("FLYPIN_MAC_BAR_STAGES")=="1"
                ? File.Open(Path.Combine(Root,exported?"mp4.rgb":"ffv1.rgb"),FileMode.Append,FileAccess.Write) : null;
            int count=0,n=pixels.Width*pixels.Height,probe=3*((pixels.Height/4)*pixels.Width+pixels.Width/2);
            var frame=new byte[n*3];
            var stream=decoder.StandardOutput.BaseStream;
            while (await stream.ReadAsync(frame.AsMemory(0,1),token)>0)
            {
                await stream.ReadExactlyAsync(frame.AsMemory(1),token);
                bool green=count>=blue;
                if (count>=expected || (frame[probe+1]>frame[probe+2])!=green)
                    throw new IOException($"Unexpected stage phase or extra frame {path} #{count+1}");
                rows?.Write(frame,306*1024*3,12*1024*3);
                var mask=exported?masks[count]:new byte[n];
                if (!exported) masks.Add(mask);
                byte bit=exported?(byte)4:(byte)2;
                for (int i=0,j=0;i<n;i++,j+=3)
                    if (frame[j]>12 || (green ? frame[j+1]<243 || frame[j+2]>12 : frame[j+1]>12 || frame[j+2]<243))
                        mask[i]|=bit;
                count++;
            }
            await decoder.WaitForExitAsync(token);
            if (decoder.ExitCode!=0 || count==0 || count!=expected)
                throw new IOException($"Stage decode {path} frames={count}/{expected} exit={decoder.ExitCode}");
        }
        finally { if (!decoder.HasExited) decoder.Kill(); }
    }

    private static bool CompareBarStages(PixelRect pixels,List<byte[]> masks,int split)
    {
        string trace=Path.Combine(Environment.GetEnvironmentVariable("GITHUB_WORKSPACE")!,"artifacts","checks","bar-native.txt");
        var raw=File.ReadAllLines(trace);
        var data=File.ReadAllBytes(trace+".mask");
        File.Delete(trace+".mask");
        int stride=(pixels.Width*pixels.Height+7)/8;
        if (split<=0 || split>=masks.Count || raw.Length!=masks.Count || data.Length!=stride*masks.Count)
            throw new IOException($"Stage alignment SCK={raw.Length} bytes={data.Length} decoded={masks.Count}");
        // Mutually exclusive bins. Bit 1 = SCK send buffer, 2 = decoded
        // FFV1, 4 = decoded MP4. Each bin compares the same frame and pixel.
        const string bins="S\tF\tSF\tM\tSM\tFM\tSFM";
        var lines=new List<string>{"segment\tframe\thostMs\t"+bins+"\tout_"+bins.Replace("\t","\tout_")};
        if (pixels.Width==1024 && pixels.Height==768)
        {
            var bgra=File.ReadAllBytes(trace+".rows");
            if (bgra.Length!=masks.Count*12*1024*4 ||
                new FileInfo(Path.Combine(Root,"ffv1.rgb")).Length!=bgra.Length/4*3 ||
                new FileInfo(Path.Combine(Root,"mp4.rgb")).Length!=bgra.Length/4*3)
                throw new IOException("Unaligned X304 rows");
            File.WriteAllBytes(Path.Combine(Root,"sck.bgra"),bgra);
            File.Delete(trace+".rows");
        }
        long coordsWritten=0;
        using var coords=new StreamWriter(Path.Combine(Root,"outside.tsv"));
        coords.WriteLine("frame0\tx\ty\tstageBits");
        long[] total=new long[8],outside=new long[8];
        for (int f=0;f<masks.Count;f++)
        {
            int segment=f<split?0:1,number=f+1-segment*split;
            var row=raw[f].Split(' ');
            if (int.Parse(row[0])!=segment || int.Parse(row[1])!=number || long.Parse(row[2])<=0)
                throw new IOException($"Unaligned SCK sample {f+1} {raw[f]}");
            int[] all=new int[8],other=new int[8];
            var mask=masks[f];
            for (int i=0;i<mask.Length;i++)
            {
                int code=mask[i]|((data[f*stride+(i>>3)]>>(i&7))&1);
                if (code==0) continue;
                all[code]++;
                if (i>=48*pixels.Width || i%pixels.Width<pixels.Width-64)
                {
                    if (coordsWritten++<100000)
                        coords.WriteLine($"{f}\t{i%pixels.Width}\t{i/pixels.Width}\t{code}");
                    other[code]++;
                }
            }
            static int Native(int[] a)=>a[1]+a[3]+a[5]+a[7];
            if (Native(other)!=int.Parse(row[4]) || Native(all)-Native(other)!=int.Parse(row[3]))
                throw new IOException($"SCK mask mismatch {f+1}");
            lines.Add($"{segment}\t{number}\t{row[2]}\t"+string.Join("\t",all[1..])+"\t"+string.Join("\t",other[1..]));
            for (int k=1;k<=7;k++) { total[k]+=all[k]; outside[k]+=other[k]; }
        }
        if (coordsWritten>100000) coords.WriteLine($"truncated after 100000 of {coordsWritten}");
        File.WriteAllLines(Path.Combine(Root,"bar-stages.tsv"),lines);
        static string Summary(long[] a)=>$"SCK/FFV1/MP4={a[1]+a[3]+a[5]+a[7]}/{a[2]+a[3]+a[6]+a[7]}/{a[4]+a[5]+a[6]+a[7]} "+
            $"FFV1(+{a[2]+a[6]} -{a[1]+a[5]}) MP4(+{a[4]+a[5]} -{a[2]+a[3]})";
        Console.WriteLine($"::notice title=Mac F09-09 stages::frames={split}+{masks.Count-split} all {Summary(total)} outside {Summary(outside)}");
        return total.All(n=>n==0);
    }

    internal sealed record BarSurface(string Kind,int Level,double X,double Y,double W,double H);
    private sealed record BarSnapshot(int Segment,long Begin,long End,bool Found,PixelPoint? Cursor,List<BarSurface> Layers);
    private sealed record BarDelta(int Segment,int Number,int Count,int Peak,PixelRect Box,string Rgb);

    private static async Task DescribeMacBarError(string movie,PixelRect pixels,int scale,
        HashSet<PixelRect> bars,HashSet<PixelRect> system,List<BarSnapshot> timeline,long[] stops,CancellationToken token,
        List<(int Segment,long Time,bool Visible)>? presence=null,List<byte[]>? strictClips=null)
    {
        using var decoder=Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"env","bin","ffmpeg")){
            UseShellExecute=false,RedirectStandardOutput=true,
            ArgumentList={"-nostdin","-v","error","-i",movie,"-map","0:v:0","-threads","1","-pix_fmt","rgb24","-f","rawvideo","pipe:1"}
        }) ?? throw new IOException("No diagnostic decoder");
        try
        {
            var frame=new byte[pixels.Width*pixels.Height*3];
            var stream=decoder.StandardOutput.BaseStream;
            int total=0,affected=0,first=0,last=0,minX=pixels.Width,minY=pixels.Height,maxX=-1,maxY=-1;
            int blue=0,green=0,peak=0,otherPeak=0;
            int pre=0,post=0,barPeak=0,haloPeak=0;
            bool scope=presence!=null;
            var roi=scope?bars.Single():default;
            bool reversed=false;
            long bad=0,outside=0;
            var deltas=new List<BarDelta>();
            string color="";
            while (await stream.ReadAsync(frame.AsMemory(0,1),token)>0)
            {
                await stream.ReadExactlyAsync(frame.AsMemory(1),token);
                int phasePixel=scope ? 3*((pixels.Height/4)*pixels.Width+pixels.Width/2) : 0;
                bool after=frame[phasePixel+1]>frame[phasePixel+2];
                if (after) post++;
                else { pre++; if (post>0) reversed=true; }
                total++;
                // Compare every pixel of every measured toolbar rectangle,
                // on every frame, including the first frame after resume.
                foreach (var bar in bars)
                for (int row=bar.Y;row<bar.Bottom;row++)
                for (int k=3*(row*pixels.Width+bar.X),end=k+3*bar.Width;k<end;k+=3)
                    barPeak=Math.Max(barPeak,Math.Max(frame[k],
                        Math.Max(after?255-frame[k+1]:frame[k+1],after?frame[k+2]:255-frame[k+2])));
                int count=0;
                int n=0,l=pixels.Width,t=pixels.Height,r=-1,b=-1,worst=0;
                string rgb="-";
                for (int y=0,i=0;y<pixels.Height;y++)
                for (int x=0;x<pixels.Width;x++,i+=3)
                {
                    int error=Math.Max(frame[i],Math.Max(after?255-frame[i+1]:frame[i+1],after?frame[i+2]:255-frame[i+2]));
                    if (scope && x>=roi.X-16 && x<roi.Right+16 && y>=roi.Y-16 && y<roi.Bottom+16 &&
                        (x<roi.X || x>=roi.Right || y<roi.Y || y>=roi.Bottom)) haloPeak=Math.Max(haloPeak,error);
                    bool corner=x>=pixels.Width-64*scale && y<48*scale;
                    if (!corner) otherPeak=Math.Max(otherPeak,error);
                    if (error<=12) continue;
                    minX=Math.Min(minX,x); maxX=Math.Max(maxX,x);
                    minY=Math.Min(minY,y); maxY=Math.Max(maxY,y);
                    if (error>peak)
                    {
                        peak=error;
                        color=$"{frame[i]}/{frame[i+1]}/{frame[i+2]}@{x},{y}";
                    }
                    if (!corner)
                    {
                        outside++;
                        n++;
                        l=Math.Min(l,x); r=Math.Max(r,x); t=Math.Min(t,y); b=Math.Max(b,y);
                        if (error>worst) { worst=error; rgb=$"{frame[i]}/{frame[i+1]}/{frame[i+2]}@{x},{y}"; }
                    }
                    count++;
                }
                deltas.Add(new(after?1:0,after?post:pre,n,worst,n==0 ? default : new PixelRect(l,t,r-l+1,b-t+1),rgb));
                if (count==0) continue;
                if (first==0) first=total;
                last=total;
                if (after) green++; else blue++;
                affected++; bad+=count;
            }
            await decoder.WaitForExitAsync(token);
            if (decoder.ExitCode!=0) throw new IOException("Incomplete diagnostic decode");
            Console.WriteLine($"::notice title=Mac F09-09 strict RGB::threshold=12 affected={affected}/{total} "+
                $"blue={blue} green={green} first={first} last={last} pixels={bad} bounds={minX},{minY}..{maxX},{maxY} "+
                $"peak={peak} rgb={color} outside top-right 64x48pt={outside} otherPeak={otherPeak}");
            var mismatch=bad==0 ? default : new PixelRect(minX,minY,maxX-minX+1,maxY-minY+1);
            var matched=system.Select(r=>new PixelRect(r.X*scale,r.Y*scale,r.Width*scale,r.Height*scale))
                .Where(r=>r.Contains(mismatch)).ToArray();
            if (bars.Count==0)
            {
                Console.WriteLine($"::notice title=Mac F09-09 second screen::frames={pre}+{post} ordered={!reversed} "+
                    $"mismatch={mismatch} systemPixels={string.Join('/',matched)} fullRGB=FAIL");
                return;
            }
            if (presence!=null)
            {
                var path=Path.Combine(Environment.GetEnvironmentVariable("GITHUB_WORKSPACE")!,"artifacts","checks","bar-native.txt");
                var pairs=File.ReadAllLines(path).Select(row=>row.Split(' ')).ToArray();
                if (pairs.Length!=total || total<10 || pairs.Any(row=>row.Length!=10))
                    throw new IOException($"Incomplete native scope samples {pairs.Length}/{total}");
                int rawPeak=pairs.Max(row=>int.Parse(row[8])),rawHalo=pairs.Max(row=>int.Parse(row[9]));
                int observed=0,shown=0,inSpace=0;
                var log=new List<string>();
                for (int i=0;i<total;i++)
                {
                    var row=pairs[i];
                    var delta=deltas[i];
                    long t=long.Parse(row[2]);
                    if (int.Parse(row[0])!=delta.Segment || int.Parse(row[1])!=delta.Number || t<=0)
                        throw new IOException("Raw/decoded segment alignment failed");
                    var nearest=presence.Where(s=>s.Segment==delta.Segment).OrderBy(s=>Math.Abs(s.Time-t)).FirstOrDefault();
                    if (Math.Abs(nearest.Time-t)<=125) { observed++; if (nearest.Visible) shown++; }
                    var source=timeline.Where(s=>s.Segment==delta.Segment).MinBy(s=>Math.Abs(s.End-t));
                    bool full=source is { Found:true } && Math.Abs(source.End-t)<=125;
                    if (full) inSpace++;
                    log.Add($"{i} {string.Join(' ',row)} nearest={nearest.Time} visible={nearest.Visible} source={full}");
                }
                File.WriteAllLines(Path.Combine(Path.GetDirectoryName(movie)!,"controller-frames.txt"),log);
                string summary=$"F09-09 scoped frames={pre}+{post} ROI={roi} raw={rawPeak}/{rawHalo} mp4={barPeak}/{haloPeak} "+
                    $"sampled={observed}/{total} shown={shown} absoluteRGB={(bad==0?"PASS":"FAIL")}";
                Console.WriteLine("::notice title=Mac F09-09 scope::"+summary);
                Check(!reversed && pre>=5 && post>=5 && rawPeak<=12 && rawHalo<=12 && barPeak<=12 && haloPeak<=12 &&
                    observed==total && shown==0,summary);
                if (strictClips!=null)
                {
                    long corner=pairs.Sum(row=>long.Parse(row[3]));
                    long outsideRaw=pairs.Sum(row=>long.Parse(row[4]));
                    long ffv1=strictClips.Sum(mask=>mask.LongCount(b=>b!=0));
                    string result=$"native Space={inSpace}/{total} SCK={corner}+{outsideRaw} FFV1={ffv1} MP4={bad} "+
                        $"threshold=12 controlVisible={shown}";
                    Console.WriteLine("::notice title=Mac F09-09 strict fullscreen::"+result);
                    Check(inSpace==total && strictClips.Count==total && corner==0 && outsideRaw==0 && ffv1==0 && bad==0,
                        "F09-09 "+result);
                }
                return;
            }
            bool clean=bars.Count>0 && barPeak<=12 && !reversed && pre>=5 && post>=5 &&
                bars.All(r=>mismatch.Width<r.Width && mismatch.Height<r.Height && !r.Intersects(mismatch));
            Console.WriteLine($"::notice title=Mac F09-09 toolbar only::clean={clean} threshold=12 peak={barPeak} "+
                $"frames={pre}+{post} ordered={!reversed} bars={string.Join('/',bars)} "+
                $"mismatch={mismatch} same system rect covers all mismatches={matched.Length>0} "+
                $"systemPixels={string.Join('/',matched)} fullRGB=FAIL");
            var lines=new List<string>();
            foreach (var s in timeline)
                lines.Add($"sample {s.Segment} {s.Begin}..{s.End} source={s.Found} cursor={s.Cursor} "+string.Join(" / ",s.Layers));
            var abnormal=new List<string>();
            var trace=Path.Combine(Environment.GetEnvironmentVariable("GITHUB_WORKSPACE")!,"artifacts","checks","bar-native.txt");
            var raw=File.ReadAllLines(trace).Select(x=>x.Split(' ')).ToArray();
            lines.AddRange(raw.Select(x=>"raw "+string.Join(" ",x)));
            bool aligned=raw.Length==total && !reversed && raw.Select((x,i)=>x[0]==deltas[i].Segment.ToString() &&
                int.Parse(x[1])==deltas[i].Number && long.Parse(x[2])>0).All(v=>v);
            Console.WriteLine($"::notice title=Mac F09-09 native::samples={raw.Length}/{total} aligned={aligned} "+
                $"corner={raw.Sum(x=>int.Parse(x[3]))} outside={raw.Sum(x=>int.Parse(x[4]))} "+
                string.Join("/",raw.Where(x=>x[4]!="0").Take(2).Select(x=>string.Join(" ",x))));
            int index=0;
            foreach (var d in deltas)
            {
                // The decoded MP4 has no shared host clock. Align each
                // 12 fps segment to its own F8 event and retain the full
                // sample history for checking adjacent frames and latency.
                var end=stops[d.Segment];
                var estimate=end-((d.Segment==0 ? pre : post)-d.Number)*1000L/12;
                if (aligned) estimate=long.Parse(raw[index][2]);
                index++;
                var group=timeline.Where(s=>s.Segment==d.Segment && s.Found).ToArray();
                var near=group.OrderBy(s=>Math.Abs((s.Begin+s.End)/2-estimate)).FirstOrDefault();
                string line=$"{d.Segment}:{d.Number} n={d.Count} box={d.Box} peak={d.Peak} rgb={d.Rgb} ~ms={estimate} f8={end}";
                if (d.Count!=0)
                {
                    bool Overlap(BarSurface w)=>w.X*scale<d.Box.Right && w.Y*scale<d.Box.Bottom &&
                        (w.X+w.W)*scale>d.Box.X && (w.Y+w.H)*scale>d.Box.Y;
                    var hits=group.Where(s=>Math.Abs((s.Begin+s.End)/2-estimate)<=125)
                        .SelectMany(s=>s.Layers.Where(Overlap).Select(w=>$"{w.Kind}@{w.Level}[{w.X},{w.Y},{w.W},{w.H}]")).Distinct();
                    line+=$" nearest={near?.Begin} cursor={near?.Cursor} +/-125ms=[{string.Join('/',hits)}]";
                    abnormal.Add(line);
                }
                lines.Add(line);
            }
            File.WriteAllLines(Path.Combine(Path.GetDirectoryName(movie)!,"frame-layers.txt"),lines);
            Console.WriteLine("::notice title=Mac F09-09 outside per frame::blue then green >12 counts "+
                string.Join(" / ",deltas.GroupBy(d=>d.Segment).Select(g=>string.Join(',',g.Select(d=>d.Count))))+
                $" layers={timeline.Count} absent={timeline.Count(s=>!s.Found)}. SCStream display time aligned={aligned}.");
            if (abnormal.Count>0)
                Console.WriteLine("::notice title=Mac F09-09 outside samples::"+
                    string.Join(" / ",abnormal.Take(2).Append(abnormal.Last()).Distinct().Select(x=>x[..Math.Min(x.Length,265)])));
        }
        finally { if (!decoder.HasExited) decoder.Kill(); }
    }
}

internal static partial class MacPointer
{
    [DllImport(Obj, EntryPoint="objc_msgSend")]
    private static extern double ReadBarScale(nint window,nint selector);
    internal static bool RetinaInkAbove(Window page,RecordingInkBoard layer,PixelRect area,PixelRect screen)
    {
        var displays=ActiveDisplays();
        if (displays.Length!=2 || !displays.Contains(screen) || !screen.Contains(area) ||
            layer.MacRecordingArea!=area || !MacPauseAllowed() ||
            InkFlag(NativeWindow(layer),sel_registerName("ignoresMouseEvents"))==0) return false;
        var main=displays.Single(d=>d.Position==default);
        var lower=MacBarIdentity(page);
        var upper=MacBarIdentity(layer);
        if (lower<=0 || upper<=0) return false;
        foreach (int x in new[]{area.X+2,area.X+area.Width/2,area.Right-3})
        foreach (int y in new[]{area.Y+2,area.Y+area.Height/2,area.Bottom-3})
        {
            var hit=ScrollWindowAt(new(x,y));
            if (hit!=lower && (hit!=upper || AtPoint(objc_getClass("NSWindow"),
                sel_registerName("windowNumberAtPoint:belowWindowWithWindowNumber:"),
                new Pair { X=x,Y=main.Height-y },upper)!=lower)) return false;
        }
        return true;
    }
    internal static double BarBacking(Window window) =>
        ReadBarScale(NativeWindow(window),sel_registerName("backingScaleFactor"));

    [DllImport(CG)] private static extern nint CGDisplayCopyAllDisplayModes(uint display,nint options);
    [DllImport(CG)] private static extern nuint CGDisplayModeGetWidth(nint mode);
    [DllImport(CG)] private static extern nuint CGDisplayModeGetHeight(nint mode);

    // Read supported point sizes, never switch the runner's display mode.
    internal static string MacModeSummary()
    {
        var list=CGDisplayCopyAllDisplayModes(CGMainDisplayID(),0);
        if (list==0) return "mode list unavailable";
        try
        {
            var sizes=new HashSet<PixelSize>();
            for(nint i=0;i<CFArrayGetCount(list);i++)
            {
                var mode=CFArrayGetValueAtIndex(list,i);
                sizes.Add(new((int)CGDisplayModeGetWidth(mode),(int)CGDisplayModeGetHeight(mode)));
            }
            return $"modes={sizes.Count} smallest width={sizes.OrderBy(s=>s.Width).ThenBy(s=>s.Height).FirstOrDefault()} "+
                $"sub446={sizes.Count(s=>s.Width<446)}";
        }
        finally { CFRelease(list); }
    }

    private static class BarWindowKeys
    {
        internal static readonly nint OwnerName=Marshal.ReadIntPtr(
            NativeLibrary.GetExport(NativeLibrary.Load(CG),"kCGWindowOwnerName"));
    }
    internal static string MacBarCoverage(Window page,PixelRect screen,out HashSet<PixelRect> system,
        List<SaveWindow.BarSurface>? snapshot=null)
    {
        system=[];
        var source=NativeWindow(page);
        if (!MacPauseAllowed() || !page.IsVisible || source==0)
            throw new IOException("Missing screen sample");
        var number=Send(source,sel_registerName("windowNumber"));
        var corner=new PixelRect(screen.Right-64,screen.Y,64,48);
        var samples=new PixelPoint[]{new(screen.Right-12,screen.Y+4),new(screen.Right-12,screen.Y+10),new(screen.Right-8,screen.Y+8),
            new(screen.Right-22,screen.Y+14),new(screen.Right-48,screen.Y+24),new(screen.X+24,screen.Y+6),
            new(screen.X+screen.Width/2,screen.Y+screen.Height/2)};
        var hits=snapshot==null ? string.Concat(samples.Select(p=>ScrollWindowAt(p)==number ? "1":"0")) : "";
        var owners=new List<string>();
        var list=CGWindowListCopyWindowInfo(1|16,0);
        if (list==0) throw new IOException("No active window list");
        bool found=false;
        try
        {
            var integer=sel_registerName("intValue");
            for (nint i=0;i<CFArrayGetCount(list);i++)
            {
                var w=CFArrayGetValueAtIndex(list,i);
                int Value(nint key)=>GetInteger(CFDictionaryGetValue(w,key),integer);
                if (Value(WindowKeys.Number)==number) { found=true; break; }
                var bounds=CFDictionaryGetValue(w,WindowKeys.Frame);
                if (bounds==0 || CGRectMakeWithDictionaryRepresentation(bounds,out var box)==0) continue;
                var frame=new PixelRect((int)box.Origin.X,(int)box.Origin.Y,(int)box.Size.X,(int)box.Size.Y);
                if (!frame.Intersects(snapshot==null ? corner : screen)) continue;
                int pid=Value(WindowKeys.Owner);
                var app=WithObject(objc_getClass("NSRunningApplication"),sel_registerName("runningApplicationWithProcessIdentifier:"),pid);
                var bundle=Send(app,sel_registerName("bundleIdentifier"));
                string? name=Marshal.PtrToStringUTF8(Send(bundle,sel_registerName("UTF8String")));
                // WindowServer can have no running NSApplication. Only
                // disclose a recognized system component or a category.
                var owner=CFDictionaryGetValue(w,BarWindowKeys.OwnerName);
                string? label=Marshal.PtrToStringUTF8(Send(owner,sel_registerName("UTF8String")));
                string kind=pid==Environment.ProcessId ? "self" : label switch {
                    "WindowServer" or "Window Server"=>"WindowServer",
                    "ControlCenter" or "Control Center"=>"ControlCenter",
                    "SystemUIServer" or "System UI Server"=>"SystemUIServer",
                    "replayd" or "screencaptureui"=>label,
                    _=>name?.StartsWith("com.apple.",StringComparison.Ordinal)==true ? name : "other"
                };
                if (snapshot!=null)
                {
                    snapshot.Add(new(kind,Value(WindowKeys.Layer),box.Origin.X,box.Origin.Y,box.Size.X,box.Size.Y));
                    continue;
                }
                if (kind is not ("self" or "other")) system.Add(frame);
                owners.Add($"{kind}@{Value(WindowKeys.Layer)}[{frame}]");
            }
        }
        finally { CFRelease(list); }
        if (snapshot!=null) return found?"found":"absent";
        return $"source={found} level={Send(source,sel_registerName("level"))} ownHits={hits} "+
            $"cornerAbove={string.Join('/',owners.Take(4))} count={owners.Count} cursor={InkCursor()}";
    }

    // Cover the menu and Dock only with our own temporary test image while
    // the recorder is already hidden. Never change the controller or OS UI.
    internal static void MacBarBackdrop(Window page,PixelRect screen,bool cover,bool activate=true)
    {
        var window=NativeWindow(page);
        if (window==0 || !page.IsVisible || GetInteger(Send(objc_getClass("NSRunningApplication"),
            sel_registerName("currentApplication")),sel_registerName("processIdentifier"))!=Environment.ProcessId)
            throw new IOException("Missing Mac source window");
        SetWindowInteger(window,sel_registerName("setLevel:"),cover ? CGWindowLevelForKey(8)+2 : 0);
        if (!cover) return;
        CoverDisplay(page,screen);
        if (activate) page.Activate();
    }

    [DllImport(CG,EntryPoint="CGEventGetFlags")] private static extern ulong BarEventFlags(nint evt);
    internal static nint MacBarIdentity(Window host)=>Send(NativeWindow(host),sel_registerName("windowNumber"));
    internal static bool MacBarNativeSpace(Window page)
    {
        var window=NativeWindow(page);
        // NSWindowStyleMaskFullScreen, plus the Space actually on screen.
        return window!=0 && (Send(window,sel_registerName("styleMask")) & (1<<14))!=0 &&
            InkFlag(window,sel_registerName("isOnActiveSpace"))!=0;
    }
    internal static string MacBarSpaceState(Window page)
    {
        var window=NativeWindow(page);
        return $"style={Send(window,sel_registerName("styleMask"))} level={Send(window,sel_registerName("level"))} "+
            $"onActiveSpace={InkFlag(window,sel_registerName("isOnActiveSpace"))} cursor={InkCursor()}";
    }
    internal static bool MacBarNormalSource(Window host)=>Send(NativeWindow(host),sel_registerName("level"))==0;
    internal static bool MacBarOnScreen(nint number)
    {
        if (number<=0) throw new IOException("Missing native bar identity");
        var list=CGWindowListCopyWindowInfo(1|16,0);
        if (list==0) throw new IOException("Missing native window list");
        try
        {
            for (nint i=0;i<CFArrayGetCount(list);i++)
                if (GetInteger(CFDictionaryGetValue(CFArrayGetValueAtIndex(list,i),WindowKeys.Number),
                    sel_registerName("intValue"))==number) return true;
            return false;
        }
        finally { CFRelease(list); }
    }
    internal static PixelRect? MacBarWindowBox(Window host)
    {
        var number=Send(NativeWindow(host),sel_registerName("windowNumber"));
        var list=number>0 ? CGWindowListCopyWindowInfo(8,(uint)number) : 0;
        if (list!=0)
        {
            try
            {
                if (CFArrayGetCount(list)==1)
                {
                    var bounds=CFDictionaryGetValue(CFArrayGetValueAtIndex(list,0),WindowKeys.Frame);
                    if (bounds!=0 && CGRectMakeWithDictionaryRepresentation(bounds,out var r)!=0)
                        return new PixelRect((int)r.Origin.X,(int)r.Origin.Y,(int)r.Size.X,(int)r.Size.Y);
                }
            }
            finally { CFRelease(list); }
        }
        return null;
    }
    internal static string MacBarLayer(Window board,Window? bar,PixelRect screen)
    {
        var ink=NativeWindow(board);
        var controls=bar==null ? 0 : NativeWindow(bar);
        if (ink==0 || controls==0) return "missing native window";
        var number=Send(ink,sel_registerName("windowNumber"));
        var level=sel_registerName("level");
        var frame=MacBarWindowBox(board);
        var center=ScrollWindowAt(new(screen.Width/2,screen.Height/2));
        return $"native={frame} levels={Send(controls,level)}/{Send(ink,level)} "+
            $"center={center==number} passThrough={InkFlag(ink,sel_registerName("ignoresMouseEvents"))}";
    }

    internal static bool MacBarTarget(Window bar,PixelPoint point,RecordingInkBoard? drawing=null)
    {
        // After drawing, AppKit can make this take's own transparent window
        // key. Exercise the first real click back on the controller.
        var window=NativeWindow(bar);
        if (window==0 || !bar.IsVisible) return false;
        var number=Send(window,sel_registerName("windowNumber"));
        var app=Send(objc_getClass("NSApplication"),sel_registerName("sharedApplication"));
        var workspace=Send(objc_getClass("NSWorkspace"),sel_registerName("sharedWorkspace"));
        var front=Send(workspace,sel_registerName("frontmostApplication"));
        var modal=Send(app,sel_registerName("modalWindow"));
        return geteuid()!=0 && MacPauseAllowed() && CGPreflightPostEventAccess()!=0 && CanReadControls() &&
            InkFlag(window,sel_registerName("isVisible"))!=0 &&
            InkFlag(window,sel_registerName("ignoresMouseEvents"))==0 &&
            GetInteger(front,sel_registerName("processIdentifier"))==Environment.ProcessId &&
            (modal==0 || modal==window && (bar is RecordingOptions ||
                bar.Owner is Window { Title:"FlyPin · 录屏" } && bar.Title is "重新录制" or "退出录屏")) &&
            (bar.IsActive && Send(app,sel_registerName("keyWindow"))==window ||
                drawing is { IsActive:true,IsVisible:true,IsHitTestVisible:true } &&
                MacBarIdentity(drawing)>0 &&
                WithObject(app,sel_registerName("windowWithWindowNumber:"),MacBarIdentity(drawing))==NativeWindow(drawing) &&
                Send(app,sel_registerName("keyWindow"))==NativeWindow(drawing)) &&
            number>0 && ScrollWindowAt(point)==number;
    }

    internal static void MacBarF8(Window page)=>PostBarKey(page,0x64,"F8");
    internal static void MacBarEscape(Window bar)=>PostBarKey(bar,0x35,"Escape");
    internal static void MacBarUndo(Window page)=>PostBarKey(page,0x06,"Cmd+Z",1UL<<20);
    private static void PostBarKey(Window page,ushort code,string key,ulong modifiers=0)
    {
        var app=Send(objc_getClass("NSApplication"),sel_registerName("sharedApplication"));
        var workspace=Send(objc_getClass("NSWorkspace"),sel_registerName("sharedWorkspace"));
        foreach (byte down in new byte[]{1,0})
        {
            var front=Send(workspace,sel_registerName("frontmostApplication"));
            if (geteuid()==0 || !MacPauseAllowed() || CGPreflightPostEventAccess()==0 || !CanReadControls() ||
                !page.IsActive || !page.IsVisible || GetInteger(front,sel_registerName("processIdentifier"))!=Environment.ProcessId ||
                Send(app,sel_registerName("modalWindow"))!=0 || Send(app,sel_registerName("keyWindow"))!=NativeWindow(page))
                throw new IOException(key+" requires our own foreground key window and existing input access");
            var evt=CGEventCreateKeyboardEvent(0,code,down);
            if (evt==0) throw new IOException("Cannot create "+key);
            try
            {
                // Quartz can inherit the modifier from our preceding key-down.
                // Reject any unrelated flag and release Command on key-up.
                var flags=BarEventFlags(evt)&0x1F0000;
                if (flags!=0 && (down!=0 || flags!=modifiers))
                    throw new IOException($"Unexpected {key} modifier={flags:X}, down={down}");
                if (modifiers!=0) CGEventSetFlags(evt,down!=0 ? modifiers : 0);
                CGEventPost(0,evt);
            }
            finally { CFRelease(evt); }
        }
    }
}
#endif
