using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace FlyPin.Updates;

public sealed partial class PackageTransfer
{
    // The caller places the transfer in a private directory on the intended volume.
    internal long ExpandedBytes => selection.ExpandedBytes;
    internal string StagingDirectory => Path.GetDirectoryName(file.Name)!;

    public Task<PortableTree> ExtractPortableAsync(CancellationToken cancel, IProgress<long>? progress = null) =>
        ExtractAsync(Guid.NewGuid(),cancel,progress);

    internal async Task<PortableTree> ExtractAsync(Guid id,CancellationToken cancel,IProgress<long>? progress)
    {
        bool linux = (selection.Rid, selection.Format) switch
        {
            ("linux-x64","tar.gz") => true,
            ("win-x64","zip") => false,
            _ => throw new NotSupportedException("当前格式不支持便携解包。")
        };
        cancel.ThrowIfCancellationRequested();
        string parent = Path.GetDirectoryName(file.Name)!;
        long available=PortableSwitch.Available(parent);
        long required=selection.ExpandedBytes+PortableSwitch.Reserve;
        if (available<required) throw new PortableSpaceException(required,available);
        file.Position = 0;
        var tree = new PortableTree(parent, id, selection, progress);
        try
        {
            if (linux) await tree.ReadTar(file, cancel);
            else await tree.ReadZip(file, cancel);
            await tree.Validate(cancel);
            return tree;
        }
        catch { tree.Dispose(); throw; }
    }
}

// Never merge a downloaded tree into a running installation or a user profile.
public sealed class PortableTree : IDisposable
{
    private readonly PackageCatalog.Selection item;
    private readonly HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
    private readonly SortedDictionary<string,long> files = new(StringComparer.Ordinal);
    private readonly IProgress<long>? progress;
    private long total;
    private bool disposed;
    public string Root { get; }
    public int FileCount => files.Count;

    internal PortableTree(string parent, Guid id, PackageCatalog.Selection item, IProgress<long>? progress)
    {
        this.item = item;
        this.progress = progress;
        Root = Path.Combine(parent,"unpack-" + id.ToString("N"));
        if (Directory.Exists(Root) || File.Exists(Root)) throw new IOException("暂存目录已存在。");
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(Root);
        else Directory.CreateDirectory(Root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    internal string ProgramName => item.Rid=="win-x64" ? "FlyPin.exe" : "FlyPin.Save";

    internal void MoveTo(string destination)
    {
        ObjectDisposedException.ThrowIf(disposed,this);
        PortableSwitch.Rename(Root,destination);
        disposed = true; // The installation now owns the verified tree.
    }

    internal async Task Recheck(CancellationToken cancel)
    {
        ObjectDisposedException.ThrowIf(disposed,this);
        if (!(item.Rid=="win-x64" && OperatingSystem.IsWindows() ||
              item.Rid=="linux-x64" && OperatingSystem.IsLinux()) ||
            System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture !=
                System.Runtime.InteropServices.Architecture.X64)
            throw new PlatformNotSupportedException("目标与更新进程架构不匹配。");
        var pending = new Stack<string>();
        pending.Push(Root);
        int count = 0;
        while (pending.TryPop(out var folder))
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(folder))
            {
                cancel.ThrowIfCancellationRequested();
                var attributes = File.GetAttributes(entry);
                if (attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidDataException("解压目录出现链接。");
                if (attributes.HasFlag(FileAttributes.Directory)) pending.Push(entry);
                else
                {
                    var path = Path.GetRelativePath(Root,entry).Replace(Path.DirectorySeparatorChar,'/');
                    if (!files.ContainsKey(path)) throw new InvalidDataException("解压目录出现额外文件。");
                    count++;
                }
            }
        }
        if (count != files.Count) throw new InvalidDataException("解压文件缺失。");
        await Validate(cancel);
    }

    public void Dispose()
    {
        if (disposed) return;
        Directory.Delete(Root, true);
        disposed = true;
    }

    private static readonly Regex Device = new(@"^(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³]) *(\.|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private string Register(string path, bool dir, long length)
    {
        if (dir && path.EndsWith('/')) path = path[..^1];
        string[] parts = path.Split('/');
        if (path.Length > 512 || parts.Length > 32 || parts.Any(p => p.Length is 0 or > 255 ||
            p.EndsWith('.') || p.EndsWith(' ') || p.Any(char.IsControl) ||
            p.IndexOfAny(['\\',':','*','?','"','<','>','|']) >= 0 || Device.IsMatch(p)) ||
            !path.IsNormalized() || !seen.Add(path) || seen.Count > 8192)
            throw new InvalidDataException("包内路径无效或重复。");
        if (item.Rid == "win-x64" && parts[0].ToLowerInvariant() is
            "uninstall.exe" or ".flypin-desktop-install" or ".flypin-install" or ".flypin-install.lock")
            throw new InvalidDataException("便携更新包不能包含安装版的标记或卸载程序。");
        if (parts.Length >= 2 && parts[0].Equals("env", StringComparison.OrdinalIgnoreCase) &&
            (parts[1].Equals("data", StringComparison.OrdinalIgnoreCase) ||
             parts[1].Equals("temp", StringComparison.OrdinalIgnoreCase)) && (!dir || parts.Length != 2))
            throw new InvalidDataException("更新包不能写入用户目录。");
        if (length < 0 || length > item.ExpandedBytes - total || (dir && length != 0))
            throw new InvalidDataException("超出签名清单的解压尺寸。");
        if (!dir) files.Add(path,length);
        total += length;
        return Path.Combine(Root, path);
    }

    private async Task Write(string target, Stream? source, long size, bool executable, CancellationToken cancel)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        await using var output = new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,true);
        var buffer = new byte[131072];
        long left = size;
        if (source != null)
        {
            while (true)
            {
                int count = await source.ReadAsync(buffer.AsMemory(0,(int)Math.Min(left+1,buffer.Length)),cancel);
                if (count == 0) break;
                if (count > left) throw new InvalidDataException("包内文件过长。");
                await output.WriteAsync(buffer.AsMemory(0,count),cancel);
                left -= count;
                progress?.Report(total-left);
                cancel.ThrowIfCancellationRequested();
            }
        }
        if (left != 0) throw new InvalidDataException("包内文件不完整。");
        if (executable && !OperatingSystem.IsWindows())
            File.SetUnixFileMode(target,UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    internal async Task ReadZip(Stream input,CancellationToken cancel)
    {
        using var archive = new ZipArchive(input, ZipArchiveMode.Read, true);
        foreach (var entry in archive.Entries)
        {
            cancel.ThrowIfCancellationRequested();
            bool dir = entry.FullName.EndsWith('/');
            int kind = (entry.ExternalAttributes >> 16) & 0xf000;
            if ((kind != 0 && kind != (dir ? 0x4000 : 0x8000)) ||
                (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("不支持 ZIP 链接或特殊文件。");
            string target = Register(entry.FullName,dir,entry.Length);
            if (dir) { Directory.CreateDirectory(target); continue; }
            using var stream = entry.Open();
            await Write(target,stream,entry.Length,false,cancel);
        }
    }

    internal async Task ReadTar(Stream input,CancellationToken cancel)
    {
        using var gzip = new GZipStream(input,CompressionMode.Decompress,true);
        using var archive = new TarReader(gzip,true);
        while (await archive.GetNextEntryAsync(false,cancel) is { } entry)
        {
            bool dir = entry.EntryType == TarEntryType.Directory;
            if (!dir && entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile))
                throw new InvalidDataException("不支持 tar 链接或特殊文件。");
            if (dir && entry.Name.TrimEnd('/') == "flypin" && entry.Length == 0) continue;
            if (!entry.Name.StartsWith("flypin/",StringComparison.Ordinal))
                throw new InvalidDataException("便携包根目录不匹配。");
            var path = entry.Name[7..];
            string target = Register(path,dir,entry.Length);
            if (dir) { Directory.CreateDirectory(target); continue; }
            bool executable = entry.Mode.HasFlag(UnixFileMode.UserExecute);
            await Write(target,entry.DataStream,entry.Length,executable,cancel);
        }
    }

    internal async Task Validate(CancellationToken cancel)
    {
        if (total != item.ExpandedBytes) throw new InvalidDataException("解压后大小不符。");
        using var tree = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var (path,length) in files)
        {
            cancel.ThrowIfCancellationRequested();
            using var stream = File.OpenRead(Path.Combine(Root,path));
            if (stream.Length != length) throw new InvalidDataException("落盘文件大小不符。");
            string hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream,cancel));
            tree.AppendData(Encoding.UTF8.GetBytes(hash + "  " + path + "\n"));
        }
        if (Convert.ToHexStringLower(tree.GetHashAndReset()) != item.TreeSha256)
            throw new InvalidDataException("落盘文件清单摘要不符。");
        PortableRuntime.Validate(Root,item.Rid,item.Version,item.IsDesktop);
        cancel.ThrowIfCancellationRequested();
    }
}
