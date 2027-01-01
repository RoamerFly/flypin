#nullable enable
// Compile with WindowsPackageLibraries.cs in a separate .NET console process.
// Exercise the shipping assembly, without adding test code to the installation.
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

internal static class WindowsInstalledOcr
{
    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidDataException(reason);
    }

    public static async Task<int> Main(string[] args)
    {
        if (!OperatingSystem.IsWindows() || args.Length!=3 ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PATH")))
            throw new ArgumentException("Expected empty PATH and a private installed build");
        var root=Path.GetFullPath(args[0]);
        string Local(string item)=>Path.Combine(root,item);
        string data=Local(@"env\data"),temp=Local(@"env\temp");
        Require(Path.GetFileName(root)=="安装 副本" && Path.GetFileName(Path.GetDirectoryName(root))=="isolated-test" &&
            File.ReadAllText(Local(".flypin-desktop-install"))=="isolated" &&
            new[]{root,Local("env"),data,temp}.All(path=>!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) &&
            !Directory.EnumerateFileSystemEntries(data).Any() && !Directory.EnumerateFileSystemEntries(temp,"ocr-*").Any(),
            "Expected a fresh /NOREG test directory");
        var payload=new WindowsPackageLibraries.Payload(Local("FlyPin.Save.dll"));
        var assembly=payload.Open();
        // The application resolves its own env folder relative to the launcher,
        // not the test harness. Use the packaged directory for this process only.
        AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY",root+Path.DirectorySeparatorChar);
        Require(AppContext.BaseDirectory==root+Path.DirectorySeparatorChar,"Unexpected process base");
        const BindingFlags methods=BindingFlags.NonPublic|BindingFlags.Static;
        var reader=assembly.GetType("FlyPin.Desktop.OfflineOcr",true)!;
        Require(reader.GetField("InspectWorkspaceStart",methods)==null &&
            reader.GetProperty("InspectWorkspaceStart",methods)==null,"Unexpected diagnostic assembly");
        var observations=new ConcurrentQueue<string>();
        using var watcher=new FileSystemWatcher(temp) {IncludeSubdirectories=true};
        watcher.Created+=(_,e)=>observations.Enqueue(Path.GetRelativePath(temp,e.FullPath));
        watcher.EnableRaisingEvents=true;
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(28));
        async Task<object> Read(string method,string file)
        {
            var command=reader.GetMethod(method,methods)!;
            var imageType=command.GetParameters()[0].ParameterType;
            byte[] png=File.ReadAllBytes(Path.Combine(args[1],file));
            using var image=(IDisposable)imageType.GetMethod("FromEncodedData",new[]{typeof(byte[])})!.Invoke(null,[png])!;
            var request=(Task)command.Invoke(null,method=="Read" ? [image,0,limit.Token,null] : [image,0,limit.Token])!;
            await request.WaitAsync(limit.Token);
            return request.GetType().GetProperty("Result")!.GetValue(request)!;
        }
        string text=(string)await Read("Read","baseline.png");
        var result=await Read("ReadTable","ruled.png");
        var rows=(string[][])result.GetType().GetField("Rows",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(result)!;
        string[][] expected=[["NAME","CITY","TOTAL"],["ALPHA","NEW YORK","125"],["BETA","","240"]];
        Require(text=="FLYPIN 6789" && rows.Length==3 && rows.Zip(expected).All(p=>p.First.SequenceEqual(p.Second)),
            "Package failed text or table recognition");
        var files=observations.ToArray();
        Require(files.Count(f=>Path.GetFileName(f)=="input.png")==2 &&
            files.Count(f=>Path.GetFileName(f)=="cells.json")==1 &&
            !Directory.EnumerateFileSystemEntries(data).Any() && !Directory.EnumerateFileSystemEntries(temp,"ocr-*").Any(),
            "OCR files were not staged and removed in the expected location: "+string.Join(",",files));
        using var output=new FileStream(args[2],FileMode.CreateNew,FileAccess.Write);
        JsonSerializer.Serialize(output,new {root,assembly=assembly.Location,skia=payload.Loaded("SkiaSharp.dll").Location,
            text,rows,temp,files,cleaned=true},new JsonSerializerOptions{WriteIndented=true});
        Console.WriteLine("F11-01/03 isolated installed non-diagnostic OCR assembly, text and 9 table cells correct, env/temp cleaned");
        return 0;
    }
}
