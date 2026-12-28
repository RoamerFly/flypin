namespace FlyPin.Updates;

public sealed class PortableSpaceException(long required,long available)
    : IOException($"便携更新空间不足，预计需要 {Math.Ceiling(required/1048576d):N0} MiB，当前可用 {available/1048576:N0} MiB。请释放空间后重试。")
{
    public long RequiredBytes { get; } = required;
    public long AvailableBytes { get; } = available;
}

public sealed partial class PortableSwitch
{
    internal const long Reserve = 64L * 1024 * 1024;
    internal Func<string,long> FreeBytes { get; init; } = Available;

    internal static long Available(string parent)
    {
        var comparison=OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var drive=DriveInfo.GetDrives().Where(d => parent.Equals(d.Name,comparison) ||
            parent.StartsWith(Path.EndsInDirectorySeparator(d.Name) ? d.Name : d.Name + Path.DirectorySeparatorChar,comparison))
            .MaxBy(d => d.Name.Length);
        return drive?.AvailableFreeSpace ?? throw new IOException("无法读取便携目录可用空间。");
    }

    // The incoming archive is already on disk. Count only the private staged
    // copy, one expanded tree at a time, and the data duplicated for rollback.
    public void CheckSpace(PackageCatalog.Selection target,CancellationToken cancel) =>
        RequireSpace(checked(target.Length + target.ExpandedBytes),cancel);

    private void RequireSpace(long remaining,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        NoLink(live);
        string env=Path.Combine(live,"env");
        NoLink(env);
        long bytes=checked(remaining+Reserve);
        var dirs=new Stack<string>();
        foreach (string folder in new[]{"data","temp"})
        {
            string source=Path.Combine(env,folder);
            if (Directory.Exists(source)) dirs.Push(source);
            else if (File.Exists(source)) throw new IOException("用户目录被文件占用。");
        }
        CheckVolume(dirs,bytes,cancel);
    }

    private void CheckVolume(Stack<string> dirs,long bytes,CancellationToken cancel)
    {
        bytes=Estimate(dirs,bytes,cancel);
        long available=FreeBytes(Path.GetDirectoryName(live)!);
        if (available<bytes) throw new PortableSpaceException(bytes,available);
    }

    internal static long Estimate(Stack<string> dirs,long bytes,CancellationToken cancel)
    {
        while (dirs.TryPop(out var dir))
        {
            cancel.ThrowIfCancellationRequested();
            NoLink(dir);
            bytes=checked(bytes+4096);
            foreach (var entry in new DirectoryInfo(dir).EnumerateFileSystemInfos())
            {
                cancel.ThrowIfCancellationRequested();
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("用户目录包含链接，无法估算更新空间。");
                if (entry is DirectoryInfo) dirs.Push(entry.FullName);
                else
                {
                    // Snapshot copies logical bytes, including holes in sparse clips.
                    long size=((FileInfo)entry).Length;
                    bytes=checked(bytes+((size+4095)/4096)*4096);
                }
            }
        }
        return bytes;
    }
}
