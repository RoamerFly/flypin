// Hosted F11-04. No FlyPin project references. Exercise the extracted binaries.
using System.Diagnostics;
using System.Media;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;

static void Require(bool ok, string message)
{
    if (!ok) throw new InvalidDataException(message);
}
static string Env(string name) => Environment.GetEnvironmentVariable(name) ?? "";
static string Digest(string file) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)));
var work = Directory.GetCurrentDirectory();
bool missing = args is [_,_, "--missing-encoder"];
Require((args.Length == 2 || missing) && Env("GITHUB_ACTIONS") == "true" && Env("RUNNER_ENVIRONMENT") == "github-hosted" &&
    Path.GetDirectoryName(args[0]) == Path.GetDirectoryName(work) && Path.GetFileName(args[0]) == "中文 空格便携版" &&
    Path.GetFullPath(Path.Combine(work,"../..")) == Path.GetFullPath(Env("RUNNER_TEMP")) &&
    Path.GetFileName(Path.GetDirectoryName(work))!.StartsWith("portable-") &&
    Env("PATH") == Path.Combine(Env("SystemRoot"),"System32"), "Requires isolated hosted environment");
var app = args[0];
var recorder = Path.Combine(app,"env/recorder/FlyPin.Recording.exe");
var encoder = Path.Combine(app,"env/bin/ffmpeg.exe");
var desktop = Path.Combine(app,"FlyPin.Save.dll");
var core = Path.Combine(app,"FlyPin.Core.dll");
var files = new[] { recorder,encoder,desktop,core }.Where(p=>!missing || p!=encoder).ToDictionary(p=>p,Digest);
const int width=320, height=160;
const int trimHead=3, trimTail=4;
var session = Path.Combine(work,".FlyPin-测试 片段");
var report = new List<object>();

Process Start(string exe, params string[] arguments)
{
    var info = new ProcessStartInfo(exe) {
        UseShellExecute=false, CreateNoWindow=true, RedirectStandardInput=true, RedirectStandardOutput=true
    };
    foreach (var arg in arguments) info.ArgumentList.Add(arg);
    return Process.Start(info) ?? throw new IOException(exe);
}
static void Stop(Process p)
{
    if (!p.HasExited) { p.Kill(true); p.WaitForExit(4000); }
}
int enumerationExit=0;
async Task<byte[]> Run(string exe, params string[] arguments)
{
    using var p = Start(exe, arguments);
    try
    {
        using var data = new MemoryStream();
        await p.StandardOutput.BaseStream.CopyToAsync(data).WaitAsync(TimeSpan.FromSeconds(25));
        await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        if (exe==recorder && arguments is ["--audio-devices"] && p.ExitCode==3)
        {
            enumerationExit=p.ExitCode;
            Console.WriteLine("::warning title=Windows audio::Audio enumeration unavailable. Controlled PCM only.");
        }
        else Require(p.ExitCode==0,$"{Path.GetFileName(exe)} exit={p.ExitCode}");
        return data.ToArray();
    }
    finally { Stop(p); }
}

// A private, oversized borderless scene. GDI captures its screen coordinates
// via the shipped desktop recorder, with a margin around all four edges.
Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
var ready = new TaskCompletionSource<Form>(TaskCreationOptions.RunContinuationsAsynchronously);
var ui = new Thread(() => {
    using var scene = new Form {
        FormBorderStyle=FormBorderStyle.None, StartPosition=FormStartPosition.Manual,
        Bounds=new Rectangle(50,50,440,280), TopMost=true, BackColor=Color.Blue,
        AutoScaleMode=AutoScaleMode.None, ShowInTaskbar=false
    };
    scene.Shown += (_,_)=>ready.TrySetResult(scene);
    Application.Run(scene);
}) { IsBackground=true };
ui.SetApartmentState(ApartmentState.STA);
ui.Start();
var form = await ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
var point = (Point)form.Invoke(new Func<Point>(()=>form.PointToScreen(new Point(48,48))))!;
Task Paint(Color color)
{
    form.Invoke(() => { form.BackColor=color; form.Refresh(); });
    return Task.Delay(400);
}

// If the host exposes no render endpoint, do not pretend to test WASAPI.
// In that case also exercise the audio edit path on copies with known PCM.
int renderers=0, first=0, total=0;
SoundPlayer? player=null;
try
{
    if (missing)
    {
        await MissingEncoderCapture.Run(app,args[1],form,point);
        return;
    }
    using var endpoints = JsonDocument.Parse(await Run(recorder,"--audio-devices"));
    renderers=endpoints.RootElement.EnumerateArray().Count(d=>d.GetProperty("System").GetBoolean());
    Console.WriteLine($"Active render endpoints: {renderers}");
    var options = new List<string>{session,"False","--windows"};
    if (renderers>0) options.Add("--monitor");
    options.AddRange(["--region",point.X.ToString(),point.Y.ToString(),"320","160"]);
    using var worker = Start(recorder,options.ToArray());
    async Task<string[]> Expect(string expected,string? command=null)
    {
        if (command!=null) await worker.StandardInput.WriteLineAsync(command);
        var line=await worker.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(18));
        Console.WriteLine($"worker: {line}");
        Require(line!=null && line.Split(' ')[0]==expected,"Expected "+expected);
        return line!.Split(' ');
    }
    try
    {
        await Expect("READY");
        for (int i=0;i<2;i++)
        {
            if (i==1) await Paint(Color.Magenta);
            await Paint(i==0 ? Color.Blue : Color.Lime);
            if (renderers>0)
            {
                string wave=Path.Combine(work,$"测试音 {i}.wav");
                await Run(encoder,"-nostdin","-v","error","-f","lavfi","-i",
                    $"sine=frequency={600+i*600}:sample_rate=48000:duration=1",wave);
                player=new SoundPlayer(wave);
                player.Load();
                player.PlayLooping();
                await Task.Delay(300);
            }
            await Expect("RECORDING","start");
            await Task.Delay(2000);
            var reply=await Expect("PAUSED","pause");
            player?.Stop();
            player?.Dispose();
            player=null;
            int count=int.Parse(reply[2]);
            Require(int.Parse(reply[1])==i+1 && count-total>=18,"Short capture");
            total=count;
            if (i==0) first=total;
        }
        var clips = Directory.GetFiles(session,"clip-*.mkv").Order(StringComparer.Ordinal).ToArray();
        Require(clips.Length==2,"Two sealed clips required");
        var original = clips.Select(p=>(Digest(p),File.GetLastWriteTimeUtc(p))).ToArray();
        await Export(session,renderers>0?"WASAPI":"silent",renderers>0);
        if (renderers==0)
        {
            var copied = Directory.CreateDirectory(Path.Combine(work,"受控 音轨")).FullName;
            for (int i=0;i<2;i++)
            {
                int frames=i==0?first:total-first;
                await Run(encoder,"-nostdin","-v","error","-xerror","-i",clips[i],"-f","lavfi","-i",
                    $"sine=frequency={600+i*600}:sample_rate=48000","-map","0:v:0","-map","1:a:0",
                    "-c:v","copy","-c:a","pcm_s16le","-af",$"atrim=end_sample={frames*4000}",
                    Path.Combine(copied,Path.GetFileName(clips[i])));
            }
            await Export(copied,"controlled-PCM",true);
        }
        Require(clips.Select(p=>(Digest(p),File.GetLastWriteTimeUtc(p))).SequenceEqual(original),"Source rewritten");
        await worker.StandardInput.WriteLineAsync("quit");
        await worker.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(6));
        Require(worker.ExitCode==0,"Worker did not quit cleanly");
    }
    finally { Stop(worker); }
}
finally
{
    player?.Stop();
    player?.Dispose();
    form.Invoke(form.Close);
    ui.Join(3000);
}
Require(files.All(p=>Digest(p.Key)==p.Value),"Changed package");
File.WriteAllText(Path.Combine(args[1],"offline-recording.json"),JsonSerializer.Serialize(new {
    enumerationExit,renderers,first,second=total-first,width,height,trimHead,trimTail,report,
    tools=files.ToDictionary(p=>Path.GetRelativePath(app,p.Key),p=>p.Value)
}, new JsonSerializerOptions{WriteIndented=true}));

async Task Export(string folder,string mode,bool sound)
{
    // Invoke the exact method used by VideoExportDialog, with the worker's
    // lock still held. The test does not rebuild the editor or its filters.
    var assembly=Assembly.LoadFrom(desktop);
    var type=assembly.GetType("FlyPin.Desktop.RecordingDraft",true)!;
    const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
    var constructor=type.GetConstructors(flags).Single();
    var size=Activator.CreateInstance(constructor.GetParameters()[1].ParameterType,width,height);
    var draft=constructor.Invoke([folder,size,total,sound,false,null]);
    var output=Path.Combine(work,$"裁剪 结果 {mode}.mp4");
    using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(25));
    await (Task)type.GetMethod("Export",flags)!.Invoke(draft,
        [encoder,output,trimHead/12d,(total-trimTail)/12d,1d,false,false,limit.Token])!;
    Require(assembly.Location==desktop && AssemblyLoadContext.Default.Assemblies.Single(a=>
        a.GetName().Name=="FlyPin.Core").Location==core,"Editor assembly outside extracted app");
    int frames=total-trimHead-trimTail, boundary=first-trimHead;
    var video=await Run(encoder,"-nostdin","-v","error","-xerror","-i",output,"-map","0:v:0",
        "-fps_mode","passthrough","-pix_fmt","rgb24","-f","rawvideo","pipe:1");
    Require(video.Length==frames*width*height*3,$"Unexpected RGB size {video.Length} expected {frames} frames");
    int peak=0;
    for (int i=0;i<video.Length;i+=3)
    {
        bool green=i>=boundary*width*height*3;
        peak=Math.Max(peak,Math.Max(video[i],Math.Max(green?255-video[i+1]:video[i+1],green?video[i+2]:255-video[i+2])));
    }
    Require(peak<=12,$"Unexpected pixels peak={peak}");
    int samples=0;
    var tones=new List<double>();
    if (sound)
    {
        var pcm=await Run(encoder,"-nostdin","-v","error","-xerror","-i",output,"-map","0:a:0",
            "-ac","1","-ar","48000","-f","s16le","pipe:1");
        samples=pcm.Length/2;
        Require(Math.Abs(samples-frames*4000)<=1024,$"Audio length {samples}");
        for (int i=0;i<2;i++)
        {
            int start=(i==0?boundary:boundary+frames)*2000-12000;
            double Level(int hz)
            {
                double x=0,y=0;
                for(int j=0;j<24000;j++)
                {
                    short s=BitConverter.ToInt16(pcm,2*(start+j));
                    double a=2*Math.PI*hz*j/48000;
                    x+=s*Math.Cos(a);
                    y+=s*Math.Sin(a);
                }
                return Math.Sqrt(x*x+y*y)/12000;
            }
            double level=Level(600+i*600),other=Level(1200-i*600);
            Require(level>100 && level>other*5,$"{mode} segment {i} expected tone {level}, other {other}");
            tones.Add(Math.Round(level,2));
        }
    }
    Console.WriteLine($"::notice title=Windows recording {mode}::{first}+{total-first} trimmed={frames} maxRGB={peak} samples={samples} tones={string.Join(',',tones)}");
    report.Add(new {mode,frames,boundary,peak,samples,tones,sha256=Digest(output)});
}
