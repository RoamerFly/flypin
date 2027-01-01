// Use the packaged editor method, without linking any sources from the checkout.
using System.Reflection;
using System.Runtime.Loader;

if (!OperatingSystem.IsLinux() || args.Length!=5 ||
    Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
    Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
    File.ReadLines("/proc/net/dev").Skip(2).Any(line=>line.Split(':')[0].Trim()!="lo")) return 2;
string app=args[0], session=args[1], output=args[2];
int frames=int.Parse(args[3]);
var editor=Assembly.LoadFrom(Path.Combine(app,"FlyPin.Save.dll"));
var draft=editor.GetType("FlyPin.Desktop.RecordingDraft",true)!;
const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
var constructor=draft.GetConstructors(flags).Single();
var size=Activator.CreateInstance(constructor.GetParameters()[1].ParameterType,320,160);
var input=constructor.Invoke([session,size,frames,bool.Parse(args[4]),false,null]);
using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));
await (Task)draft.GetMethod("Export",flags)!.Invoke(input,
    [Path.Combine(app,"env/bin/ffmpeg"),output,3/12d,(frames-4)/12d,1d,false,false,timeout.Token])!;
foreach(var name in new[]{"FlyPin.Save","FlyPin.Core"})
    if (AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name==name).Location!=Path.Combine(app,name+".dll"))
        throw new IOException("Unexpected editor dependency "+name);
return 0;
