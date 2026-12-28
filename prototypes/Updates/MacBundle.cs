using static System.Buffers.Binary.BinaryPrimitives;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace FlyPin.Updates;

public sealed partial class PackageTransfer
{
    // Only consume the private stream that passed the catalog digest check.
    // Caller owns a fresh private staging directory on the installation volume.
    public async Task<string> ExtractMacAsync(BundleStage stage,CancellationToken cancel)
    {
        string app=await UnpackMacAsync(stage,cancel);
        await MacBundle.CheckIncomingAsync(app,selection.Rid,cancel);
        return app;
    }

    // Archive checks also exercise unassembled Mac inputs, which have no helpers or manifest.
    internal async Task<string> UnpackMacAsync(BundleStage stage,CancellationToken cancel)
    {
        string staging=stage.Folder;
        if (selection.Rid is not ("osx-arm64" or "osx-x64") || selection.Format!="zip")
            throw new NotSupportedException("需要 macOS ZIP 应用包。");
        file.Position=0;
        using var archive=new ZipArchive(file,ZipArchiveMode.Read,true);
        if (archive.Entries.Count is 0 or > 16384) throw new InvalidDataException("应用包条目数异常。");
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total=0;
        foreach (var entry in archive.Entries)
        {
            cancel.ThrowIfCancellationRequested();
            string name=entry.FullName;
            bool dir=name.EndsWith('/');
            int kind=(entry.ExternalAttributes>>16)&0xf000;
            if (kind!=0 && kind!=(dir ? 0x4000 : 0x8000) ||
                (entry.ExternalAttributes&(int)FileAttributes.ReparsePoint)!=0)
                throw new InvalidDataException("应用包不能包含链接或特殊文件。");
            string relative=dir ? name[..^1] : name;
            var parts=relative.Split('/');
            if (relative.Length>768 || parts.Length>32 ||
                parts.Any(p=>p is "" or "." or ".." || p.Length>255 || p.EndsWith('.') || p.EndsWith(' ') ||
                    p.Any(c=>c is ':' or '\\' || char.IsControl(c))) ||
                parts[0]!="FlyPin.app" || (parts.Length>1 && parts[1]!="Contents") ||
                (parts.Length<3 && !dir) || !paths.Add(relative.Normalize(NormalizationForm.FormD)) ||
                (parts.Length>=5 && parts[2].Equals("MacOS",StringComparison.OrdinalIgnoreCase) &&
                 parts[3].Equals("env",StringComparison.OrdinalIgnoreCase) &&
                 (parts[4].Equals("data",StringComparison.OrdinalIgnoreCase) || parts[4].Equals("temp",StringComparison.OrdinalIgnoreCase))))
                throw new InvalidDataException("应用包路径异常、重复或包含本地资料。");
            if (entry.Length<0 || entry.Length>4294967296L-total || (dir && entry.Length!=0))
                throw new InvalidDataException("应用包解压大小异常。");
            total+=entry.Length;
        }
        stage.Prepare(archive.Entries.Select(entry=>entry.FullName));
        long available=PortableSwitch.Available(staging);
        if (available<total+PortableSwitch.Reserve) throw new PortableSpaceException(total+PortableSwitch.Reserve,available);
        var buffer=new byte[131072];
        foreach (var entry in archive.Entries)
        {
            cancel.ThrowIfCancellationRequested();
            string path=Path.Combine(staging,entry.FullName);
            if (entry.FullName.EndsWith('/')) { Directory.CreateDirectory(path); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var input=entry.Open();
            await using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,true);
            long left=entry.Length;
            while (true)
            {
                int read=await input.ReadAsync(buffer.AsMemory(0,(int)Math.Min(left+1,buffer.Length)),cancel);
                if (read==0) break;
                if (read>left) throw new InvalidDataException("应用文件超出声明大小。");
                await output.WriteAsync(buffer.AsMemory(0,read),cancel);
                left-=read;
            }
            if (left!=0) throw new InvalidDataException("应用文件不完整。");
            if (!OperatingSystem.IsWindows() && ((entry.ExternalAttributes>>16)&0x49)!=0)
                File.SetUnixFileMode(path,(UnixFileMode)0x1ed); // 0755, never restore special mode bits
        }
        return Path.Combine(staging,"FlyPin.app");
    }
}

public static partial class MacBundle
{
    private static readonly string[] Programs=["FlyPin.Save","env/recorder/FlyPin.Recording","env/bin/node",
        "env/bin/ffmpeg","env/recorder/FlyPin.Capture","env/recorder/FlyPin.Microphone","env/recorder/FlyPin.Camera"];

    public static Version Inspect(string app,string rid)
    {
        if (rid is not ("osx-arm64" or "osx-x64")) throw new ArgumentException("不支持的架构。",nameof(rid));
        string contents=Path.Combine(app,"Contents"), bin=Path.Combine(contents,"MacOS");
        using var reader=XmlReader.Create(Path.Combine(contents,"Info.plist"),new XmlReaderSettings{
            DtdProcessing=DtdProcessing.Ignore,XmlResolver=null,MaxCharactersInDocument=131072});
        var dict=XDocument.Load(reader).Root?.Element("dict")?.Elements().ToArray()
            ?? throw new InvalidDataException("应用属性缺失。");
        var keys=new Dictionary<string,string>(StringComparer.Ordinal);
        for (int i=0;i<dict.Length;i+=2)
        {
            if (i+1>=dict.Length || dict[i].Name!="key" || !keys.TryAdd(dict[i].Value,
                dict[i+1].Name=="string" ? dict[i+1].Value : ""))
                throw new InvalidDataException("应用属性重复或格式有误。");
        }
        if (keys.GetValueOrDefault("CFBundleIdentifier")!="app.flypin.desktop" ||
            keys.GetValueOrDefault("CFBundleExecutable")!="FlyPin.Save" ||
            keys.GetValueOrDefault("CFBundlePackageType")!="APPL" ||
            !Version.TryParse(keys.GetValueOrDefault("CFBundleVersion"),out var version) ||
            version.Revision!=-1 || version.Build<0 || version.ToString()!=keys.GetValueOrDefault("CFBundleShortVersionString"))
            throw new InvalidDataException("应用标识、入口或版本不匹配。");
        foreach (var name in new[]{"FlyPin.Save","env/recorder/FlyPin.Recording"})
        {
            string exe=Path.Combine(bin,name);
            var assembly=AssemblyName.GetAssemblyName(exe+".dll").Version;
            using var deps=JsonDocument.Parse(File.ReadAllBytes(exe+".deps.json"));
            string? target=deps.RootElement.GetProperty("runtimeTarget").GetProperty("name").GetString();
            if (assembly?.ToString(3)!=version.ToString() || target==null ||
                !target.EndsWith("/"+rid,StringComparison.Ordinal) ||
                !deps.RootElement.GetProperty("targets").GetProperty(target).TryGetProperty(Path.GetFileName(name)+"/"+version,out _))
                throw new InvalidDataException("编辑器或录制组件的版本和架构不匹配。");
        }
        return version;
    }

    internal static void CheckMachO(string path,string rid,bool library=false)
    {
        uint cpu=rid switch { "osx-arm64"=>0x0100000cu,"osx-x64"=>0x01000007u,_=>throw new ArgumentException(nameof(rid)) };
        using var file=File.OpenRead(path);
        Span<byte> header=stackalloc byte[32];
        InvalidDataException Bad()=>new("应用组件架构错误或文件损坏。");
        if (file.Length<32) throw Bad();
        file.ReadExactly(header);
        uint magic=ReadUInt32BigEndian(header);
        if (magic is 0xcafebabe or 0xcafebabf)
        {
            int width=magic==0xcafebabe ? 20 : 32;
            uint count=ReadUInt32BigEndian(header[4..]);
            if (count is 0 or >64 || file.Length<8+count*width) throw Bad();
            file.Position=8;
            long slice=0;
            for (int i=0;i<count;i++)
            {
                file.ReadExactly(header[..width]);
                if (ReadUInt32BigEndian(header)!=cpu) continue;
                ulong offset=width==20 ? ReadUInt32BigEndian(header[8..]) : ReadUInt64BigEndian(header[8..]);
                ulong size=width==20 ? ReadUInt32BigEndian(header[12..]) : ReadUInt64BigEndian(header[16..]);
                if (slice!=0 || offset<(ulong)(8+count*width) || offset>(ulong)file.Length ||
                    size<32 || size>(ulong)file.Length-offset) throw Bad();
                slice=(long)offset;
            }
            if (slice==0) throw Bad();
            file.Position=slice;
            file.ReadExactly(header);
        }
        uint type=ReadUInt32LittleEndian(header[12..]);
        if (ReadUInt32LittleEndian(header)!=0xfeedfacf || ReadUInt32LittleEndian(header[4..])!=cpu ||
            (library ? type is not (6 or 8) : type!=2)) throw Bad();
    }

    public static void CheckExecutables(string app,string rid)
    {
        string bin=Path.Combine(app,"Contents/MacOS");
        foreach (string name in Programs)
        {
            string path=Path.Combine(bin,name);
            if (!File.Exists(path) || (!OperatingSystem.IsWindows() && !File.GetUnixFileMode(path).HasFlag(UnixFileMode.UserExecute)))
                throw new InvalidDataException("应用缺少可执行组件 "+name);
            CheckMachO(path,rid);
        }
        if (!File.Exists(Path.Combine(app,"Contents/Resources/FlyPin.icns")) ||
            Path.Exists(Path.Combine(bin,"env/data")) || Path.Exists(Path.Combine(bin,"env/temp")))
            throw new InvalidDataException("应用图标缺失或包含运行资料。");
    }

    public static string Fingerprint(string app,CancellationToken cancel) => PortableSwitch.Fingerprint(app,cancel);
}
