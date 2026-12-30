using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkiaSharp;

namespace FlyPin.Desktop;

// Observe only FlyPin and this job's own prompt bitmaps. The application
// records a real desktop and its own controller handles all button clicks.
public partial class SaveWindow
{
    static SaveWindow()
    {
        string? Env(string name)=>Environment.GetEnvironmentVariable(name);
        if (!OperatingSystem.IsWindows() || Env("FLYPIN_RECORD_CUES") is not ("on" or "off") ||
            Env("RUNNER_ENVIRONMENT")!="github-hosted" || Env("GITHUB_ACTIONS")!="true" ||
            Env("RUNNER_OS")!="Windows" || !long.TryParse(Env("GITHUB_RUN_ID"),out _)) return;
        string run=Path.Combine(Env("RUNNER_TEMP")!,"flypin-cues-"+Env("FLYPIN_RECORD_CUES"));
        if (!string.Equals(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),Path.Combine(run,"app"),
                           StringComparison.OrdinalIgnoreCase)) return;
        string movie=Path.Combine(run,"output","演示 提示.mp4");
        var seen=new Dictionary<string,string>();
        void Emit(string name,string value)
        {
            if (seen.TryGetValue(name,out var last) && last==value) return;
            RegionPicker.InputLog($"real {name} {value}");
            seen[name]=value;
        }
        static string PointOf(Control? c)
        {
            if (c is not { IsEffectivelyVisible:true, IsEffectivelyEnabled:true, Bounds.Width:>0, Bounds.Height:>0 })
                return "-";
            var p=c.PointToScreen(new Point(c.Bounds.Width/2,c.Bounds.Height/2));
            return $"{p.X},{p.Y}";
        }
        static string ReadCue(Bitmap picture,bool command)
        {
            using var stream=new MemoryStream();
            picture.Save(stream,new PngBitmapEncoderOptions());
            using var real=SKBitmap.Decode(stream.ToArray());
            if (!command) return real.GetPixel(33,18) switch
            {
                { Red:124, Green:238, Blue:192, Alpha:255 }=>"mint",
                { Red:255, Green:215, Blue:0, Alpha:255 }=>"gold",
                _=>"bad-ring"
            };
            using var expected=SKBitmap.Decode(RecordingCuePainter.Paint(320,42,null,null,false,"Ctrl + C"));
            if (real.Width!=320 || real.Height!=42) return "wrong-size";
            int hits=0;
            for(int y=0;y<42;y++) for(int x=0;x<320;x++)
            {
                // Compare the glyph mask independently from cap/background
                // alpha rounding during Avalonia's PNG readback.
                bool Bright(SKColor c)=>c.Red>160 && c.Green>160 && c.Blue>160;
                if (Bright(expected.GetPixel(x,y))!=Bright(real.GetPixel(x,y))) return "wrong-command";
                if (Bright(real.GetPixel(x,y))) hits++;
            }
            return hits>20 ? "Ctrl+C" : "missing-command";
        }
        bool exporting=false;
        async Task Export(VideoExportDialog editor)
        {
            try
            {
                await Task.Delay(370);
                if (!editor.IsVisible || !Directory.Exists(Path.GetDirectoryName(movie)) || File.Exists(movie))
                    throw new IOException("Expected isolated video editor");
                Emit("editing","opened");
                await editor.Export(movie);
                Emit("export",(editor.LastExport==movie).ToString());
            }
            catch (Exception ex) { Emit("failure",ex.Message); }
        }
        Bitmap? previousClick=null,previousCommand=null;
        string ring="-",cap="-";
        DispatcherTimer.Run(()=>{
            if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime app ||
                app.MainWindow is not SaveWindow board) return true;
            try
            {
                if (board.tray is { IsVisible:true } && board.shortcut!=null) Emit("resident","ready");
                bool live=false;
                foreach (var window in app.Windows.Where(w=>w.IsVisible))
                {
                    T? Element<T>(string name) where T:Control =>
                        window.GetVisualDescendants().OfType<T>().SingleOrDefault(b=>b.Name==name);
                    if (window.Title=="选择截图区域")
                    {
                        var picker=window.GetVisualDescendants().OfType<RegionPicker>().FirstOrDefault();
                        if (picker!=null) Emit("picker",picker.CueSourceStatus());
                    }
                    else if (window is RecordingOptions options)
                        Emit("options",$"{PointOf(Element<CheckBox>("inputCues"))} {PointOf(Element<Button>("start"))} "+
                            $"cues={options.Clicks} ready={options.Source==0 && options.Camera==null && options.SupportsCommands &&
                                Element<CheckBox>("quick")?.IsChecked==false}");
                    else if (window.Title=="FlyPin · 录屏")
                    {
                        var label=Element<TextBlock>("recordingStatus")?.Text;
                        Emit("bar",$"{PointOf(Element<Button>("pause"))} {PointOf(Element<Button>("stop"))} "+
                            $"active={label?.StartsWith("录制中")==true} paused={label?.StartsWith("已暂停")==true}");
                    }
                    else if (window is RecordingInkBoard ink)
                    {
                        live=true;
                        var click=Element<Image>("liveClick")?.Source as Bitmap;
                        var key=Element<Image>("liveCommand")?.Source as Bitmap;
                        if (click!=previousClick) ring=click==null?"-":ReadCue(click,false);
                        if (key!=previousCommand) cap=key==null?"-":ReadCue(key,true);
                        previousClick=click;
                        previousCommand=key;
                        Emit("cue",$"{ring} {cap} passive={!ink.IsActive && !ink.IsHitTestVisible && !ink.HasMarks}");
                    }
                    else if (window is VideoExportDialog editor && !exporting)
                    {
                        exporting=true;
                        _=Export(editor);
                    }
                }
                if (!live) Emit("cue","empty");
                if (!board.capturing && board.lastRecording==movie) Emit("complete","saved");
                if (!board.capturing && board.Message.Text is { Length:>0 } status)
                    Emit("status",status.ReplaceLineEndings(" ").Replace(run,"<test>"));
                return true;
            }
            catch (Exception e)
            {
                Emit("failure",e.GetType().Name+" "+e.Message.ReplaceLineEndings(" "));
                return false;
            }
        },TimeSpan.FromMilliseconds(35));
    }
}

internal sealed partial class RegionPicker
{
    internal string CueSourceStatus()=>$"- snapped={snapHit!=null} hover={hover?.X},{hover?.Y},{hover?.Width},{hover?.Height}";
}
