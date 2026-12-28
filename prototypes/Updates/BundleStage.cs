using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using static FlyPin.Updates.PortableSwitch;

namespace FlyPin.Updates;

// A stage is disposable only while its private inventory and the receipt in
// Application Support agree. Never infer ownership from a directory prefix.
public sealed class BundleStage : IDisposable
{
    private const string Marker=".flypin-inventory";
    private const int Limit=32*1024*1024;
    private readonly string receipt,id;
    private FileStream? lease;
    internal string Folder { get; }
    internal string Application => Path.Combine(Folder,"FlyPin.app");

    internal BundleStage(string parent,string root,string location)
    {
        id=Guid.NewGuid().ToString("N");
        receipt=Path.Combine(root,".stage-"+location+"-"+id);
        Folder=Path.Combine(parent,".flypin-stage-"+id);
        lease=BundleProfile.Lease(root,".bundle-staging");
    }

    internal void Prepare(IEnumerable<string> entries)
    {
        ObjectDisposedException.ThrowIf(lease==null,this);
        if (Path.Exists(Folder) || new DirectoryInfo(Folder).LinkTarget!=null)
            throw new IOException("暂存目录已存在。");
        var names=new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            string path=entry.TrimEnd('/').Normalize(NormalizationForm.FormD);
            if (path!="FlyPin.app" && !path.StartsWith("FlyPin.app/Contents/",StringComparison.Ordinal) &&
                path!="FlyPin.app/Contents") throw new InvalidDataException("暂存目录包含无关文件。");
            while (names.Add(path))
            {
                if (names.Count>65536) throw new InvalidDataException("暂存清单条目过多。");
                int slash=path.LastIndexOf('/');
                if (slash<0) break;
                path=path[..slash];
            }
        }
        string inventory=JsonSerializer.Serialize(new[]{id}.Concat(names));
        if (inventory.Length>Limit) throw new InvalidDataException("暂存清单过大。");
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(Folder);
        else Directory.CreateDirectory(Folder,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
        Record(Path.Combine(Folder,Marker),inventory);
        Record(receipt,Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(inventory))));
    }

    internal void PrepareCopy(string source)
    {
        IEnumerable<string> Paths(string directory)
        {
            NoLink(directory);
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
            {
                NoLink(entry);
                yield return "FlyPin.app/"+Path.GetRelativePath(source,entry).Replace(Path.DirectorySeparatorChar,'/');
                if (Directory.Exists(entry))
                    foreach (string nested in Paths(entry)) yield return nested;
            }
        }
        Prepare(Paths(source));
    }

    private static void Clean(string folder,string receipt,string id)
    {
        if (!File.Exists(receipt)) return;
        try
        {
            NoLink(receipt);
            if (new FileInfo(receipt).Length!=64) throw new InvalidDataException();
            NoLink(folder);
            string marker=Path.Combine(folder,Marker);
            NoLink(marker);
            if (new FileInfo(marker).Length>Limit) throw new InvalidDataException();
            byte[] bytes=File.ReadAllBytes(marker);
            if (File.ReadAllText(receipt)!=Convert.ToHexString(SHA256.HashData(bytes)))
                throw new InvalidDataException();
            var names=JsonSerializer.Deserialize<string[]>(bytes);
            if (names==null || names.Length==0 || names[0]!=id) throw new InvalidDataException();
            var expected=names.Skip(1).ToHashSet(StringComparer.Ordinal);
            var dirs=new Stack<string>();
            var items=new Stack<(string path,bool directory)>();
            dirs.Push(folder);
            while (dirs.TryPop(out var directory))
            {
                foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
                {
                    if (entry==marker) continue;
                    NoLink(entry);
                    string path=Path.GetRelativePath(folder,entry).Replace(Path.DirectorySeparatorChar,'/');
                    if (!expected.Remove(path.Normalize(NormalizationForm.FormD))) throw new InvalidDataException();
                    bool isDir=Directory.Exists(entry);
                    if (isDir) dirs.Push(entry);
                    items.Push((entry,isDir));
                }
            }
            // Delete only observed entries, children first. Leave the receipt
            // until the end so a second recovery can finish interrupted cleanup.
            foreach (var (path,directory) in items)
            {
                if (directory) Directory.Delete(path);
                else File.Delete(path);
            }
            File.Delete(marker);
            Directory.Delete(folder);
            File.Delete(receipt);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            Console.Error.WriteLine("暂存目录内容已变化或无法清理，保留待检查。编号 "+id);
        }
    }

    internal static void Sweep(string parent,string root,string location)
    {
        string prefix=".stage-"+location+"-";
        foreach (var receipt in Directory.EnumerateFiles(root,prefix+"*"))
        {
            string id=Path.GetFileName(receipt)[prefix.Length..];
            if (Guid.TryParseExact(id,"N",out _))
                Clean(Path.Combine(parent,".flypin-stage-"+id),receipt,id);
        }
    }

    public void Dispose()
    {
        if (lease==null) return;
        try { Clean(Folder,receipt,id); }
        finally { lease.Dispose(); lease=null; }
    }
}
