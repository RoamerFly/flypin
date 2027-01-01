#if CLASSIC_NATIVE && FLYPIN_DIAGNOSTICS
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
    internal async Task CheckEncoderExitWin(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        if (app.MainWindow!=this || IsVisible || registered.Count!=0 || canReactivate || tray!=null ||
            source!=null || TestRecordDialog || capturing || editingVideo ||
            Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any() ||
            Environment.GetEnvironmentVariable("FLYPIN_TEST_SYNC_WINDOW")!=null ||
            !File.Exists(Path.Combine(AppContext.BaseDirectory,"pattern-test-only")) ||
            !RecordingToolbar.Available || RecordingToolbar.EndPatternEncoder!=null ||
            RecordingToolbar.RefusePatternResume!=null || RecordingToolbar.DropPatternInput!=null)
            throw new IOException("Isolated Windows diagnostics pattern worker required");
        string[] all=["resume","edit","quick","ambiguous","cancel","preserve","anchor-resume","anchor-edit"];
        var cases=Environment.GetEnvironmentVariable("FLYPIN_ENCODER_EXIT_WIN")?.Split(',') ?? all;
        if (cases.Except(all).Any() || cases.Distinct().Count()!=cases.Length)
            throw new ArgumentException("Unexpected encoder exit route");
        foreach (string route in cases)
        {
            using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var token=limit.Token;
            bool quick=route is "quick" or "cancel" or "preserve",preseal=route is "edit" or "ambiguous" or "anchor-edit";
            string tag="F09-15 encoder exit "+route;
            string target=Directory.CreateDirectory(Path.Combine(Root,"encoder-"+route)).FullName;
            string movie=Path.Combine(target,"recovered.mp4");
            Folder.Text=target;
            using var frame=new SKBitmap(1280,720);
            frame.Erase(SKColors.Teal);
            var running=UseSelection(frame,new PixelRect(0,0,1280,720),new PixelRect(40,40,320,160),
                null,true,null,windowsPattern:true);
            var options=await ChooseRecordingFixture(app,running,3,0,0,token);
            if (options.Source!=3 || options.Camera!=null || options.Clicks || options.SupportsCommands ||
                Environment.GetEnvironmentVariable("FLYPIN_TEST_SYNC_WINDOW")!=null)
                throw new IOException("Unexpected capture input");
            options.ChooseQuickPath=()=>Task.FromResult<string?>(movie);
            options.GetVisualDescendants().OfType<CheckBox>().Single(b=>b.Name=="quick").IsChecked=quick;

            static void Press(Button button)
            {
                if (!button.IsEffectivelyEnabled || !button.IsEffectivelyVisible)
                    throw new IOException("Inactive command "+button.Content);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            Window? Bar()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title==(quick?"FlyPin · 快速 MP4":"FlyPin · 录屏"));
            Button? Find(string caption)=>Bar()?.GetVisualDescendants().OfType<Button>().SingleOrDefault(b=>
                b.IsEffectivelyVisible && b.IsEffectivelyEnabled && b.Content as string==caption);
            string? Status()=>Bar()?.GetVisualDescendants().OfType<TextBlock>().Single(t=>t.Name=="recordingStatus").Text;
            VideoExportDialog? Editor()=>app.Windows.OfType<VideoExportDialog>().SingleOrDefault(w=>w.IsVisible);
            Window? Notice()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="快速 MP4");
            bool Live()=>Status()?.StartsWith("录制中")==true && RecordingToolbar.EndPatternEncoder!=null &&
                Find(quick?"停止并保存":"停止并剪辑")!=null;
            async Task Wait(Func<bool> ready,string reason)
            {
                for (int i=0;i<225 && !ready() && !running.IsCompleted;i++) await Task.Delay(32,token);
                if (running.IsCompleted) await running;
                if (!ready()) throw new IOException($"{tag} {reason} / {Message.Text} / {Status()} / "+
                    string.Join(",",app.Windows.Where(w=>w.IsVisible).Select(w=>w.Title)));
            }

            Press(options.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="start"));
            await Wait(Live,"pattern start");
            var bar=Bar()!;
            string location=quick ? target : Path.Combine(Root,"env","temp");
            string session=Directory.GetDirectories(location,".FlyPin-*").Single();
            string[] Clips()=>Directory.GetFiles(session,"clip-*.mkv").Order(StringComparer.Ordinal).ToArray();
            static int Count(string clip)=>int.Parse(Path.GetFileNameWithoutExtension(clip).Split('-')[2]);
            byte[]? prior=null;
            if (preseal)
            {
                // Stage one real sealed segment before interrupting the second.
                await Task.Delay(1100,token);
                Press(Find("暂停")!);
                await Wait(()=>Status()?.StartsWith("已暂停")==true && Find("继续")!=null,"seal preceding clip");
                prior=await File.ReadAllBytesAsync(Clips().Single(),token);
                Press(Find("继续")!);
                await Wait(Live,"start second clip");
            }
            await Task.Delay(1450,token);
            string part=Directory.GetFiles(session,"*.part.mkv").Single();
            string prefix=preseal?"pending-000001-":"pending-000000-";
            Check(Path.GetFileName(part).StartsWith(prefix,StringComparison.Ordinal) && !File.Exists(movie),
                tag+" pending slot "+prefix+" before encoder EOF");
            if (route=="ambiguous")
            {
                // A second pending input must not be consumed or cleaned up.
                // Use a copy of our own first clip in this fresh private directory.
                string second=Path.Combine(session,prefix+Guid.NewGuid().ToString("N")+".part.mkv");
                await File.WriteAllBytesAsync(second,prior!,token);
                await RecordingToolbar.EndPatternEncoder!(false).WaitAsync(token);
                try { await running.WaitAsync(token); throw new InvalidOperationException("Ambiguous recovery accepted"); }
                catch (IOException e) when (e.Message.Contains("无法唯一确认") && e.Message.Contains("恢复录屏"))
                {
                    Check(Bar()==null && !File.Exists(movie) && new FileInfo(part).Length>0 &&
                        File.ReadAllBytes(second).SequenceEqual(prior!) && File.ReadAllBytes(Clips().Single()).SequenceEqual(prior!) &&
                        File.Exists(Path.Combine(session,"size.txt")) && File.Exists(Path.Combine(session,"format.txt")) &&
                        Directory.GetFiles(session,"*.part.mkv").Length==2,
                        tag+" refused duplicate slot, no delivery and both pending inputs and prior clip preserved");
                }
                continue;
            }
            // Only the pattern worker can finish its own synthetic encoder.
            // Do not send Pause/Stop or select a process by name or PID.
            bool discardAtExit=route is "cancel" or "preserve";
            await RecordingToolbar.EndPatternEncoder!(discardAtExit).WaitAsync(token);
            string? unrelated=null;
            byte[]? fragment=null;
            if (discardAtExit)
            {
                Window? Confirmation()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="退出录屏");
                await Wait(()=>Confirmation()!=null,"discard at encoder exit");
                Check(!File.Exists(movie) && File.Exists(part) && !Status()!.Contains("重连") && Clips().Length==1,
                    tag+" discard prompt retains repaired take without an unavailable resume action");
                if (route=="preserve")
                {
                    unrelated=Path.Combine(session,"pending-000001-"+Guid.NewGuid().ToString("N")+".part.mkv");
                    fragment=await File.ReadAllBytesAsync(part,token);
                    await File.WriteAllBytesAsync(unrelated,fragment,token);
                }
                Press(Confirmation()!.GetVisualDescendants().OfType<Button>().Single(b=>Equals(b.Content,"否") && b.IsCancel));
            }
            int first=0,total=0;
            if (quick)
            {
                await Wait(()=>Notice()!=null,"automatic MP4 recovery");
                var notice=Notice()!;
                Check(notice.GetVisualDescendants().OfType<TextBlock>().Any(t=>
                        t.Text=="录制设备或编码器中断。已保存仍可读取的画面和声音。") &&
                    Editor()==null && File.Exists(movie) && new FileInfo(movie).Length>1024,
                    tag+" MP4 saved before notification without user stop or editor");
                byte[] saved=await File.ReadAllBytesAsync(movie,token);
                Press(notice.GetVisualDescendants().OfType<Button>().Single(b=>Equals(b.Content,"确定")));
                await running.WaitAsync(token);
                Check(Notice()==null && saved.SequenceEqual(File.ReadAllBytes(movie)),
                    tag+" notification dismissed without a second write");
            }
            else
            {
                const string notice="编码器中断 · 重连后点继续，也可停止并剪辑";
                await Wait(()=>Status()==notice && Find("继续")!=null && Find("停止并剪辑")!=null,"recovered pause");
                byte[] original=await File.ReadAllBytesAsync(part,token);
                var paused=Clips();
                var rebuilt=paused.Last();
                byte[] protectedClip=await File.ReadAllBytesAsync(rebuilt,token);
                bool Preserved()=>File.ReadAllBytes(part).SequenceEqual(original) &&
                    File.ReadAllBytes(rebuilt).SequenceEqual(protectedClip) &&
                    (prior==null || File.ReadAllBytes(paused[0]).SequenceEqual(prior));
                await Task.Delay(250,token);
                Check(Bar()==bar && Status()==notice && Find("暂停")==null && Editor()==null &&
                    paused.Length==(preseal?2:1) && Count(rebuilt)>=6 && original.Length>0 &&
                    protectedClip.Length>0 && Preserved() && !File.Exists(movie),
                    $"{tag} paused in place, {Count(rebuilt)} recovered frames, original {original.Length} bytes retained");
                if (route is "anchor-resume" or "anchor-edit")
                {
                    // A changed crop after recovery must not start the next
                    // encoder or destroy the only route back to the editor.
                    int rejected=0;
                    RecordingToolbar.PatternLayoutRace=stage=>{
                        if (stage!="resume-anchor") return;
                        rejected++;
                        var display=new PixelRect(0,0,1280,720);
                        var crop=new PixelRect(40,40,320,160);
                        var moved=new PixelRect(41,40,320,160);
                        var anchor=new ReviewAnchor(display,display.Size,crop,ReviewAnchor.CurrentBackend);
                        ResolveRecordingRegion(anchor,[display],display,display.Size,crop,moved,null);
                    };
                    Press(Find("继续")!);
                    await Wait(()=>Status()=="原窗口已变化 · 恢复后点继续，或停止并剪辑" &&
                        Find("继续")!=null && Find("停止并剪辑")!=null,"anchor refused");
                    RecordingToolbar.PatternLayoutRace=null;
                    await Task.Delay(270,token);
                    Check(rejected==1 && Bar()==bar && Editor()==null && Find("暂停")==null && Preserved() &&
                        Directory.GetFiles(session,"*.part.mkv").SequenceEqual([part]) &&
                        Clips().SequenceEqual(paused) && !File.Exists(movie),
                        tag+" changed bound crop refused, same controls, no new capture or writes");
                }
                if (!preseal)
                {
                    Press(Find("继续")!);
                    await Wait(Live,"resume same session");
                    if (route=="anchor-resume")
                    {
                        var messages=bar.GetVisualDescendants().OfType<TextBlock>().Select(t=>t.Text).ToArray();
                        Check(messages.Contains("按 Esc 返回操作桌面") && !messages.Any(s=>s?.Contains("重新框选")==true),
                            tag+" controller restored the normal hint after a confirmed restart");
                    }
                    await Task.Delay(1200,token);
                    Check(Bar()==bar && Find("暂停")!=null && Find("关闭麦克风")!=null && Preserved() &&
                        Directory.GetFiles(session,"pending-000001-*.part.mkv").Length==1,
                        tag+" next segment records without replacing the original or replaying the recovered slot");
                }
                Press(Find("停止并剪辑")!);
                await Wait(()=>Editor()!=null,"stop to edit");
                var editor=Editor()!;
                await editor.ClipReady(token);
                var clips=Clips();
                first=Count(clips[0]);
                total=clips.Sum(Count);
                Check(clips.Length==2 && first>=6 && total-first>=6 && Preserved() &&
                    Directory.GetFiles(session,"*.part.mkv").SequenceEqual([part]) && !File.Exists(movie),
                    $"{tag} editor contains {first}+{total-first} frames exactly once, pending and sealed inputs unchanged");
                await editor.Export(movie).WaitAsync(token);
                await running.WaitAsync(token);
                if (editor.LastExport!=movie) throw new IOException("Wrong recovered output");
            }
            Check(lastRecording==movie && File.Exists(movie) && Bar()==null && Editor()==null &&
                RecordingToolbar.EndPatternEncoder==null && RecordingToolbar.DropPatternInput==null &&
                (unrelated!=null
                    ? File.ReadAllBytes(unrelated).SequenceEqual(fragment!) && File.ReadAllBytes(part).SequenceEqual(fragment!) &&
                        Clips().Length==1 && new[]{"size.txt","format.txt","session.lock"}.All(f=>File.Exists(Path.Combine(session,f)))
                    : !File.Exists(part) && !Directory.Exists(session) &&
                        !Directory.EnumerateFiles(location,"*.part.mkv",SearchOption.AllDirectories).Any()),
                tag+(unrelated!=null ? " retained both pending fragments, sealed clip, metadata and lock" :
                    " completed with no orphan session or .part.mkv"));
            await CheckLossMedia(movie,tag,first,total,token);
            await CheckRecoveredPatternFrame(movie,tag,token);
        }
    }

    private static async Task CheckRecoveredPatternFrame(string movie,string tag,CancellationToken token)
    {
        string sample=movie+".png";
        var info=new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"env","bin","ffmpeg.exe"))
        {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,
            ArgumentList={"-nostdin","-n","-v","error","-protocol_whitelist","file","-i",movie,
                "-map","0:v:0","-an","-frames:v","1","-c:v","png","-update","1",sample}
        };
        info.Environment.Remove("FFREPORT");
        if (!await FlyPin.Core.VideoExport.Encode(info,token)) throw new IOException("No synthetic frame in "+tag);
        using var image=SKBitmap.Decode(sample) ?? throw new IOException("Unreadable pattern frame");
        var pixel=image.GetPixel(image.Width/2,image.Height/2);
        Check(image.Width==320 && image.Height==160 && pixel.Red<20 && pixel.Green is >=108 and <=148 && pixel.Blue<20,
            $"{tag} decoded 320x160 green pattern {pixel}");
    }
}
#endif
