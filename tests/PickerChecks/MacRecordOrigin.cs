#if CLASSIC_NATIVE
using System.Diagnostics;
using System.Runtime.InteropServices;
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
    // AppKit draws the source in a different process. Only the path picker
    // is stubbed. Route commands through the actual visible Avalonia controls.
    internal async Task CheckMacRecordOrigin(IClassicDesktopStyleApplicationLifetime app)
    {
        static string? Env(string name)=>Environment.GetEnvironmentVariable(name);
        var route=Env("FLYPIN_RECORD_ORIGIN_MAC");
        var workspace=Env("GITHUB_WORKSPACE") ?? "";
        string rid=RuntimeInformation.RuntimeIdentifier;
        if (!OperatingSystem.IsMacOS() || !MacPointer.MacPauseAllowed() ||
            route is not ("move" or "closed" or "covered" or "fresh") ||
            Env("RUNNER_ENVIRONMENT")!="github-hosted" || Env("GITHUB_ACTIONS")!="true" ||
            Env("FLYPIN_CI_MAC_ORIGIN")!="native" || Env("FLYPIN_TEST_MIC")!="tone" ||
            !Path.IsPathFullyQualified(workspace) || rid!=Env("RID") ||
            Root!=Path.Combine(workspace,"artifacts","parity",rid,"capture-origin-mac-"+route) ||
            Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)!=
                Path.Combine(workspace,"artifacts","checks","bin","FlyPin.Save","release") ||
            app.MainWindow!=this || IsVisible || !workbench || capturing || canReactivate ||
            tray!=null || source!=null || registered.Count!=0 || TestRecordDialog ||
            testCaptureSource!=null || testMediaSelection!=null || RecordingHost.Fixture || !RecordingToolbar.Available ||
            Portable.Data!=Path.Combine(Root,"env","data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any() ||
            Screens.All is not [var screen] || MacPointer.ActiveDisplays() is not [var area] ||
            screen.Bounds!=area || area.Position!=default || screen.Scaling is not (1 or 2))
            throw new IOException("Expected an isolated native Mac workbench and preauthorized display");
        int scale=(int)screen.Scaling;
        var work=screen.WorkingArea;
        var frame=new PixelSize(area.Width*scale,area.Height*scale);
        var old=new PixelRect(work.X+32,work.Y+64,224,128);
        var fresh=new PixelRect(work.Right-256,work.Y+94,224,128);
        PixelRect Pixels(PixelRect rect)=>new(rect.X*scale,rect.Y*scale,rect.Width*scale,rect.Height*scale);
        var selection=Pixels(old);
        if (work.Width<1000 || work.Height<580 || !work.Contains(old) || !work.Contains(fresh) ||
            new[]{old,fresh}.Any(r=>RecordingToolbar.Layout(area,frame,Pixels(r),1) is not
                { Placement:not null, Actual:var mapped } || mapped!=r))
            throw new IOException($"No safe Mac recording layout on {work} scale={scale}");
        string label="F09-04 Mac "+route;
        string output=Directory.CreateDirectory(Path.Combine(Root,"output")).FullName;
        string movie=Path.Combine(output,"origin.mp4");
        Folder.Text=output;
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(32));
        var token=timeout.Token;
        RecordingOptions? Options()=>app.Windows.OfType<RecordingOptions>().SingleOrDefault(w=>w.IsVisible);
        Window? Bar()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="FlyPin · 快速 MP4");
        Button? Stop()=>Bar()?.GetVisualDescendants().OfType<Button>().SingleOrDefault(b=>
            b.Name=="save" && b.IsEffectivelyVisible && b.IsEffectivelyEnabled && b.Content as string=="停止并保存");
        void Trace(string text)=>File.AppendAllText(Path.Combine(Root,"steps.txt"),text+"\n");
        async Task Until(Func<bool> ready,string stage)
        {
            Trace(stage);
            while (!ready())
            {
                if (token.IsCancellationRequested) throw new IOException($"{label} {stage}: {Message.Text}");
                await Task.Delay(35);
            }
        }
        using var peer=Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"env","recorder","mac-record-origin")){
            UseShellExecute=false,RedirectStandardInput=true,RedirectStandardOutput=true,
            ArgumentList={(old.X-24).ToString(),(old.Y-24).ToString(),(fresh.X-24).ToString(),(fresh.Y-24).ToString()}
        }) ?? throw new IOException("AppKit source did not start");
        async Task<(int Old,int New,int Back,int Cover)> Change(string command)
        {
            if (command!="ready") await peer.StandardInput.WriteLineAsync(command);
            string? reply=await peer.StandardOutput.ReadLineAsync(token);
            if (reply?.Split(' ') is not [var cmd,var original,var current,var back,var cover] || cmd!=command)
                throw new IOException("AppKit command "+command+" missing acknowledgement");
            return (int.Parse(original),int.Parse(current),int.Parse(back),int.Parse(cover));
        }
        void Verify(int number,PixelRect rect,int cover=0)
        {
            if (number<=0 || peer.HasExited || !MacPointer.MacPauseAllowed() ||
                MacPointer.ActiveDisplays() is not [var now] || now!=area)
                throw new IOException("Lost AppKit source");
            var windows=new Dictionary<int,SnapWindow>();
            MacPointer.WindowBoxes(windows);
            bool Owned(int id)=>windows.Values.Any(w=>w.Handle==id && w.ProcessId==peer.Id);
            if (!Owned(number) || cover!=0 && !Owned(cover)) throw new IOException("AppKit window owner changed");
            foreach (int x in new[]{4,96,218})
            foreach (int y in new[]{4,62,122})
                if (MacPointer.ScrollWindowAt(new(rect.X+x,rect.Y+y))!=(cover!=0 && x==96 && y==62 ? cover : number))
                    throw new IOException($"AppKit target obscured at {rect} + {x},{y}; options={Options()?.Position}");
        }
        static bool Match(SKColor pixel,int rgb)=>Math.Abs(pixel.Red-(rgb>>16))<=18 &&
            Math.Abs(pixel.Green-((rgb>>8)&255))<=18 && Math.Abs(pixel.Blue-(rgb&255))<=18;
        async Task<SKBitmap> Sample(int number,PixelRect rect,int cover=0)
        {
            Verify(number,rect,cover);
            var image=await DesktopCapture.Grab(rect,true,token) ?? throw new IOException("Mac source unreadable");
            Verify(number,rect,cover);
            if (image.Width!=selection.Width || image.Height!=selection.Height) throw new IOException("Mac scale changed");
            return image;
        }
        try
        {
            var first=await Change("ready");
            var initial=await Sample(first.Old,old);
            var scene=await SnapTargets.Read(area,frame,token,false);
            var target=scene.RecordingTarget(selection) ?? throw new IOException("Missing AppKit recording target");
            var anchor=new ReviewAnchor(area,frame,selection,ReviewAnchor.CurrentBackend) { ActiveWindow=target };
            Check(first.Back>0 && first.Back!=first.Old && target.Window.Process==peer.Id &&
                target.Window.Handle==first.Old && Match(initial.GetPixel(20,20),0x2266bb),
                $"{label} source {old} x{scale} bound to independent blue NSWindow");
            SetSource(initial,anchor:anchor);
            Show();
            await pendingPreview.WaitAsync(token);
            int other=0;
            if (route=="fresh")
            {
                // On a 1024-point display the workbench spans almost the
                // whole desktop. Leave room for the second NSWindow's
                // 24-point border without hiding or minimizing this one.
                PixelRect Workbench()=>new(this.PointToScreen(default),PixelSize.FromSize(ClientSize,1));
                var home=Position;
                int shift=Workbench().Right-(fresh.X-40);
                if (shift>0)
                {
                    Position=new PixelPoint(home.X-shift,home.Y);
                    await Until(()=>IsVisible && Workbench().Right<=fresh.X-24 &&
                        Workbench().Intersect(work) is { Width:>=400, Height:>=300 },"make room for second source");
                }
                Trace($"visible workbench={Workbench()} second={fresh}");
                other=(await Change("new")).New;
                using var later=await Sample(other,fresh);
                Check(IsVisible && !Workbench().Intersects(fresh) && other!=first.Old &&
                    Match(later.GetPixel(20,20),0x2266bb),"Distinct current window");
                InvokeShortcut(0);
                Window? Picker()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="选择截图区域");
                await Until(()=>Picker()?.ClientSize.Width>300,"current selection");
                var host=Picker()!;
                if (shift>0 && !IsVisible) Position=home;
                await Task.Delay(190,token);
                host.GetVisualDescendants().OfType<RegionPicker>().Single()
                    .CompleteQuestionSelection(host,"plain-record-key",Pixels(fresh));
            }
            else
            {
                var button=workbenchCommands["长截图 / 录屏…"];
                await Until(()=>button.IsEffectivelyVisible && button.Bounds.Width>0,"workbench");
                button.BringIntoView();
                var menu=BuildMediaMenu();
                var record=menu.Items.OfType<MenuItem>().Single(m=>m.Header as string=="录制 MP4 / GIF / WebP");
                menu.Open(button);
                try
                {
                    await Until(()=>record.IsEffectivelyVisible && record.Bounds.Width>0,"record command");
                    Check(record.IsEffectivelyEnabled && CurrentReviewAnchor()==anchor,"workbench anchor");
                    record.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                }
                finally { if (menu.IsOpen) menu.Close(); }
            }
            await Until(()=>Options()?.ClientSize.Width>300 || !capturing,"recording options");
            var dialog=Options() ?? throw new IOException("Options missing: "+Message.Text);
            dialog.UpdateLayout();
            T Field<T>(string name) where T:Control=>dialog.GetVisualDescendants().OfType<T>().Single(c=>c.Name==name);
            Field<CheckBox>("inputCues").IsChecked=false;
            Field<CheckBox>("quick").IsChecked=true;
            dialog.ChooseQuickPath=()=>Task.FromResult<string?>(movie);
            Check(!IsVisible && dialog.Source==0 && !dialog.Clicks && dialog.Camera==null &&
                Field<Button>("start").IsEffectivelyEnabled && CurrentReviewAnchor()==anchor &&
                !Directory.EnumerateFileSystemEntries(output).Any(),"Unchanged document before start");
            var next=await Change(route);
            bool recordable=route is "move" or "fresh";
            int oldId=route=="covered" ? first.Old : first.Back;
            using var previous=await Sample(oldId,old,next.Cover);
            Check(next.Back==first.Back && (route=="covered" ?
                next.Old==first.Old && next.Cover>0 && Match(previous.GetPixel(4,4),0x2266bb) :
                Match(previous.GetPixel(4,4),0xda33c4)) &&
                Match(previous.GetPixel(96*scale,62*scale),0xda33c4) &&
                (route is "fresh" or "closed" ? next.Old==0 : next.Old==first.Old),
                "Stale rectangle visibly changed before confirmation");
            if (recordable)
            {
                using var live=await Sample(next.New,fresh);
                Check(next.New==(route=="move"?first.Old:other) && Match(live.GetPixel(20,20),0xed4435) &&
                    Match(live.GetPixel(180*scale,96*scale),0xf5c628),"New live quadrant pattern");
            }
            int bars=0,sessions=0;
            using var watch=new FileSystemWatcher(output,".FlyPin-*") { NotifyFilter=NotifyFilters.DirectoryName };
            watch.Created+=(_,_)=>Interlocked.Increment(ref sessions);
            watch.EnableRaisingEvents=true;
            using var observe=Window.WindowOpenedEvent.AddClassHandler<Window>((w,_)=>{
                if (w.Title is "FlyPin · 快速 MP4" or "FlyPin · 录屏") bars++;
            },RoutingStrategies.Direct,true);
            Field<Button>("start").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(()=>!capturing || Stop()!=null && Bar()!.GetVisualDescendants().OfType<TextBlock>()
                .Any(t=>t.Name=="recordingStatus" && t.Text?.StartsWith("录制中")==true),"start recording");
            if (Stop() is { } stop)
            {
                if (recordable)
                {
                    Verify(next.New,fresh);
                    await Task.Delay(1200,token);
                    Verify(next.New,fresh);
                    Check(Directory.GetDirectories(output,".FlyPin-*").Length==1 && !File.Exists(movie),
                        "Single isolated pending MP4 session");
                }
                stop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            await Until(()=>!capturing && IsVisible,"restore workbench");
            Check(dialog.FastPath==movie && Options()==null && Bar()==null && CurrentReviewAnchor()==anchor &&
                source==initial && Match(initial.GetPixel(20,20),0x2266bb),"Original blue workbench and binding restored");
            if (recordable)
            {
                Check(lastRecording==movie && bars==1 && File.Exists(movie) && !Directory.EnumerateDirectories(output).Any(),
                    label+" restored workbench after single quick recording: "+Message.Text);
                await VerifyMacOriginVideo(movie,Pixels(fresh),scale,label,token);
            }
            else Check(Message.Text=="原窗口已变化、不可见或被遮挡。请恢复原窗口或重新框选录屏区域。" &&
                bars==0 && Volatile.Read(ref sessions)==0 && lastRecording==null && !Directory.EnumerateFileSystemEntries(output).Any(),
                label+" refused stale crop, no toolbar, session or file: "+Message.Text);
        }
        finally
        {
            pendingSelection?.Cancel();
            Options()?.Close(false);
            if (IsVisible) Hide();
            if (!peer.HasExited)
            {
                peer.StandardInput.Close();
                try { await peer.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)); }
                catch (TimeoutException) { peer.Kill(); await peer.WaitForExitAsync(); }
            }
        }
    }

    private static async Task VerifyMacOriginVideo(string movie,PixelRect expected,int scale,string label,CancellationToken token)
    {
        var info=new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"env","bin","ffmpeg")) {
            UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true,
            ArgumentList={"-nostdin","-v","info","-protocol_whitelist","file","-i",movie,"-an",
                "-fps_mode","passthrough","-pix_fmt","rgb24","-f","rawvideo","pipe:1"}
        };
        using var decoder=Process.Start(info) ?? throw new IOException("Missing FFmpeg");
        var log=decoder.StandardError.ReadToEndAsync(token);
        var pixels=new byte[expected.Width*expected.Height*3];
        int frames=0,worst=0;
        try
        {
            while (await decoder.StandardOutput.BaseStream.ReadAsync(pixels.AsMemory(0,1),token)!=0)
            {
                await decoder.StandardOutput.BaseStream.ReadExactlyAsync(pixels.AsMemory(1),token);
                foreach (int x in new[]{4,70,81,156,219})
                foreach (int y in new[]{4,40,51,94,123})
                {
                    int rgb=y<46 ? (x<76?0xed4435:0x27c668) : (x<76?0x2766de:0xf5c628);
                    int at=(expected.Width*y+x)*scale*3;
                    for (int i=0;i<3;i++) worst=Math.Max(worst,Math.Abs(pixels[at+i]-((rgb>>(16-8*i))&255)));
                }
                if (worst>24) throw new IOException($"{label} frame {frames} RGB deviation {worst}");
                frames++;
            }
            await decoder.WaitForExitAsync(token);
            var metadata=await log;
            Check(decoder.ExitCode==0 && frames>=6 && metadata.Contains("Video: h264") &&
                metadata.Contains($"{expected.Width}x{expected.Height}") && !metadata.Contains("Audio:"),
                $"{label} live {expected}, silent MP4, all {frames} frames including first x25 samples, max RGB delta={worst}");
        }
        finally { if (!decoder.HasExited) decoder.Kill(); }
    }
}
#endif
