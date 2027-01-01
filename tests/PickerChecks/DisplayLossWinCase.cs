#if CLASSIC_NATIVE && FLYPIN_DIAGNOSTICS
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
    internal async Task CheckDisplayLossWin(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        if (app.MainWindow!=this || IsVisible || registered.Count!=0 || canReactivate || tray!=null ||
            source!=null || TestRecordDialog || capturing || editingVideo ||
            Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any() ||
            Environment.GetEnvironmentVariable("FLYPIN_TEST_SYNC_WINDOW")!=null ||
            !File.Exists(Path.Combine(AppContext.BaseDirectory,"pattern-test-only")) ||
            !RecordingToolbar.Available || RecordingToolbar.PatternDisplayLost!=null ||
            RecordingToolbar.RefusePatternResume!=null || RecordingToolbar.DropPatternInput!=null)
            throw new IOException("Isolated Windows diagnostics pattern worker required");
        string[] all=["resume","edit","quick","retake","starting"];
        var cases=Environment.GetEnvironmentVariable("FLYPIN_DISPLAY_LOSS_WIN")?.Split(',') ?? all;
        if (cases.Except(all.Concat(["retake-start","zero-edit","zero-resume","zero-eof","empty-start"])).Any() || cases.Distinct().Count()!=cases.Length)
            throw new ArgumentException("Unexpected display loss route");
        foreach (string route in cases)
        {
            using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var token=limit.Token;
            bool eof=route=="zero-eof";
            bool empty=route=="empty-start";
            if (empty != (Environment.GetEnvironmentVariable("FLYPIN_TEST_EMPTY_START_WIN")=="1"))
                throw new IOException("Unexpected empty-start fixture");
            bool quick=route=="quick",resume=empty || eof || route is "resume" or "zero-resume";
            bool zero=eof || route is "zero-edit" or "zero-resume";
            if (zero != (Environment.GetEnvironmentVariable("FLYPIN_TEST_ZERO_WINDOWS_SEGMENT")=="1"))
                throw new IOException("Unexpected display loss fixture");
            string tag="F09-15 display loss "+route;
            string target=Directory.CreateDirectory(Path.Combine(Root,"display-"+route)).FullName;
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
            Button? VisibleButton(string caption)=>Bar()?.GetVisualDescendants().OfType<Button>().SingleOrDefault(b=>
                b.IsEffectivelyVisible && b.Content as string==caption);
            Button? Find(string caption)=>VisibleButton(caption) is {IsEffectivelyEnabled:true} button ? button : null;
            string? Status()=>Bar()?.GetVisualDescendants().OfType<TextBlock>().Single(t=>t.Name=="recordingStatus").Text;
            VideoExportDialog? Editor()=>app.Windows.OfType<VideoExportDialog>().SingleOrDefault(w=>w.IsVisible);
            Window? Notice()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="快速 MP4");
            bool Live()=>Status()?.StartsWith("录制中")==true && RecordingToolbar.PatternDisplayLost!=null &&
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
            await Task.Delay(1300,token);
            string initial=Directory.GetFiles(session,"pending-000000-*.part.mkv").Single();
            byte[]? prior=null;
            DateTime priorTime=default;
            Check(Clips().Length==0 && !File.Exists(movie),tag+" started a single synthetic input");
            // Tell the active test controller the topology changed. No screen
            // settings, hardware, system input or worker commands are used.
            if (route is "retake" or "starting" or "retake-start")
            {
                bool fired=false;
                RecordingToolbar.PatternLayoutRace=point=>{
                    if (point!=(route=="retake-start" ? "starting" : route) || fired) return;
                    fired=true;
                    RecordingToolbar.PatternDisplayLost!(true);
                    if (route=="starting") RecordingToolbar.PatternDisplayLost!(false);
                };
                if (route is "retake" or "retake-start")
                {
                    Press(Find("重录")!);
                    Window? Prompt()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="重新录制");
                    await Wait(()=>Prompt()!=null,"confirm retake");
                    var original=Clips().Single();
                    var old=File.ReadAllBytes(original);
                    var stamp=File.GetLastWriteTimeUtc(original);
                    Press(Prompt()!.GetVisualDescendants().OfType<Button>().Single(b=>Equals(b.Content,"是") && b.IsDefault));
                    if (route=="retake-start")
                    {
                        await Wait(()=>fired && Find("停止并剪辑")!=null && !VisibleButton("继续")!.IsEffectivelyEnabled,
                            "interrupted replacement settled");
                        Check(Directory.GetDirectories(location,".FlyPin-*").SequenceEqual([session]) &&
                            File.GetLastWriteTimeUtc(original)==stamp && File.ReadAllBytes(original).SequenceEqual(old),
                            tag+" retained original bytes and timestamp, no second session");
                    }
                }
                else
                {
                    Press(Find("暂停")!);
                    await Wait(()=>Find("继续")!=null,"preseal for transient layout change");
                    var previous=Clips().Single();
                    var before=File.ReadAllBytes(previous);
                    Press(Find("继续")!);
                    await Wait(()=>fired && Status()?.Contains("布局已恢复")==true && Find("继续")!=null &&
                        Find("停止并剪辑")!=null,"pause even after transient screen restoration");
                    Check(Clips().Length==2 && File.ReadAllBytes(previous).SequenceEqual(before) &&
                        !Directory.EnumerateFiles(session,"*.part.mkv").Any() && !File.Exists(movie),
                        tag+" latched change before start acknowledgement, previous clip unmodified, two sealed clips");
                    Press(Find("停止并剪辑")!);
                    await Wait(()=>Editor()!=null,"transient stop");
                    var edit=Editor()!;
                    await edit.ClipReady(token);
                    await edit.Export(movie).WaitAsync(token);
                    await running.WaitAsync(token);
                    Check(lastRecording==movie && new FileInfo(movie).Length>1024 && !Directory.Exists(session) &&
                        RecordingToolbar.PatternLayoutRace==null,tag+" retained take exported and released");
                    await CheckRecoveredPatternFrame(movie,tag,token);
                    continue;
                }
            }
            else
            {
                if (zero || empty)
                {
                    Press(Find("暂停")!);
                    await Wait(()=>Find("继续")!=null,"first sealed segment");
                    if (eof || empty)
                    {
                        string firstClip=Clips().Single();
                        prior=File.ReadAllBytes(firstClip);
                        priorTime=File.GetLastWriteTimeUtc(firstClip);
                    }
                    Press(Find("继续")!);
                    if (!empty)
                    {
                        await Wait(Live,"next segment start");
                        await Task.Delay(400,token);
                    }
                }
                // EOF must reach the idle controller without a UI pause or
                // layout notification. Close only the synthetic PCM producer.
                if (eof) await RecordingToolbar.EndPatternEncoder!(false).WaitAsync(token);
                else if (!empty) RecordingToolbar.PatternDisplayLost!(true);
            }
            int first=0,total=0;
            const string changed="屏幕布局已变化";
            if (quick)
            {
                await Wait(()=>Notice()!=null,"automatic save");
                var dialog=Notice()!;
                Check(dialog.GetVisualDescendants().OfType<TextBlock>().Any(t=>
                        t.IsEffectivelyVisible && t.Text?.Contains(changed)==true) &&
                    Editor()==null && File.Exists(movie) && new FileInfo(movie).Length>1024,
                    tag+" layout change automatically saved before the quick MP4 notice, no stop or edit");
                byte[] saved=await File.ReadAllBytesAsync(movie,token);
                Press(dialog.GetVisualDescendants().OfType<Button>().Single(b=>Equals(b.Content,"确定")));
                await running.WaitAsync(token);
                Check(Notice()==null && saved.SequenceEqual(File.ReadAllBytes(movie)),
                    tag+" confirmation did not alter the original output");
            }
            else
            {
                bool Held()=>Bar()==bar && Find("停止并剪辑")!=null && (empty
                    ? Status()=="续录未开始 · 可重试继续或停止并剪辑" && Find("继续")!=null && Find("重录")!=null
                    : eof
                    ? Status()?.Contains("屏幕布局已恢复")==true && Find("继续")!=null && Find("重录")!=null
                    : Status()?.Contains(changed)==true && VisibleButton("继续") is {IsEffectivelyEnabled:false} &&
                      VisibleButton("重录") is {IsEffectivelyEnabled:false});
                await Wait(Held,"automatic pause and matching recovery actions");
                var sealedClip=Clips().Single();
                first=Count(sealedClip);
                byte[] before=await File.ReadAllBytesAsync(sealedClip,token);
                if (empty)
                {
                    Check(before.SequenceEqual(prior!) && File.GetLastWriteTimeUtc(sealedClip)==priorTime &&
                        !Directory.EnumerateFiles(session,"pending-*").Any(),
                        tag+" FFmpeg frame=0 EOF before muxing, previous bytes and mtime intact, no pending file");
                    Environment.SetEnvironmentVariable("FLYPIN_TEST_EMPTY_START_WIN",null);
                }
                if (eof) Check(before.SequenceEqual(prior!) && File.GetLastWriteTimeUtc(sealedClip)==priorTime,
                    tag+" unsolicited FFmpeg EOF preserved earlier bytes and mtime without a UI pause or display event");
                var skipped=zero ? Directory.GetFiles(session,"pending-000001-*-limit0000000000.part.mkv.unconfirmed").Single() : null;
                var raw=skipped==null ? null : File.ReadAllBytes(skipped);
                bool NoticeVisible()=>bar.GetVisualDescendants().OfType<TextBlock>().Any(t=>
                    t.IsEffectivelyVisible && t.Text?.Contains("本段没有可确认的画面")==true);
                if (zero) Check(NoticeVisible() && raw!.Length>0,tag+" unconfirmed segment retained and notice shown");
                bool Preserved()=>File.Exists(sealedClip) && File.ReadAllBytes(sealedClip).SequenceEqual(before) &&
                    (skipped==null || raw!.Length>0 && File.ReadAllBytes(skipped).SequenceEqual(raw));
                bool Paused()=>Clips().SequenceEqual([sealedClip]) && Preserved() &&
                    !Directory.EnumerateFiles(session,"*.part.mkv").Any() && !File.Exists(movie) && Editor()==null;
                // Wait beyond the normal recording status tick so a transient
                // disabled toolbar during the pause cannot count as protection.
                await Task.Delay(350,token);
                Check(Held() && VisibleButton("暂停")==null && first>=6 && before.Length>0 && Paused(),
                    eof || empty ? $"{tag} held {first} sealed frames, continue and stop/edit available after worker exit" :
                    $"{tag} held {first} sealed frames with only stop/edit available among recording actions");
                if (resume)
                {
                    if (!eof && !empty) RecordingToolbar.PatternDisplayLost!(false);
                    await Wait(()=>Find("继续")!=null && Find("重录")!=null && Find("停止并剪辑")!=null,
                        "controls after restoring topology");
                    await Task.Delay(250,token);
                    Check(Bar()==bar && Find("继续")!=null && Paused(),
                        tag+" no clip started before manual Continue");
                    Press(Find("继续")!);
                    await Wait(Live,"restart after user continue");
                    await Task.Delay(1200,token);
                    if (zero) Check(!NoticeVisible(),tag+" stale notice cleared after resume");
                    Check(Bar()==bar && Find("暂停")!=null && Status()?.Contains(changed)==false &&
                        Directory.GetFiles(session,"pending-000001-*.part.mkv").Length==1 && Preserved(),
                        tag+" recording continued in the original session without rewriting prior frames");
                }
                Press(Find("停止并剪辑")!);
                await Wait(()=>Editor()!=null,"stop to edit");
                var editor=Editor()!;
                await editor.ClipReady(token);
                var clips=Clips();
                total=clips.Sum(Count);
                Check(clips.Length==(resume?2:1) && clips[0]==sealedClip && Preserved() &&
                    (resume ? total-first>=6 : total==first) && !File.Exists(movie) &&
                    !Directory.EnumerateFiles(session,"*.part.mkv").Any(),
                    $"{tag} editor retains first clip unchanged, {clips.Length} segments and {total} frames");
                await editor.Export(movie).WaitAsync(token);
                await running.WaitAsync(token);
                if (editor.LastExport!=movie) throw new IOException("Wrong display recovery export");
            }
            Check(lastRecording==movie && File.Exists(movie) && Bar()==null && Editor()==null &&
                RecordingToolbar.PatternDisplayLost==null && !File.Exists(initial) && !Directory.Exists(session),
                tag+" closed after export with no remaining recording session");
            await CheckLossMedia(movie,tag,first,total,token);
            await CheckRecoveredPatternFrame(movie,tag,token);
        }
    }
}
#endif
