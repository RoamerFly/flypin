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
    // Only the diagnostics worker supports --windows-pattern with synthetic
    // audio. Never allow this case in an ordinary capture or installed build.
    internal async Task CheckRecordPathWorker(IClassicDesktopStyleApplicationLifetime app)
    {
        if (!OperatingSystem.IsWindows() || app.MainWindow!=this || IsVisible || registered.Count!=0 ||
            canReactivate || tray!=null || source!=null || TestRecordDialog ||
            Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any() ||
            !File.Exists(Path.Combine(AppContext.BaseDirectory,"pattern-test-only")) ||
            !RecordingToolbar.Available)
            throw new IOException("A private Windows diagnostics build with isolated pattern worker is required");
        string? mode=Environment.GetEnvironmentVariable("FLYPIN_RECORD_PATH_WORKER");
        bool quick=mode switch {
            "quick" or "small"=>true,"edit"=>false,_=>throw new IOException("Choose one path")
        };
        // Exercise the real encoder probes below typical hardware minimums.
        // The captured size, encoder metadata and user-visible notice are
        // compared after export. Do not force a codec in either process.
        PixelRect area=mode=="small" ? new(40,40,8,8) : new(40,40,320,160);
        string label=quick ? "F09-17 quick" : "F09-16 editor";
        string stale=Path.Combine(Root,"旧目录 不存在");
        string target=Directory.CreateDirectory(Path.Combine(Root,"新录制 目录")).FullName;
        string output=Path.Combine(target,"视频样本.mp4");
        string temp=Path.Combine(Root,"env","temp");
        string[] Sessions(string dir)=>Directory.Exists(dir) ? Directory.GetDirectories(dir,".FlyPin-*") : [];
        Folder.Text=stale;
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var frame=new SKBitmap(1280,720);
        frame.Erase(SKColors.Teal);
        var running=UseSelection(frame,new PixelRect(0,0,1280,720),area,
            null,true,null,windowsPattern:true);
        async Task Until(Func<bool> ready,string step)
        {
            while (!ready())
            {
                if (running.IsCompleted) { await running; throw new IOException(step+" closed early"); }
                await Task.Delay(60,stop.Token);
            }
        }
        var options=await ChooseRecordingFixture(app,running,1,0,0,stop.Token);
        int picker=0;
        options.ChooseQuickPath=()=>{ picker++; return Task.FromResult<string?>(output); };
        options.GetVisualDescendants().OfType<CheckBox>().Single(b=>b.Name=="quick").IsChecked=quick;
        void Press(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Press(options.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="start"));
        string caption=quick ? "停止并保存" : "停止并剪辑";
        Button? Finish()=>app.Windows.Where(w=>w.IsVisible && w.Title is "FlyPin · 录屏" or "FlyPin · 快速 MP4")
            .SelectMany(w=>w.GetVisualDescendants().OfType<Button>())
            .FirstOrDefault(b=>b.IsEffectivelyEnabled && b.Content as string==caption);
        await Until(()=>Finish()!=null && Sessions(quick?target:temp).Length==1,"missing active session");
        Check(picker==(quick?1:0) && !Directory.Exists(stale) && !File.Exists(output) &&
            Sessions(quick?temp:target).Length==0,label+" live session in "+(quick?"new folder":"env/temp")+
            ", old folder still missing, no movie yet");
        await Task.Delay(1300,stop.Token);
        Press(Finish()!);
        if (!quick)
        {
            await Until(()=>app.Windows.OfType<VideoExportDialog>().Any(w=>w.IsVisible),"no editor");
            var edit=app.Windows.OfType<VideoExportDialog>().Single(w=>w.IsVisible);
            await Until(()=>edit.GetVisualDescendants().OfType<Image>().Any(i=>i.Source!=null),"missing draft preview");
            Check(edit.Title=="剪辑录屏" && !Directory.Exists(stale) && !Directory.EnumerateFileSystemEntries(target).Any(),
                label+" decoded preview in editor before output selection");
            await edit.Export(output).WaitAsync(stop.Token);
            Check(edit.LastExport==output,label+" editor committed selected file");
        }
        await running.WaitAsync(stop.Token);
        Check(!Directory.Exists(stale) && new FileInfo(output).Length>0 && Folder.Text==stale &&
            !app.Windows.OfType<VideoExportDialog>().Any(w=>w.IsVisible) &&
            Sessions(temp).Length==0 && Sessions(target).Length==0 && lastRecording==output &&
            (!quick || Message.Text?.Contains(" · ")==true),label+" "+Message.Text+"; original folder unchanged, workspace closed");
    }
}
#endif
