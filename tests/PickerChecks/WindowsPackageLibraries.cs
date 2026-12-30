#nullable enable
// Standalone .NET 10 x64 console. No references to the application or NuGet.
// Arguments: extracted Windows portable root, tests/fixtures/codes, evidence directory.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;

internal static class WindowsPackageLibraries
{
    private const string Recorder = "env/recorder/";
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static void Require(bool ok,string detail)
    {
        if (!ok) throw new InvalidDataException(detail);
    }

    private static string Hash(string file)
    {
        using var stream=File.OpenRead(file);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    // Share only the console runtime's framework assemblies. Resolve all
    // application libraries against the corresponding shipped .deps.json.
    internal sealed class Payload : AssemblyLoadContext
    {
        private readonly AssemblyDependencyResolver resolver;
        private readonly string directory;
        private readonly string entry;
        internal Payload(string file):base(Path.GetFileNameWithoutExtension(file))
        {
            entry=file;
            directory=Path.GetDirectoryName(file)!;
            resolver=new AssemblyDependencyResolver(file);
        }

        internal Assembly Open()=>LoadFromAssemblyPath(entry);

        private string Local(string path)
        {
            Require(Names.Equals(directory,Path.GetDirectoryName(path)) &&
                !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint),"Nonlocal dependency "+path);
            return path;
        }

        protected override Assembly? Load(AssemblyName name)
        {
            string simple=name.Name ?? throw new InvalidDataException("Unnamed dependency");
            if (simple is "mscorlib" or "netstandard" or "System" or "Microsoft.CSharp" ||
                simple.StartsWith("System.",StringComparison.Ordinal) ||
                simple.StartsWith("Microsoft.Win32.",StringComparison.Ordinal)) return null;
            string path=resolver.ResolveAssemblyToPath(name) ?? throw new FileNotFoundException(simple);
            return LoadFromAssemblyPath(Local(path));
        }

        protected override nint LoadUnmanagedDll(string name)
        {
            if (!Names.Equals(Path.GetFileNameWithoutExtension(name),"libSkiaSharp")) return 0;
            var path=resolver.ResolveUnmanagedDllToPath(name) ?? Path.Combine(directory,"libSkiaSharp.dll");
            return LoadUnmanagedDllFromPath(Local(path));
        }

        internal Assembly Loaded(string file)
        {
            var result=Assemblies.Single(a=>Names.Equals(Path.GetFileName(a.Location),file));
            Require(GetLoadContext(result)==this && Names.Equals(result.Location,Path.Combine(directory,file)),
                "Unexpected assembly location "+result.Location);
            return result;
        }
    }

    private static object CheckCode(Payload desktop,string sample)
    {
        var assembly=desktop.Open();
        var type=assembly.GetType("FlyPin.Desktop.BarcodeWindow",true)!;
        var decode=type.GetMethod("Decode",BindingFlags.Static|BindingFlags.NonPublic)
            ?? throw new MissingMethodException(type.FullName,"Decode");
        var imageType=decode.GetParameters()[0].ParameterType;
        var bitmapType=imageType.Assembly.GetType("SkiaSharp.SKBitmap",true)!;
        using var bitmap=(IDisposable?)bitmapType.GetMethod("Decode",new[]{typeof(byte[])})!
            .Invoke(null,new object[]{File.ReadAllBytes(sample)}) ?? throw new InvalidDataException("Invalid fixture");
        using var image=(IDisposable)imageType.GetMethod("FromBitmap",new[]{bitmapType})!.Invoke(null,new object[]{bitmap})!;
        var result=decode.Invoke(null,new object[]{image,0}) ?? throw new InvalidDataException("No barcode result");
        var format=result.GetType().GetProperty("BarcodeFormat")!.GetValue(result)?.ToString();
        var text=result.GetType().GetProperty("Text")!.GetValue(result) as string;
        Require(format=="CODE_128" && text=="FLYPIN-2026","Unexpected code "+format+" "+text);
        Require(imageType.Assembly==desktop.Loaded("SkiaSharp.dll") &&
            result.GetType().Assembly==desktop.Loaded("zxing.dll"),"Wrong barcode dependency context");
        return new {sample,sha256=Hash(sample),format,text,method=type.FullName+".Decode"};
    }

    private static object CheckAudio(Payload recorder)
    {
        var worker=recorder.Open();
        var bufferType=worker.GetType("DeviceAudioBuffer",true)!;
        const BindingFlags instance=BindingFlags.Instance|BindingFlags.NonPublic;
        var constructor=bufferType.GetConstructors(instance).Single();
        var formatType=constructor.GetParameters().Single().ParameterType;
        Require(formatType.FullName=="NAudio.Wave.WaveFormat" && formatType.Assembly==recorder.Loaded("NAudio.Core.dll"),
            "Unexpected wave format source");
        const int rate=48000,channels=2,frames=960;
        var format=Activator.CreateInstance(formatType,rate,16,channels)!;
        var buffer=constructor.Invoke(new object[]{format});
        // Three 20-ms stereo blocks, no device, file or playback. Ignore
        // startup interpolation by measuring the entire second block.
        var input=new short[frames*3*channels];
        for (int i=0;i<input.Length;i+=2) { input[i]=8192; input[i+1]=-16384; }
        var bytes=MemoryMarshal.AsBytes(input.AsSpan()).ToArray();
        bufferType.GetMethod("Push",instance)!.Invoke(buffer,new object[]{bytes,bytes.Length});
        var read=bufferType.GetMethod("Read",instance)!;
        float[] block=new float[frames*channels];
        read.Invoke(buffer,new object[]{block});
        Array.Fill(block,float.NaN);
        read.Invoke(buffer,new object[]{block});
        for (int i=0;i<frames;i++)
            Require(block[i*2]==.25f && block[i*2+1]==-.5f,"Stereo mismatch at frame "+i);
        bufferType.GetMethod("Reset",instance)!.Invoke(buffer,new object[]{true});
        read.Invoke(buffer,new object[]{block});
        Require(block.All(v=>v==0),"Muted block retained samples");
        // Resolve a WASAPI type without invoking its constructor or any COM method.
        var wasapi=recorder.LoadFromAssemblyName(new AssemblyName("NAudio.Wasapi"));
        var api=wasapi.GetType("NAudio.CoreAudioApi.MMDeviceEnumerator",true)!;
        Require(api.Assembly==recorder.Loaded("NAudio.Wasapi.dll"),"Wrong WASAPI context");
        return new {method=bufferType.FullName,rate,channels,checkedFrames=frames,left=.25,right=-.5,
            mutedFrames=frames,wasapiType=api.FullName,deviceOpened=false};
    }

    private static int? Zone(string file)
    {
        try
        {
            foreach (var line in File.ReadLines(file+":Zone.Identifier"))
                if (line.StartsWith("ZoneId=",StringComparison.OrdinalIgnoreCase) &&
                    int.TryParse(line.AsSpan(7),out int zone)) return zone;
        }
        catch (FileNotFoundException) { }
        return null;
    }

    public static int Main(string[] args)
    {
        try
        {
            if (args.Length!=3 || !OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture!=Architecture.X64)
                throw new ArgumentException("Expected win-x64: WindowsPackageLibraries <portable> <codes> <evidence>");
            string root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(args[0]));
            string sample=Path.GetFullPath(Path.Combine(args[1],"CODE_128.png"));
            string output=Path.TrimEndingDirectorySeparator(Path.GetFullPath(args[2]));
            Require(!Names.Equals(root,output) && !output.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),
                "Evidence must be outside the portable directory");
            string Local(string relative)=>Path.GetFullPath(Path.Combine(root,relative));
            foreach (var dir in new[]{root,Local("env"),Local(Recorder)})
                Require(!File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint),"Linked input directory "+dir);
            using var inventory=JsonDocument.Parse(File.ReadAllBytes(Local("env/notices/inventory.json")));
            using var manifest=JsonDocument.Parse(File.ReadAllBytes(Local("env/runtime-manifest.json")));
            Require(new[]{inventory,manifest}.All(doc=>doc.RootElement.GetProperty("rid").GetString()=="win-x64"),
                "Unexpected package architecture");
            var checks=inventory.RootElement.GetProperty("packages").EnumerateArray()
                .SelectMany(p=>p.GetProperty("files").EnumerateArray())
                .Concat(manifest.RootElement.GetProperty("files").EnumerateArray())
                .ToDictionary(x=>x.GetProperty("path").GetString()!,Names);
            string[] required={"FlyPin.Save.dll","SkiaSharp.dll","libSkiaSharp.dll","zxing.dll",
                Recorder+"FlyPin.Recording.dll",Recorder+"NAudio.Core.dll",Recorder+"NAudio.Wasapi.dll"};
            var rows=required.Select(name=>
            {
                var path=Local(name);
                var info=new FileInfo(path);
                Require(info.Exists && !info.Attributes.HasFlag(FileAttributes.ReparsePoint),"Missing or linked "+path);
                var sha256=Hash(path);
                bool listed=checks.TryGetValue(name,out var entry);
                Require(listed ? entry.GetProperty("sha256").GetString()==sha256 &&
                    entry.GetProperty("bytes").GetInt64()==info.Length : name=="FlyPin.Save.dll",
                    "Package inventory mismatch "+name);
                return new {name,path,bytes=info.Length,sha256,zoneId=Zone(path),
                    inventory=listed ? name.StartsWith(Recorder,StringComparison.Ordinal) ? "env/runtime-manifest.json"
                        : "env/notices/inventory.json" : "app assembly, compare with distribution.json"};
            }).ToArray();
            var desktop=new Payload(Local("FlyPin.Save.dll"));
            var recording=new Payload(Local(Recorder+"FlyPin.Recording.dll"));
            var barcode=CheckCode(desktop,sample);
            var audio=CheckAudio(recording);
            using var process=Process.GetCurrentProcess();
            var skia=process.Modules.Cast<ProcessModule>().Single(m=>Names.Equals(m.ModuleName,"libSkiaSharp.dll"));
            var libraries=rows.Select(row=>
            {
                var context=row.name.StartsWith(Recorder,StringComparison.Ordinal) ? recording : desktop;
                bool native=row.name=="libSkiaSharp.dll";
                string loaded=native ? skia.FileName : context.Loaded(Path.GetFileName(row.name)).Location;
                Require(Names.Equals(row.path,loaded) && Hash(loaded)==row.sha256,"Different loaded binary "+loaded);
                return new {row.name,row.path,loaded,row.bytes,row.sha256,row.zoneId,row.inventory,
                    context=native ? "native module" : context.Name};
            }).ToArray();
            Directory.CreateDirectory(output);
            Require(!File.GetAttributes(output).HasFlag(FileAttributes.ReparsePoint),"Linked evidence directory");
            using (var file=new FileStream(Path.Combine(output,"libraries.json"),FileMode.CreateNew,FileAccess.Write))
                JsonSerializer.Serialize(file,new {root,barcode,audio,libraries},new JsonSerializerOptions {WriteIndented=true});
            Console.WriteLine("PASS packaged CODE_128 FLYPIN-2026, stereo 960 frames + muted block, WASAPI type and 7 module paths");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
