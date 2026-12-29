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
    // V5 already covers recovery entry points and direct Cleanup. Exercise
    // the normal stopped-session path here, including its real editor,
    // preview teardown, output handoff and the final cleanup decision.
    internal async Task CheckRecordCleanup(IClassicDesktopStyleApplicationLifetime app)
    {
        if (app.MainWindow!=this || !workbench || editingVideo || capturing || IsVisible || canReactivate ||
            registered.Count!=0 || tray!=null || source!=null || RecordingDestination.TestClipPicker!=null ||
            Portable.Data!=Path.Combine(Root,"env","data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("An isolated recording profile is required");
        string[] all=["save","discard","recover"];
        var routes=Environment.GetEnvironmentVariable("FLYPIN_RECORD_CLEANUP")?.Split(',') ?? all;
        if (routes.Except(all).Any() || routes.Distinct().Count()!=routes.Length)
            throw new ArgumentException("Unknown recording cleanup route");
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token=limit.Token;
        var temp=Path.Combine(Root,"env","temp");
        if (Portable.Workspace("temp")!=temp || Directory.EnumerateFileSystemEntries(temp).Any())
            throw new IOException("A fresh fixture workspace is required");
        string ffmpeg=Path.Combine(AppContext.BaseDirectory,"env","bin",OperatingSystem.IsWindows()?"ffmpeg.exe":"ffmpeg");
        if (!File.Exists(ffmpeg)) throw new IOException("Packaged FFmpeg is required");
        async Task Media(params string[] args)
        {
            var info=new ProcessStartInfo(ffmpeg) { UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,
                ArgumentList={"-nostdin","-n","-v","error","-protocol_whitelist","file"} };
            info.Environment.Remove("FFREPORT");
            foreach (var arg in args) info.ArgumentList.Add(arg);
            if (!await FlyPin.Core.VideoExport.Encode(info,token)) throw new IOException("Cannot process "+args[^1]);
        }
        const int width=320,height=180,frames=12;
        var size=new PixelSize(width,height);
        string gray=Path.Combine(Root,"cleanup.gray"),fixture=Path.Combine(Root,"cleanup.mkv");
        var pixels=new byte[width*height*frames];
        for (int f=0;f<frames;f++) Array.Fill(pixels,(byte)(24+f*12),f*width*height,width*height);
        await File.WriteAllBytesAsync(gray,pixels,token);
        await Media("-f","rawvideo","-pixel_format","gray","-video_size","320x180","-framerate","12","-i",gray,
            "-an","-c:v","ffv1","-pix_fmt","yuv420p",fixture);
        static byte[] Layer(bool marked)
        {
            using var image=new SKBitmap(width,height,SKColorType.Rgba8888,SKAlphaType.Premul);
            image.Erase(SKColors.Transparent);
            if (marked)
            {
                using var canvas=new SKCanvas(image);
                using var brush=new SKPaint { Color=SKColors.White };
                canvas.DrawRect(100,60,120,60,brush);
            }
            using var png=image.Encode(SKEncodedImageFormat.Png,100);
            return png.ToArray();
        }
        static void Press(Window window,string label)
        {
            var button=window.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string==label &&
                b.IsEffectivelyVisible && b.IsEffectivelyEnabled);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        Show();
        try
        {
            foreach (string route in routes)
            {
                bool discard=route=="discard",lost=route=="recover";
                var output=Directory.CreateDirectory(Path.Combine(Root,"导出 "+route)).FullName;
                var movie=Path.Combine(output,"本次录屏.mp4");
                var session=RecordingRecovery.SessionForOutput(null);
                if (Path.GetDirectoryName(session)!=temp || Path.Exists(session)) throw new IOException("Unexpected draft path");
                Directory.CreateDirectory(session);
                string At(string file)=>Path.Combine(session,file);
                File.Copy(fixture,At("clip-000000-0000000012.mkv"));
                File.WriteAllText(At("size.txt"),"320x180");
                File.WriteAllText(At("format.txt"),"ffv1-12-silent");
                using var lease=new FileStream(At("session.lock"),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
                var track=new RecordingCueTrack(session,size,()=>Layer(false));
                track.Attach();
                track.Publish(6,Layer(true));
                var original=Directory.GetFiles(session).Where(file=>Path.GetFileName(file)!="session.lock")
                    .ToDictionary(file=>file,File.ReadAllBytes);
                bool Preserved()=>File.Exists(At("session.lock")) && original.Count==5 &&
                    original.All(entry=>File.Exists(entry.Key) && File.ReadAllBytes(entry.Key).SequenceEqual(entry.Value));
                var draft=new RecordingDraft(session,size,frames,false,track.HasInk,output);
                int releases=0,picks=0;
                // Simulate only the paused worker's exclusive lease. A drive
                // going away is modelled by moving this fixture's new MP4
                // out of the selected path, never by removing a real file.
                Task Quit()
                {
                    ++releases;
                    Check(!editingVideo && Preserved() && (discard ? !File.Exists(movie) : new FileInfo(movie) is { Exists:true,Length:>0 }),
                        $"F09-18 {route} preview closed and source retained through worker shutdown");
                    lease.Dispose();
                    if (lost) File.Move(movie,Path.Combine(Root,"detached-output.mp4"));
                    return Task.CompletedTask;
                }
                RecordingDestination.TestClipPicker=(owner,_,folder,_)=>
                {
                    if (discard || owner is not VideoExportDialog || folder!=output)
                        throw new IOException("Unexpected save location");
                    ++picks;
                    return (movie,0);
                };
                var finishing=draft.FinishEditing(this,track,Quit);
                VideoExportDialog? Editor()=>app.Windows.OfType<VideoExportDialog>().SingleOrDefault(w=>w.IsVisible);
                while (Editor()==null && !finishing.IsCompleted) await Task.Delay(15,token);
                if (finishing.IsCompleted) { await finishing; throw new IOException("Editor unexpectedly skipped"); }
                var editor=Editor() ?? throw new IOException("Missing stopped-session editor");
                try
                {
                    await editor.ClipReady(token);
                    if (discard)
                    {
                        Press(editor,"放弃录制");
                        Window? Prompt()=>editor.OwnedWindows.SingleOrDefault(w=>w.IsVisible);
                        await InkUndoCase.Until(()=>Prompt()!=null,"missing discard confirmation",token);
                        Check(releases==0 && Preserved(),"F09-18 no cleanup before the user confirms discard");
                        Press(Prompt()!,"放弃录制");
                    }
                    else Press(editor,"导出文件…");
                    string? result=null;
                    try { result=await finishing.WaitAsync(token); }
                    catch (IOException e) when (lost && e.Message=="导出文件不可用，原始片段已保留。") { }
                    Check(releases==1 && picks==(discard?0:1) && !editor.IsVisible && editor.Discarded==discard &&
                        result==(discard || lost ? null : movie),$"F09-18 {route} closed once with expected result");
                }
                finally { editor.CloseClipFixture(); RecordingDestination.TestClipPicker=null; }
                if (lost)
                {
                    var entry=RecordingRecovery.FindAvailable(output).Single(item=>item.Path==session);
                    Check(entry.Destination==output && entry.Complete==1 && entry.Pending==0 && Preserved() &&
                        Directory.GetFiles(session).Length==original.Count+1 && !File.Exists(movie),
                        "F09-18 missing output retains clip, lock, profile and both ink layers for recovery without encoding again");
                    continue;
                }
                Check(!Directory.Exists(session) && Directory.EnumerateFileSystemEntries(output).Count()==(discard?0:1),
                    $"F09-18 {route} temp session, lock, source, ink and intermediate manifests removed");
                if (discard) continue;
                var decoded=Path.Combine(Root,"cleanup-output.gray");
                await Media("-i",movie,"-an","-fps_mode","passthrough","-pix_fmt","gray","-f","rawvideo",decoded);
                var bytes=await File.ReadAllBytesAsync(decoded,token);
                int centre=height/2*width+width/2;
                Check(bytes.Length==pixels.Length && bytes[5*width*height+centre]<130 &&
                    bytes[6*width*height+centre]>220,"F09-18 exported MP4 still decodes after cleanup, ink begins at frame 6");
            }
        }
        finally { RecordingDestination.TestClipPicker=null; Hide(); }
    }
}
#endif
