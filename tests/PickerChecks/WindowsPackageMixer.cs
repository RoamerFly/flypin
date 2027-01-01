#nullable enable
// Standalone .NET 10 x64 console. Compile this source alone, without application references.
// WindowsPackageMixer <fresh portable copy> <build evidence> <new evidence directory>
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

internal static class WindowsPackageMixer
{
    private const string Worker="FlyPin.Recording.dll", Recorder="env/recorder/";
    private const int Rate=48000, Block=960;
    private static readonly StringComparer Names=StringComparer.OrdinalIgnoreCase;

    private static void Require(bool ok,string message)
    {
        if (!ok) throw new InvalidDataException(message);
    }

    private static string Hash(string path)
    {
        using var stream=File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static void Ordinary(string path)
    {
        Require(!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint),"Linked path "+path);
    }

    // Only use the console runtime for framework assemblies. No application
    // entrypoint, device enumeration, native NAudio imports or child processes.
    private sealed class RecorderLoad(string entry) : AssemblyLoadContext("package-mixer")
    {
        private readonly AssemblyDependencyResolver resolver=new(entry);
        protected override Assembly? Load(AssemblyName name)
        {
            string simple=name.Name ?? throw new InvalidDataException("Unnamed assembly");
            if (simple is "mscorlib" or "netstandard" or "System" or "Microsoft.CSharp" ||
                simple.StartsWith("System.",StringComparison.Ordinal) ||
                simple.StartsWith("Microsoft.Win32.",StringComparison.Ordinal)) return null;
            Require(simple is "NAudio.Core" or "NAudio.Wasapi","Unexpected recorder dependency "+simple);
            var path=resolver.ResolveAssemblyToPath(name) ?? throw new FileNotFoundException(simple);
            Require(Names.Equals(path,Path.Combine(Path.GetDirectoryName(entry)!,simple+".dll")),"Nonlocal "+path);
            Ordinary(path);
            return LoadFromAssemblyPath(path);
        }
        protected override nint LoadUnmanagedDll(string name) =>
            throw new InvalidOperationException("No unmanaged application dependencies expected: "+name);
    }

    [DllImport("kernel32.dll",ExactSpelling=true)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe,out uint process);

    private sealed record Reading(string Phase,int Packet,bool Pending,double System800,double Mic1200,double Rms);

    private static (double System,double Mic,double Rms) Levels(byte[] pcm)
    {
        double sc=0,ss=0,mc=0,ms=0,energy=0;
        // Each 20 ms packet contains exactly 16 system and 24 microphone periods.
        for (int i=0;i<Block;i++)
        {
            double v=BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(i*2,2))/32768d;
            double t=Math.Tau*i/Rate;
            sc+=v*Math.Cos(800*t); ss+=v*Math.Sin(800*t);
            mc+=v*Math.Cos(1200*t); ms+=v*Math.Sin(1200*t);
            energy+=v*v;
        }
        return (2*Math.Sqrt(sc*sc+ss*ss)/Block,2*Math.Sqrt(mc*mc+ms*ms)/Block,Math.Sqrt(energy/Block));
    }

    private static async Task<object> Observe(Assembly worker,CancellationToken token)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var type=worker.GetType("WindowsAudio",true)!;
        var tail=worker.GetType("WindowsAudio+Tail",true)!;
        var ctor=type.GetConstructors(flags).Single();
        var parameters=ctor.GetParameters();
        string[] names=["loopback","microphone","silence","synthetic","selectedOutput","selectedMic","prefix"];
        Type[] types=[typeof(bool),typeof(bool),typeof(bool),typeof(bool),typeof(string),typeof(string),
            typeof(Nullable<>).MakeGenericType(tail)];
        var mute=type.GetMethod("SetMuted",flags) ?? throw new MissingMethodException("SetMuted");
        var pathName=type.GetProperty("PathName",flags) ?? throw new MissingMemberException("PathName");
        var frame=type.GetField("FrameBytes",BindingFlags.NonPublic|BindingFlags.Static);
        Require(ctor.IsAssembly && type.IsSealed && typeof(IAsyncDisposable).IsAssignableFrom(type) &&
            parameters.Select(p=>p.Name).SequenceEqual(names) && parameters.Select(p=>p.ParameterType).SequenceEqual(types) &&
            mute.ReturnType==typeof(void) && mute.GetParameters().Single().ParameterType==typeof(bool) &&
            pathName.PropertyType==typeof(string) && frame?.GetRawConstantValue() is 8000,
            "Unrecognized WindowsAudio contract. No constructor invoked.");
        // Do not offer a live-device fallback. Verify both names and exact types
        // above before enabling either input. Null prefix uses the normal 1/2-frame pad.
        object?[] inputs=[true,true,false,true,null,null,null];
        Require(parameters[3].Name=="synthetic" && inputs[3] is true,"Synthetic input required");
        await using var mixer=(IAsyncDisposable)ctor.Invoke(inputs);
        string address=(string)pathName.GetValue(mixer)!;
        const string prefix=@"\\.\pipe\";
        Require(address.StartsWith(prefix+"FlyPin-",StringComparison.Ordinal) &&
            Guid.TryParseExact(address[(prefix.Length+7)..],"N",out _),"Unexpected pipe endpoint");
        using var reader=new NamedPipeClientStream(".",address[prefix.Length..],PipeDirection.In,
            PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        await reader.ConnectAsync(2000,token);
        Require(GetNamedPipeServerProcessId(reader.SafePipeHandle,out var pid) && pid==Environment.ProcessId,
            "Mixer is not local to this process");
        var prelude=new byte[4000];
        await reader.ReadExactlyAsync(prelude.AsMemory(),token);
        Require(prelude.All(b=>b==0),"First half frame must be silent");
        var pcm=new byte[Block*2];
        var readings=new List<Reading>();
        foreach (string phase in new[]{"mixed","muted","resumed"})
        {
            bool silent=phase=="muted";
            if (phase!="mixed") mute.Invoke(mixer,new object[]{silent});
            int matched=0,queued=0;
            while (matched<8)
            {
                await reader.ReadExactlyAsync(pcm.AsMemory(),token);
                var (system,mic,rms)=Levels(pcm);
                bool micOn=Math.Abs(mic-.2)<.01;
                // Each synthetic sine has gain .4, mixed at .5. The system
                // route must never be doubled or interrupted on a mic change.
                Require(Math.Abs(system-.2)<.01 && (micOn || mic<.001) &&
                    Math.Abs(rms-(micOn ? .2 : .2/Math.Sqrt(2)))<.01,
                    $"{phase} invalid packet {readings.Count}, 800={system}, 1200={mic}, RMS={rms}");
                bool pending=micOn==silent;
                // A write may already be in the kernel pipe. Account for all
                // such old-state packets and reject any relapse after the switch.
                if (pending)
                    Require(phase!="mixed" && matched==0 && ++queued<=4,phase+" did not settle or relapsed");
                else matched++;
                readings.Add(new(phase,readings.Count,pending,system,mic,rms));
            }
        }
        return new {contract=names,synthetic=true,deviceOpened=false,pipeServerPid=pid,
            sampleRate=Rate,format="s16le mono",leadingSilentSamples=prelude.Length/2,packetSamples=Block,readings};
    }

    public static async Task<int> Main(string[] args)
    {
        try
        {
            if (args.Length!=3 || !OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture!=Architecture.X64)
                throw new ArgumentException("Expected win-x64: WindowsPackageMixer <portable> <build> <new output>");
            var paths=args.Select(p=>Path.TrimEndingDirectorySeparator(Path.GetFullPath(p))).ToArray();
            string root=paths[0],build=paths[1],output=paths[2];
            string Local(string name)=>Path.GetFullPath(Path.Combine(root,name));
            Require(!Directory.Exists(output) && !Names.Equals(output,root) &&
                !output.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),
                "Evidence must be a new directory outside the copy");
            foreach (var dir in new[]{root,Local("env"),Local(Recorder),build}) Ordinary(dir);
            Require(File.Exists(Local("FlyPin.exe")) && !Directory.Exists(Local("env/data")) &&
                !Directory.Exists(Local("env/temp")) && !File.Exists(Local(".flypin-desktop-install")),
                "Use a fresh, unlaunched portable copy");
            string deltaPath=Path.Combine(build,"payload-delta.json"),distPath=Path.Combine(build,"distribution.json");
            string manifestPath=Local("env/runtime-manifest.json");
            foreach (var path in new[]{deltaPath,distPath,manifestPath}) Ordinary(path);
            using var delta=JsonDocument.Parse(File.ReadAllBytes(deltaPath));
            using var dist=JsonDocument.Parse(File.ReadAllBytes(distPath));
            using var manifest=JsonDocument.Parse(File.ReadAllBytes(manifestPath));
            var portable=delta.RootElement.GetProperty("portable");
            var changed=portable.GetProperty("changed");
            string version=delta.RootElement.GetProperty("version").GetString() ?? "";
            Require(Version.TryParse(version,out var parsed) && parsed.ToString(3)==version &&
                parsed.Major==0 && parsed.Minor==0,"Expected an internal parity build");
            var distribution=dist.RootElement.EnumerateArray().Single(p=>
                p.GetProperty("package").GetString()==$"FlyPin-Desktop-{version}-Windows-x64-portable.zip");
            var module=distribution.GetProperty("modules").GetProperty(Worker);
            Require(manifest.RootElement.GetProperty("rid").GetString()=="win-x64" && !module.GetProperty("diagnostics").GetBoolean() &&
                portable.GetProperty("total").GetInt32()==465 && distribution.GetProperty("files").GetInt32()==465 &&
                Directory.EnumerateFiles(root,"*",new EnumerationOptions{RecurseSubdirectories=true,
                    AttributesToSkip=FileAttributes.ReparsePoint,IgnoreInaccessible=false}).Count()==465,
                "Expected win-x64 non-diagnostic portable package");
            var listed=manifest.RootElement.GetProperty("files").EnumerateArray()
                .ToDictionary(e=>e.GetProperty("path").GetString()!,Names);
            string[] required=["env/runtime-manifest.json",Recorder+"FlyPin.Recording.deps.json",Recorder+Worker,
                Recorder+"NAudio.Core.dll",Recorder+"NAudio.Wasapi.dll"];
            var files=required.Select(name=>{
                var path=Local(name);
                Ordinary(path);
                long bytes=new FileInfo(path).Length;
                string sha256=Hash(path);
                if (name!="env/runtime-manifest.json")
                    Require(listed[name].GetProperty("bytes").GetInt64()==bytes &&
                        listed[name].GetProperty("sha256").GetString()==sha256,"Manifest mismatch "+name);
                if (!name.StartsWith(Recorder+"NAudio.",StringComparison.Ordinal))
                    Require(changed.GetProperty(name)[0].GetInt64()==bytes &&
                        changed.GetProperty(name)[1].GetString()==sha256,"Package mismatch "+name);
                if (name==Recorder+Worker) Require(module.GetProperty("sha256").GetString()==sha256,"Recorder digest");
                return new {name,path,bytes,sha256};
            }).ToArray();
            string entry=Local(Recorder+Worker);
            var context=new RecorderLoad(entry);
            var worker=context.LoadFromAssemblyPath(entry);
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(8));
            object audio=await Observe(worker,stop.Token).WaitAsync(stop.Token);
            var loaded=context.Assemblies.Select(a=>{
                var file=files.Single(f=>Names.Equals(f.path,a.Location));
                Require(AssemblyLoadContext.GetLoadContext(a)==context && Hash(a.Location)==file.sha256,
                    "Unexpected loaded binary "+a.Location);
                return a.Location;
            }).ToArray();
            Require(loaded.Contains(entry,Names) && loaded.Contains(Local(Recorder+"NAudio.Core.dll"),Names),
                "Did not exercise packaged NAudio.Core");
            Directory.CreateDirectory(output);
            Ordinary(output);
            using var file=new FileStream(Path.Combine(output,"mixer.json"),FileMode.CreateNew,FileAccess.Write);
            JsonSerializer.Serialize(file,new {version,root,build,files,loaded,audio},
                new JsonSerializerOptions{WriteIndented=true});
            Console.WriteLine("PASS F11-02 packaged synthetic mixer: 800+1200 Hz, 800 Hz, 800+1200 Hz. No devices.");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
