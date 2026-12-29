#if CLASSIC_NATIVE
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
    private const string RecordProbeRoot="FLYPIN_RECORD_ORIGIN_X11_ROOT";

    // NativeSnap starts a new copy of the current executable. The check
    // executable has a different entry point from the regular desktop app.
    internal static int RunRecordOriginX11Probe()
    {
        if (Environment.GetEnvironmentVariable(RecordProbeRoot) is not { Length:>0 } directory ||
            !Directory.Exists(directory) || !Console.IsOutputRedirected) return 2;
        ClassicDesktopCheck.Root=directory;
        RequirePinXvfb();
        return DesktopCapture.RunSnapWorker();
    }

    // Another process owns the X client. Keep its original interior blue
    // while FlyPin reads the document and takes the pre-options preview.
    // Only after the dialog opens can the live four-color image exist.
    private const string RecordOriginWindow="""
        import os, subprocess, sys, tkinter as tk
        root=tk.Tk()
        root.overrideredirect(True)
        root.geometry("384x224+72+76")
        canvas=tk.Canvas(root,bg="#184460",bd=0,highlightthickness=0)
        canvas.pack(fill="both",expand=True)
        canvas.create_rectangle(32,32,352,192,fill="#2266bb",outline="")
        root.update()
        xid=str(root.winfo_id())
        subprocess.run(["/usr/bin/xprop","-id",xid,"-f","_NET_WM_PID","32c",
                        "-set","_NET_WM_PID",str(os.getpid())],check=True,stdout=subprocess.DEVNULL)
        print(xid)
        def change(stream,mask):
            command=stream.readline().strip()
            if command=="move":
                # Tk uses a second, outer XID around its own content window.
                # Only move this process's verified 384x224 top-level wrapper.
                import re
                tree=subprocess.check_output(["/usr/bin/xwininfo","-id",xid,"-tree"],text=True)
                desktop=int(re.search(r"Root window id: (0x[0-9a-fA-F]+)",tree).group(1),16)
                parent=int(re.search(r"Parent window id: (0x[0-9a-fA-F]+)",tree).group(1),16)
                outer=xid if parent==desktop else str(parent)
                assert int(outer)!=desktop
                def geometry():
                    info=subprocess.check_output(["/usr/bin/xdotool","getwindowgeometry","--shell",outer],text=True)
                    return dict(line.split("=",1) for line in info.splitlines() if "=" in line)
                g=geometry()
                assert [g[k] for k in ("X","Y","WIDTH","HEIGHT")]==["72","76","384","224"],g
                subprocess.run(["/usr/bin/xdotool","windowmove",outer,"1060","106"],check=True,timeout=3)
                for x,y,r,b,c in [(32,32,140,92,"#ed4435"),(140,32,352,92,"#27c668"),
                                  (32,92,140,192,"#2766de"),(140,92,352,192,"#f5c628")]:
                    canvas.create_rectangle(x,y,r,b,fill=c,outline="")
                root.lift()
            elif command in ("new-region","managed-region"):
                panel=tk.Toplevel(root)
                # Bare X clients above the window manager are suitable for
                # pixel fixtures only. Test input over a regular application.
                panel.overrideredirect(command=="new-region")
                panel.title("FlyPin X11 region input sample")
                panel.geometry("384x224+1060+106")
                drawing=tk.Canvas(panel,bg="#184460",bd=0,highlightthickness=0)
                drawing.pack(fill="both",expand=True)
                for x,y,r,b,c in [(32,32,140,92,"#ed4435"),(140,32,352,92,"#27c668"),
                                  (32,92,140,192,"#2766de"),(140,92,352,192,"#f5c628")]:
                    drawing.create_rectangle(x,y,r,b,fill=c,outline="")
                panel.lift()
            elif command=="fresh":
                root.withdraw()
            elif command=="covered":
                cover=tk.Toplevel(root,bg="#da33c4")
                cover.overrideredirect(True)
                cover.geometry("82x58+180+140")
                cover.lift()
            else:
                root.destroy()
                return
            # X11 configures and repaints the moved window asynchronously.
            # Respond only after Tk has serviced the configure and expose events.
            def acknowledge():
                root.update_idletasks()
                root.winfo_pointerxy()
                if command=="move" and (root.winfo_rootx(),root.winfo_rooty(),root.winfo_width(),root.winfo_height())!=(1060,106,384,224):
                    print("unexpected geometry "+root.winfo_geometry()+" "+str(geometry()))
                else:
                    print(command)
            root.after(80,acknowledge)
        root.tk.createfilehandler(sys.stdin,tk.READABLE,change)
        root.mainloop()
        """;

    internal async Task CheckRecordOriginX11(IClassicDesktopStyleApplicationLifetime app)
    {
        RequirePinXvfb();
        if (app.MainWindow!=this || IsVisible || !workbench || source!=null || canReactivate || tray!=null ||
            registered.Count!=0 || testCaptureSource!=null || testMediaSelection!=null || TestRecordDialog ||
            RecordingHost.Fixture || DesktopCapture.UsesPortal || !RecordingToolbar.Available ||
            Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any() ||
            Environment.GetEnvironmentVariable(RecordProbeRoot)!=null)
            throw new IOException("A clean isolated X11 workbench and packaged recorder are required");
        string[] all=["move","closed","covered","fresh","native"];
        var routes=Environment.GetEnvironmentVariable("FLYPIN_RECORD_ORIGIN_X11")?.Split(',') ?? all;
        if (routes.Except(all).Any() || routes.Distinct().Count()!=routes.Length)
            throw new ArgumentException("Unexpected X11 recording route");
        var area=DesktopCapture.Displays(Screens,false).Areas.Single();
        if (area!=new PixelRect(0,0,1600,1000)) throw new IOException("Unexpected Xvfb screen "+area);
        var crop=new PixelRect(104,108,320,160);
        var shifted=new PixelRect(1092,138,320,160);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(31));
        var token=timeout.Token;
        RecordingOptions? Options()=>app.Windows.OfType<RecordingOptions>().SingleOrDefault(w=>w.IsVisible);
        Window? Bar()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="FlyPin · 快速 MP4");
        Button? Stop()=>Bar()?.GetVisualDescendants().OfType<Button>().SingleOrDefault(
            b=>b.Content as string=="停止并保存" && b.IsEffectivelyEnabled);
        async Task Until(Func<bool> ready,string step)
        {
            while (!ready())
            {
                if (token.IsCancellationRequested) throw new IOException(step+": "+Message.Text);
                await Task.Delay(35);
            }
        }
        Environment.SetEnvironmentVariable(RecordProbeRoot,Root);
        try
        {
            foreach (var route in routes)
            {
                string label="F09-04 X11 "+route;
                string output=Directory.CreateDirectory(Path.Combine(Root,route)).FullName;
                string movie=Path.Combine(output,"origin.mp4");
                Folder.Text=output;
                using var client=Process.Start(new ProcessStartInfo("/usr/bin/python3") {
                    UseShellExecute=false,RedirectStandardInput=true,RedirectStandardOutput=true,
                    ArgumentList={"-I","-u","-c",RecordOriginWindow}
                }) ?? throw new IOException("Missing X11 fixture");
                try
                {
                    if (!long.TryParse(await client.StandardOutput.ReadLineAsync(token),out var xid))
                        throw new IOException(label+" client did not map");
                    var scene=await SnapTargets.Read(area,area.Size,token,true);
                    var target=scene.LiveTarget(new(126,128),crop) ?? throw new IOException(
                        $"{label} XID {xid} pid {client.Id} not found at {crop} (visualOnly={scene.VisualOnly})");
                    var anchor=new ReviewAnchor(area,area.Size,crop,ReviewAnchor.CurrentBackend) { ActiveWindow=target };
                    var initial=await DesktopCapture.Grab(crop,true,token) ?? throw new IOException(label+" original");
                    SetSource(initial,anchor:anchor);
                    Report(""); // Do not inherit the previous branch's refusal message.
                    Show();
                    await pendingPreview.WaitAsync(token);
                    if (route is "fresh" or "native")
                    {
                        string sample=route=="native"?"managed-region":"new-region";
                        await client.StandardInput.WriteLineAsync(sample);
                        if (await client.StandardOutput.ReadLineAsync(token)!=sample)
                            throw new IOException("Missing second window");
                        InvokeShortcut(0);
                        Window? Picker()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="选择截图区域");
                        await Until(()=>Picker()?.ClientSize.Width>300,label+" ordinary picker");
                        var host=Picker()!;
                        await Task.Delay(180,token);
                        var picker=host.GetVisualDescendants().OfType<RegionPicker>().Single();
                        if (route=="native")
                        {
                            async Task Send(params string[] args)
                            {
                                RequirePinXvfb();
                                var psi=new ProcessStartInfo("/usr/bin/xdotool") { UseShellExecute=false };
                                foreach (string arg in args) psi.ArgumentList.Add(arg);
                                using var tool=Process.Start(psi) ?? throw new IOException("Missing XTEST");
                                await tool.WaitForExitAsync(token);
                                if (tool.ExitCode!=0) throw new IOException("XTEST failed");
                            }
                            async Task Observe(Func<bool> ready,string stage)
                            {
                                for (int poll=0;poll<100 && !ready();poll++) await Task.Delay(30,token);
                                var visible=string.Join(",",app.Windows.Where(w=>w.IsVisible).Select(w=>w.Title));
                                Check(ready(),$"F09-04 XTEST {stage} active={host.IsActive} {host.Position} {host.ClientSize} "+
                                    $"{picker.RecordInputState()} windows={visible} message={Message.Text}");
                            }
                            await Observe(()=>host.IsActive && picker.Bounds.Width>0,"picker");
                            await Send("mousemove","1092","138","sleep","0.12");
                            using var position=Process.Start(new ProcessStartInfo("/usr/bin/xdotool") {
                                RedirectStandardOutput=true, UseShellExecute=false,
                                ArgumentList={"getmouselocation","--shell"}
                            }) ?? throw new IOException("No pointer target");
                            string targetInfo=await position.StandardOutput.ReadToEndAsync(token);
                            await position.WaitForExitAsync(token);
                            int down=0,up=0;
                            picker.AddHandler(Avalonia.Input.InputElement.PointerPressedEvent,(_,_)=>++down,RoutingStrategies.Tunnel,true);
                            picker.AddHandler(Avalonia.Input.InputElement.PointerReleasedEvent,(_,_)=>++up,RoutingStrategies.Tunnel,true);
                            await Send("mousedown","1","sleep","0.12",
                                "mousemove","1412","298","sleep","0.12","mouseup","1");
                            await Task.Delay(180,token);
                            Check(down==1 && up==1,$"F09-04 pointer down={down} up={up} selector={host.TryGetPlatformHandle()?.Handle} "+
                                targetInfo.ReplaceLineEndings(" ")+" "+picker.RecordInputState());
                            await Observe(()=>picker.RecordInputBox(shifted),"toolbar");
                            await Send("key","g");
                            await Observe(()=>Options()?.ClientSize.Width>300,"G");
                            var cancel=Options()!.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="cancel");
                            cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            await Observe(()=>Options()==null && !capturing && IsVisible,"cancel");
                            Check(source==initial && CurrentReviewAnchor()==anchor && !Directory.EnumerateFileSystemEntries(output).Any(),
                                "F09-04 G delivered after native drag, cancellation left original binding and folder unchanged");
                            continue;
                        }
                        picker.CompleteQuestionSelection(host,"plain-record-key",shifted);
                        Check(CurrentReviewAnchor()==anchor,
                            "F09-04 fresh rectangle at 1092,138 with old workbench document still bound");
                    }
                    else
                    {
                        var button=workbenchCommands["长截图 / 录屏…"];
                        await Until(()=>button.IsEffectivelyVisible && button.Bounds.Width>0,label+" workbench");
                        button.BringIntoView();
                        var menu=BuildMediaMenu();
                        var record=menu.Items.OfType<MenuItem>().Single(m=>m.Header as string=="录制 MP4 / GIF / WebP");
                        menu.Open(button);
                        try
                        {
                            await Until(()=>record.IsEffectivelyVisible && record.Bounds.Width>0,label+" command");
                            Check(record.IsEffectivelyEnabled && CurrentReviewAnchor()==anchor &&
                                target.Window.Handle==(nint)xid && target.Window.Process==client.Id &&
                                initial.GetPixel(20,20)==new SKColor(0x22,0x66,0xbb),
                                $"{label} actual workbench crop {crop} bound to XID {xid} pid {client.Id}");
                            record.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                        }
                        finally { if (menu.IsOpen) menu.Close(); }
                    }
                    if (route=="fresh")
                    {
                        await Task.Delay(500,token);
                        File.AppendAllText(Path.Combine(Root,"steps.txt"),
                            "visible windows="+string.Join(",",app.Windows.Where(w=>w.IsVisible).Select(w=>w.Title))+
                            " capturing="+capturing+" message="+Message.Text+Environment.NewLine);
                    }
                    await Until(()=>Options()?.ClientSize.Width>300 || !capturing,label+" options");
                    var dialog=Options() ?? throw new IOException(label+" missing options: "+Message.Text);
                    dialog.UpdateLayout();
                    T Field<T>(string name) where T:Control =>
                        dialog.GetVisualDescendants().OfType<T>().Single(c=>c.Name==name);
                    Field<CheckBox>("inputCues").IsChecked=false;
                    Field<CheckBox>("quick").IsChecked=true;
                    dialog.ChooseQuickPath=()=>Task.FromResult<string?>(movie);
                    using var before=await DesktopCapture.Grab(crop,true,token) ?? throw new IOException(label+" preview");
                    Check(!IsVisible && before.GetPixel(20,20)==initial.GetPixel(20,20) &&
                        dialog.Source==0 && dialog.Camera==null && !dialog.Clicks &&
                        Field<Button>("start").IsEffectivelyEnabled && !Directory.EnumerateFileSystemEntries(output).Any(),
                        label+" original visible before confirmation, no audio, camera or prior session");
                    await client.StandardInput.WriteLineAsync(route);
                    if (route=="closed")
                    {
                        await client.WaitForExitAsync(token);
                        Check(client.ExitCode==0,label+" native owner exited during options");
                    }
                    else
                    {
                        var acknowledgement=await client.StandardOutput.ReadLineAsync(token);
                        if (acknowledgement!=route) throw new IOException(label+" fixture lost: "+acknowledgement);
                        for (int poll=0;;poll++)
                        {
                            using var live=await DesktopCapture.Grab(route is "move" or "fresh"?shifted:crop,true,token)
                                ?? throw new IOException(label+" fixture unreadable");
                            var pixel=live.GetPixel(20,20);
                            bool settled=route is "move" or "fresh" ? pixel==new SKColor(0xed,0x44,0x35) :
                                live.GetPixel(94,48)==new SKColor(0xda,0x33,0xc4) &&
                                pixel==new SKColor(0x22,0x66,0xbb);
                            if (settled || poll==30)
                            {
                                Check(settled,
                                    $"{label} changed pixels {pixel} under options {dialog.Position} + {dialog.ClientSize}, wait {poll}");
                                break;
                            }
                            await Task.Delay(40,token);
                        }
                    }
                    if (route=="fresh")
                    {
                        using var old=await DesktopCapture.Grab(crop,true,token);
                        Check(old!=null && old.GetPixel(20,20)!=initial.GetPixel(20,20),
                            "F09-04 old source disappeared before confirming the new selection");
                    }
                    int sessions=0;
                    using var watch=new FileSystemWatcher(output,".FlyPin-*") { NotifyFilter=NotifyFilters.DirectoryName };
                    watch.Created+=(_,_)=>Interlocked.Increment(ref sessions);
                    watch.EnableRaisingEvents=true;
                    Field<Button>("start").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await Until(()=>!capturing || Stop()!=null,label+" start");
                    if (Stop() is { } stop)
                    {
                        await Task.Delay(1200,token);
                        stop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                    await Until(()=>!capturing && IsVisible,label+" return");
                    Check(dialog.FastPath==movie && Options()==null && Bar()==null && CurrentReviewAnchor()==anchor &&
                        source==initial && initial.GetPixel(20,20)==new SKColor(0x22,0x66,0xbb),
                        label+" confirmed options, restored original workbench image and window binding");
                    if (route is "move" or "fresh")
                    {
                        Check(lastRecording==movie && File.Exists(movie) && Volatile.Read(ref sessions)==1 &&
                            !Directory.EnumerateDirectories(output).Any(),label+" one finalized movie: "+Message.Text);
                        await CheckX11FirstFrame(movie,shifted,token);
                    }
                    else
                    {
                        Check(Message.Text=="原窗口已变化、不可见或被遮挡。请恢复原窗口或重新框选录屏区域。" &&
                            lastRecording==null && Volatile.Read(ref sessions)==0 &&
                            !Directory.EnumerateFileSystemEntries(output).Any(),
                            label+" refused stale crop without creating session or movie: "+Message.Text);
                    }
                }
                finally
                {
                    if (IsVisible) Hide();
                    if (!client.HasExited) { client.Kill(); await client.WaitForExitAsync(); }
                }
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(RecordProbeRoot,null);
            pendingSelection?.Cancel();
            Options()?.Close(false);
        }
    }

    private static async Task CheckX11FirstFrame(string movie,PixelRect region,CancellationToken token)
    {
        string png=Path.Combine(Root,"origin-first.png");
        var info=new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"env","bin","ffmpeg")) {
            UseShellExecute=false,ArgumentList={"-nostdin","-loglevel","error","-i",movie,"-map","0:v:0",
                "-frames:v","1","-threads","1","-n",png}
        };
        using var decoder=Process.Start(info) ?? throw new IOException("Missing FFmpeg");
        try { await decoder.WaitForExitAsync(token); }
        finally { if (!decoder.HasExited) decoder.Kill(); }
        if (decoder.ExitCode!=0) throw new IOException("Cannot decode first recorded frame");
        using var pixels=SKBitmap.Decode(png) ?? throw new IOException("Empty first frame");
        Check(pixels.Width==region.Width && pixels.Height==region.Height,
            $"F09-04 X11 frame 0 at {region}: decoded {pixels.Width}×{pixels.Height}");
        // Independently calculate each asymmetric quadrant. Ignore the two
        // pixels around a chroma boundary, not a translated or resized crop.
        SKColor[] expected=[new(0xed,0x44,0x35),new(0x27,0xc6,0x68),new(0x27,0x66,0xde),new(0xf5,0xc6,0x28)];
        int[] tested=new int[4],matches=new int[4];
        for (int y=0;y<pixels.Height;y++)
        for (int x=0;x<pixels.Width;x++)
        {
            if (x is >=106 and <110 || y is >=58 and <62) continue;
            int i=(x>=108?1:0)+(y>=60?2:0);
            var actual=pixels.GetPixel(x,y);
            var wanted=expected[i];
            tested[i]++;
            if (Math.Abs(actual.Red-wanted.Red)<=24 && Math.Abs(actual.Green-wanted.Green)<=24 &&
                Math.Abs(actual.Blue-wanted.Blue)<=24) matches[i]++;
        }
        Check(tested.Select((n,i)=>matches[i]>=n*.99).All(ok=>ok),
            "F09-04 X11 frame 0 live moved client, matching RGB pixels "+string.Join(", ",
                tested.Select((n,i)=>matches[i]+"/"+n)));
    }
}

internal sealed partial class RegionPicker
{
    internal bool RecordInputBox(PixelRect expected) =>
        recalled==expected && Child is { IsVisible:true } && toolButtons.TryGetValue(RegionAction.Record,out var button) &&
        button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Bounds.Width>0;

    internal string RecordInputState() => $"box={recalled} focus={IsKeyboardFocusWithin} media={CanStartMedia} passive={passive}";
}
#endif
