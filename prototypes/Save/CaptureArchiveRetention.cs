using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace FlyPin.Desktop;

internal static class CaptureArchiveRetention
{
    private const int Limit = 8192;
    private static readonly object Gate = new();

    // No paths from this file are ever passed to filesystem operations.
    // Even an entry copied from another folder is bound to the original
    // name, file identity, timestamps and contents by its fingerprint.
    private sealed record Entry(string Group, string Name, long Modified, string Fingerprint);
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    internal static void Record(string dataFolder, string savedPath, int keepDays)
    {
        if (keepDays <= 0) return;
        long cutoff = DateTime.UtcNow.AddDays(-keepDays).Ticks;
        var saved = new FileInfo(savedPath);
        var directory = saved.Directory ?? throw new IOException("没有可用的留存目录。");
        string extension = saved.Extension.ToLowerInvariant();
        if (extension is not (".png" or ".jpg" or ".jpeg" or ".bmp" or ".tif" or ".tiff" or ".gif" or ".webp"))
            throw new IOException("无法为此图像格式登记留存。");
        string group = Hash(directory.FullName + "\0" + extension);
        lock (Gate)
        {
            CheckDirectories(directory.FullName);
            var current = Inspect(saved, group, null) ?? throw new IOException("留存图片已移动或包含链接。");
            string store = Path.GetFullPath(Path.Combine(dataFolder, "capture-retention"));
            CheckDirectories(store);
            Directory.CreateDirectory(store);
            CheckDirectories(store);
            string index = Path.Combine(store, "index-v1.json");
            string lease = Path.Combine(store, "index.lock");
            CheckLink(new FileInfo(lease));
            using var held = new FileStream(lease, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            CheckLink(new FileInfo(index));
            var entries = Load(index);
            entries.RemoveAll(e => e.Name == current.Name);
            entries.Add(current);
            var due = entries.Where(e => e.Group == group && e.Modified < cutoff && e.Name != current.Name)
                .ToDictionary(e => e.Name, StringComparer.Ordinal);
            if (due.Count != 0)
            {
                foreach (var file in directory.EnumerateFiles())
                {
                    if (!file.Extension.Equals(extension, StringComparison.OrdinalIgnoreCase) ||
                        file.FullName.Equals(saved.FullName, StringComparison.OrdinalIgnoreCase) ||
                        !due.TryGetValue(Hash(file.FullName), out var previous) ||
                        file.LastWriteTimeUtc.Ticks != previous.Modified) continue;
                    CheckDirectories(directory.FullName);
                    try { Inspect(file, group, previous); }
                    catch (FileNotFoundException) { } // Already removed by the user.
                }
                // Forget missing, renamed or changed files, even if later restored.
                entries.RemoveAll(e => due.ContainsKey(e.Name));
            }
            // Dropping an old record at the cap never deletes its image.
            if (entries.Count > Limit) entries.RemoveRange(0, entries.Count - Limit);
            CheckDirectories(store);
            Write(index, entries);
        }
    }

    private static List<Entry> Load(string index)
    {
        if (!File.Exists(index)) return [];
        using var file = File.OpenRead(index);
        if (file.Length is <= 0 or > 4 * 1024 * 1024) throw new IOException("留存清单大小异常。");
        var entries = JsonSerializer.Deserialize<List<Entry>>(file);
        static bool Valid(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitUpper);
        if (entries == null || entries.Count > Limit || entries.Any(e => e == null || !Valid(e.Name) ||
                !Valid(e.Group) || !Valid(e.Fingerprint) || e.Modified <= 0 || e.Modified > DateTime.MaxValue.Ticks) ||
            entries.Select(e => e.Name).Distinct(StringComparer.Ordinal).Count() != entries.Count)
            throw new IOException("留存清单异常，未清理图片。");
        return entries;
    }

    private static void Write(string index, List<Entry> entries)
    {
        string temp = index + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(output, entries);
            output.Flush(true);
        }
        CheckLink(new FileInfo(index));
        File.Move(temp, index, true);
    }

    private static bool Linked(FileSystemInfo item) =>
        (item.Exists && (item.Attributes & FileAttributes.ReparsePoint) != 0) || item.LinkTarget != null;

    private static void CheckLink(FileSystemInfo item)
    {
        if (Linked(item)) throw new IOException("留存清理不支持链接文件或链接目录。");
    }

    private static void CheckDirectories(string path)
    {
        for (DirectoryInfo? parent = new(path); parent != null; parent = parent.Parent) CheckLink(parent);
    }

    private static Entry? Inspect(FileInfo item, string group, Entry? previous)
    {
        item.Refresh();
        if (!item.Exists || Linked(item) || item.IsReadOnly) return null;
        using var file = OperatingSystem.IsWindows() ? WindowsPartial.Open(item.FullName) : OpenUnix(item.FullName);
        var handle = file.SafeFileHandle;
        if ((File.GetAttributes(handle) & (FileAttributes.ReparsePoint | FileAttributes.ReadOnly |
            FileAttributes.Directory | FileAttributes.Device)) != 0) return null;
        string? identity = Identity(file);
        if (identity == null) return null;
        long modified = File.GetLastWriteTimeUtc(handle).Ticks;
        if (previous != null && previous.Modified != modified) return null;
        string name = Hash(item.FullName);
        string content = Convert.ToHexString(SHA256.HashData(file));
        var record = new Entry(group, name, modified, Hash(FormattableString.Invariant(
            $"{group}:{name}:{identity}:{modified}:{file.Length}:{content}")));
        if (Identity(file) != identity || File.GetLastWriteTimeUtc(handle).Ticks != modified) return null;
        if (previous != record) return record;
        if (OperatingSystem.IsWindows())
        {
            // Exclusive handle from the initial ID check through disposition.
            if (!WindowsPartial.DeleteOnClose(file)) throw new IOException("旧留存图片不可清理。");
        }
        else
        {
            CheckDirectories(item.DirectoryName!);
            using var current = OpenUnix(item.FullName);
            if (Identity(current) == identity) File.Delete(item.FullName);
        }
        return record;
    }

    // Native identity distinguishes same-byte replacements with copied dates.
    // The change timestamp also catches edits followed by a backdated mtime.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct WinInfo
    {
        [FieldOffset(16)] public uint Links;       // FILE_STANDARD_INFO
        [FieldOffset(24)] public long ChangeTime;  // FILE_BASIC_INFO
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, out WinInfo info, int size);

    // The shipped Unix targets are Linux x64 and Darwin x64/arm64.
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct Stat
    {
        [FieldOffset(0)] public ulong Device;
        [FieldOffset(8)] public ulong Inode;
        [FieldOffset(16)] public ulong LinuxLinks;
        [FieldOffset(24)] public uint LinuxMode;
        [FieldOffset(104)] public long LinuxChange;
        [FieldOffset(112)] public long LinuxNanos;
        [FieldOffset(4)] public ushort MacMode;
        [FieldOffset(6)] public ushort MacLinks;
        [FieldOffset(64)] public long MacChange;
        [FieldOffset(72)] public long MacNanos;
    }

    [DllImport("libc", EntryPoint = "fstat")]
    private static extern int FileStat(SafeFileHandle handle, out Stat result);
    [DllImport("libc", EntryPoint = "fstat$INODE64")]
    private static extern int MacIntelStat(SafeFileHandle handle, out Stat result);
    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int OpenRead(string path, int flags);

    private static FileStream OpenUnix(string path)
    {
        // O_RDONLY | O_NOFOLLOW | O_NONBLOCK | O_CLOEXEC
        int fd = OpenRead(path, OperatingSystem.IsMacOS() ? 0x1000104 : 0xA0800);
        if (fd < 0)
        {
            if (Marshal.GetLastPInvokeError() == 2) throw new FileNotFoundException();
            throw new IOException("无法安全打开留存图片。");
        }
        var handle = new SafeFileHandle(fd, true);
        try { return new FileStream(handle, FileAccess.Read); }
        catch { handle.Dispose(); throw; }
    }

    private static string? Identity(FileStream file)
    {
        var handle = file.SafeFileHandle;
        if (OperatingSystem.IsWindows())
        {
            if (!GetFileInformationByHandleEx(handle, 1, out var standard, 24) || standard.Links != 1 ||
                !GetFileInformationByHandleEx(handle, 0, out var basic, 40) ||
                WindowsPartial.Identity(file) is not string id) return null;
            return $"{id}:{basic.ChangeTime:X16}";
        }
        bool mac = OperatingSystem.IsMacOS();
        bool intel = RuntimeInformation.ProcessArchitecture == Architecture.X64;
        if (!mac && !(OperatingSystem.IsLinux() && intel)) return null;
        Stat info;
        int result = mac && intel ? MacIntelStat(handle, out info) : FileStat(handle, out info);
        if (result != 0 || info.Inode == 0 || (mac ? info.MacLinks : info.LinuxLinks) != 1 ||
            ((mac ? info.MacMode : info.LinuxMode) & 0xF000) != 0x8000) return null;
        return mac ? $"{(uint)info.Device:X8}:{info.Inode:X16}:{info.MacChange:X16}:{info.MacNanos:X16}"
            : $"{info.Device:X16}:{info.Inode:X16}:{info.LinuxChange:X16}:{info.LinuxNanos:X16}";
    }
}
