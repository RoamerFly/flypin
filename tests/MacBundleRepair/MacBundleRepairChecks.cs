using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FlyPin.Core;

// This executable accepts no paths. Its only writable targets are synthetic,
// non-launchable fixtures created in this process's private temporary tree.
if (args.Length!=0 || !OperatingSystem.IsMacOS() ||
    RuntimeInformation.OSArchitecture!=RuntimeInformation.ProcessArchitecture)
    throw new PlatformNotSupportedException("Native macOS without arguments required");
string rid=RuntimeInformation.ProcessArchitecture switch
{
    Architecture.Arm64=>"osx-arm64",
    Architecture.X64=>"osx-x64",
    _=>throw new PlatformNotSupportedException()
};
if (Environment.GetEnvironmentVariable("RID") is { Length:>0 } configured && configured!=rid)
    throw new InvalidOperationException("Runner RID does not match the process");

const string manifest="env/runtime-manifest.json", model="env/ocr/models/eng.traineddata",
    engine="env/recorder/FlyPin.Recording.dll", profile="env/data/settings.xml";
var resources=new Dictionary<string,string> { [model]="model-data", [engine]="recording-component" };
string spec=JsonSerializer.Serialize(new { version=1, rid, files=resources.Select(pair=>new {
    path=pair.Key, bytes=Encoding.UTF8.GetByteCount(pair.Value),
    sha256=Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(pair.Value)))
}) });
var temp=Directory.CreateTempSubdirectory("flypin-mac-repair-");
try
{
    string zip=Path.Combine(temp.FullName,"components.zip");
    using (var archive=ZipFile.Open(zip,ZipArchiveMode.Create))
    {
        foreach (var (name,bytes) in resources.Append(new KeyValuePair<string,string>(manifest,spec)))
        {
            using var stream=archive.CreateEntry(name).Open();
            stream.Write(Encoding.UTF8.GetBytes(bytes));
        }
    }
    string Fixture(string name)
    {
        string bundle=Path.Combine(temp.FullName,name);
        string root=Path.Combine(bundle,"Contents","MacOS");
        void Write(string path,string data)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path,data);
        }
        Write(Path.Combine(root,manifest),spec);
        Write(Path.Combine(root,engine),"damaged");
        Write(Path.Combine(root,profile),"unchanged");
        Directory.CreateDirectory(Path.Combine(root,"env","ocr","models"));
        Write(Path.Combine(bundle,"Contents","Info.plist"),"not an application");
        Write(Path.Combine(bundle,"Contents","_CodeSignature","CodeResources"),"sentinel only");
        Directory.CreateDirectory(Path.Combine(bundle,"Contents","Resources","empty"));
        return root;
    }

    static void Damaged(string root)
    {
        var paths=RuntimeRepair.Scan(root,default);
        if (paths.Length!=2 || !paths.Contains(model) || !paths.Contains(engine))
            throw new IOException("Expected only the missing model and damaged recorder");
    }

    // Positive control with identical relative tree, manifest, payload and damage.
    // If the ZIP is invalid it cannot provide evidence of the .app protection.
    var control=Fixture("Control");
    Damaged(control);
    if (RuntimeRepair.Repair(control,zip,default)!=2 || RuntimeRepair.Scan(control,default).Length!=0 ||
        resources.Any(pair=>File.ReadAllText(Path.Combine(control,pair.Key))!=pair.Value) ||
        File.ReadAllText(Path.Combine(control,profile))!="unchanged")
        throw new IOException("The control did not accept the exact test ZIP");

    var root=Fixture("FlyPin.app");
    var before=Snapshot(temp.FullName);
    Damaged(root);
    const string message="请使用同版本完整应用替换 FlyPin.app，以保留应用签名。";
    bool refused=false;
    try { RuntimeRepair.Repair(root,zip,default); }
    catch (IOException error) when (error.Message==message) { refused=true; }
    var after=Snapshot(temp.FullName);
    if (!before.SequenceEqual(after))
        throw new IOException("Fixture tree changed during the protected operation");
    if (!refused) throw new IOException("No macOS whole-application recovery instruction");
    Damaged(root);
    var fingerprint=Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(before)));
    Console.WriteLine($"::notice title=Mac F11-06 integrity::{rid} control repaired=2, FlyPin.app/Contents/MacOS refused, "+
        $"missing=1 damaged=1 treeEntries={before.Length} before=after sha256={fingerprint}");
    Console.WriteLine("PASS MacBundleRepairChecks");
}
finally { temp.Delete(recursive:true); }

static string[] Snapshot(string root)
{
    if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException();
    var rows=new List<string>();
    foreach (string path in Directory.EnumerateFileSystemEntries(root,"*",SearchOption.AllDirectories)
        .Prepend(root).Order(StringComparer.Ordinal))
    {
        var attributes=File.GetAttributes(path);
        if (attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Unexpected link in fixture");
        bool directory=attributes.HasFlag(FileAttributes.Directory);
        var content=directory ? "directory" : Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
        rows.Add($"{Path.GetRelativePath(root,path)}|{attributes}|{File.GetUnixFileMode(path)}|"+
            $"{File.GetLastWriteTimeUtc(path).Ticks}|{content}");
    }
    return rows.ToArray();
}
