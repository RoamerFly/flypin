using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

internal sealed partial class MacPauseScreen
{
    [DllImport("macclock")] static extern int ClockStart(string path);
    [DllImport("macclock")] static extern double ClockTime();
    [DllImport("macclock")] internal static extern void ClockStop();

    void Fill(IBrush color)
    {
        foreach (var band in bands) band.Background=color;
    }

    internal async Task BeginPlayer(bool paused,CancellationToken token)
    {
        CheckSource();
        ClockStop();
        Fill(paused ? Brushes.Magenta : Brushes.Blue);
        var path=Path.Combine(AppContext.BaseDirectory,paused ? "paused.wav" : "active.wav");
        if (ClockStart(path)!=1) throw new IOException("Cannot play native clock");
        await Task.Delay(350,token);
        if (ClockTime() is <0.1 or >2) throw new IOException("Native audio player did not advance");
    }

    internal async Task MarkClock(int segment,CancellationToken token)
    {
        double last=ClockTime();
        if (last is <0 or >9) throw new IOException("Missed marker pre-roll "+last);
        // The nine ownership probes can require a WindowServer round trip.
        // Keep them halfway between the player's integer-second color edges.
        double nextCheck=Math.Floor(last)+.5;
        using var trace=new StreamWriter(Path.Combine(Root,$"source-{segment}.txt")) { AutoFlush=true };
        foreach (int edge in new[]{10,11,21,22,32,33,36})
        {
            double now;
            do
            {
                await Task.Delay(6,token);
                now=ClockTime();
                if (now<last) throw new IOException("Playback stopped or reversed");
                last=now;
                if (now>=nextCheck && now<edge-.2) { CheckSource(); nextCheck=Math.Floor(now)+1.5; }
            } while (now<edge);
            Fill(edge is 10 or 21 or 32 ? Brushes.Lime : Brushes.Blue);
            double shown=ClockTime();
            trace.WriteLine(FormattableString.Invariant($"{edge} {shown:F6}"));
            if (shown<edge || shown-edge>.080) throw new IOException($"Clock source late {edge} {shown}");
        }
        CheckSource();
    }
}

public partial class SaveWindow
{
    internal async Task CheckMacClock(IClassicDesktopStyleApplicationLifetime app)
    {
        string? Env(string name)=>Environment.GetEnvironmentVariable(name);
        string workspace=Env("GITHUB_WORKSPACE") ?? "";
        var rid=Env("RID");
        if (!OperatingSystem.IsMacOS() || Env("GITHUB_ACTIONS")!="true" || Env("RUNNER_ENVIRONMENT")!="github-hosted" ||
            rid is not ("osx-arm64" or "osx-x64") || !Path.IsPathFullyQualified(workspace) ||
            Root!=Path.Combine(workspace,"artifacts","parity",rid,"capture-mac-clock") ||
            Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)!=Path.Combine(workspace,"artifacts","checks","bin","FlyPin.Save","release") ||
            app.MainWindow!=this || !workbench || IsVisible || registered.Count!=0 || tray!=null || TestRecordDialog ||
            !RecordingToolbar.Available || RecordingHost.Fixture || Portable.Data!=Path.Combine(Root,"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any()) throw new IOException("Isolated Mac clock required");
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(122));
        var token=timeout.Token;
        using var screen=new MacPauseScreen(this);
        using var preview=screen.Preview;
        var output=Directory.CreateDirectory(Path.Combine(Root,"output")).FullName;
        var scratch=Portable.Workspace("temp");
        string movie=Path.Combine(output,"clock.mp4");
        static void Click(Button? button)
        {
            if (button is not { IsEffectivelyVisible:true, IsEffectivelyEnabled:true }) throw new IOException("Button not available");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        Show();
        try
        {
            await screen.Paint(42,token);
            var running=RecordingToolbar.Run(this,screen.Display,screen.Crop,1,output,null,preview,false);
            bool mixed=Env("FLYPIN_MAC_CLOCK_MIX")=="1";
            int mode=mixed ? 3 : 1;
            var options=await ChooseRecordingFixture(app,running,mode,0,0,token);
            T Field<T>(string name) where T:Control=>options.GetVisualDescendants().OfType<T>().Single(c=>c.Name==name);
            if (mixed)
            {
                var device=Field<ComboBox>("microphoneDevice");
                await InkUndoCase.Until(()=>device.IsEffectivelyEnabled && device.ItemCount==3,
                    "Missing pair of private test microphones",token);
                device.SelectedIndex=1;
                Check(device.SelectedItem?.ToString()?.Contains("测试麦克风")==true &&
                    Field<CheckBox>("microphone").IsChecked==true,"F09-25 selected named fixture microphone");
            }
            Check(screen.SystemRoute(Field<ComboBox>("systemAudioDevice")) && options.Source==mode && options.Camera==null,
                mixed ? "F09-25 system audio and controlled microphone" : "F09-25 system audio from screen sharing only");
            Field<CheckBox>("quick").IsChecked=false;
            Window? Bar()=>app.Windows.SingleOrDefault(w=>w.Title=="FlyPin · 录屏" && w.IsVisible);
            Button? Find(string name)=>Bar()?.GetVisualDescendants().OfType<Button>().SingleOrDefault(
                b=>b.IsEffectivelyEnabled && b.IsEffectivelyVisible && b.Content as string==name);
            VideoExportDialog? Editor()=>app.Windows.OfType<VideoExportDialog>().SingleOrDefault(w=>w.IsVisible);
            async Task Wait(Func<bool> ready,string stage)
            {
                File.AppendAllText(Path.Combine(Root,"steps.txt"),stage+"\n");
                for (int attempt=0;!ready();attempt++)
                {
                    if (running.IsCompleted) throw new IOException(stage+" closed "+await running);
                    if (attempt>300) throw new IOException("Timed out "+stage);
                    await Task.Delay(40,token);
                }
            }
            for (int i=0;i<2;i++)
            {
                await screen.BeginPlayer(false,token);
                Click(i==0 ? Field<Button>("start") : Find("继续"));
                await Wait(()=>Find("暂停")!=null && Bar()!.GetVisualDescendants().OfType<TextBlock>()
                    .Any(t=>t.Name=="recordingStatus" && t.Text?.StartsWith("录制中")==true),"live "+i);
                await screen.MarkClock(i,token);
                Click(Find(i==0 ? "暂停" : "停止并剪辑"));
                if (i==0)
                {
                    await Wait(()=>Find("继续")!=null,"paused");
                    await screen.BeginPlayer(true,token);
                    await Task.Delay(1350,token);
                    Check(Directory.GetFiles(Directory.GetDirectories(scratch,".FlyPin-*").Single(),"*.part.mkv").Length==0,
                        "Magenta and 2400 Hz played outside the live take");
                }
            }
            await Wait(()=>Editor()!=null,"clip editor");
            MacPauseScreen.ClockStop();
            var edit=Editor()!;
            await edit.ClipReady(token);
            var clips=Directory.GetFiles(Directory.GetDirectories(scratch,".FlyPin-*").Single(),"clip-*.mkv");
            Check(clips.Length==2,"Exactly two sealed clock clips");
            foreach (var clip in clips) File.Copy(clip,Path.Combine(Root,Path.GetFileName(clip)));
            await edit.Export(movie).WaitAsync(token);
            Check(edit.LastExport==movie && await running.WaitAsync(token)==movie && File.Exists(movie) &&
                !Directory.EnumerateDirectories(scratch,".FlyPin-*").Any(),"F09-25 editor export and cleanup");
        }
        finally { MacPauseScreen.ClockStop(); Hide(); }
    }
}
