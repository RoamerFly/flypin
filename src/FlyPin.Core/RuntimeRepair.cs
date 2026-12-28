using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace FlyPin.Core;

// The installed manifest is authoritative. A repair package cannot add targets,
// choose a different architecture or replace the manifest itself.
public static partial class RuntimeRepair
{
    private const string ManifestName = "env/runtime-manifest.json";
    private sealed record Item(string Path, long Bytes, string Sha256);
    private sealed record Manifest(int Version, string Rid, Item[] Files);
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false, RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    private static readonly Regex Device = new(@"^(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³]) *(\.|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static string CurrentRid()
    {
        string os = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" :
            OperatingSystem.IsLinux() ? "linux" : throw new PlatformNotSupportedException();
        return RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => os + "-x64",
            Architecture.Arm64 when os == "osx" => "osx-arm64",
            _ => throw new PlatformNotSupportedException("此架构没有匹配的离线组件。")
        };
    }

    private static void CheckName(string path, bool resource)
    {
        string[] parts = path.Split('/');
        if (parts.Length > 32 || path.Length > 512 || !path.IsNormalized() ||
            parts.Any(p => p.Length is 0 or > 255 || p.EndsWith('.') || p.EndsWith(' ') ||
                p.Any(char.IsControl) || p.IndexOfAny(['\\', ':', '"', '*', '?', '|', '<', '>']) >= 0 || Device.IsMatch(p)) ||
            resource && (parts.Length < 3 || parts[0] != "env" || parts[1] is not ("bin" or "ocr" or "recorder")) ||
            parts.Length >= 2 && parts[0].Equals("env", StringComparison.OrdinalIgnoreCase) &&
                (parts[1].Equals("data", StringComparison.OrdinalIgnoreCase) ||
                 parts[1].Equals("temp", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("组件路径不受支持。");
    }

    private static Manifest ReadManifest(Stream input, long length)
    {
        if (length is <= 0 or > 8*1024*1024) throw new InvalidDataException("组件清单大小异常。");
        var bytes = new byte[(int)length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1) throw new InvalidDataException("组件清单长度不一致。");
        Manifest? spec;
        try { spec = JsonSerializer.Deserialize<Manifest>(bytes, Options); }
        catch (JsonException error) { throw new InvalidDataException("组件清单无法识别。", error); }
        if (spec is not { Version: 1, Files.Length: > 0 and <= 8192 } || spec.Rid != CurrentRid())
            throw new InvalidDataException("组件清单版本或架构不匹配。");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var item in spec.Files)
        {
            if (item is null || string.IsNullOrEmpty(item.Path) || !names.Add(item.Path) ||
                item.Bytes is <= 0 or > 2L*1024*1024*1024 || (total += item.Bytes) > 8L*1024*1024*1024 ||
                item.Sha256 is not { Length: 64 } || item.Sha256.Any(c => !char.IsAsciiHexDigitLower(c)))
                throw new InvalidDataException("组件清单存在重复或无效条目。");
            CheckName(item.Path, true);
        }
        Array.Sort(spec.Files, (a, b) => string.CompareOrdinal(a.Path, b.Path));
        return spec;
    }

    private static void CheckLink(string path)
    {
        var file = new FileInfo(path);
        if (file.LinkTarget != null || (file.Attributes != (FileAttributes)(-1) &&
            (file.Attributes & FileAttributes.ReparsePoint) != 0))
            throw new IOException("组件目录或文件不能是链接。");
    }

    // Check every ancestor before opening a file. Only commit may create directories.
    private static string Resolve(string root, string relative, bool create = false)
    {
        CheckLink(root);
        var parts = relative.Split('/');
        string path = root;
        for (int i = 0; i < parts.Length; i++)
        {
            path = Path.Combine(path, parts[i]);
            CheckLink(path);
            if (i == parts.Length - 1)
            {
                if (Directory.Exists(path)) throw new IOException("组件路径被同名目录占用。");
            }
            else if (!Directory.Exists(path))
            {
                if (File.Exists(path)) throw new IOException("组件目录被同名文件占用。");
                if (create) Directory.CreateDirectory(path);
            }
        }
        return path;
    }

    private static bool Executable(string path) => path is "env/bin/node" or "env/bin/ffmpeg" or
        "env/bin/wl-copy" or "env/bin/flypin-capture-guard" or "env/recorder/FlyPin.Recording" or "env/recorder/createdump" or
        "env/recorder/FlyPin.Capture" or "env/recorder/FlyPin.Microphone" or "env/recorder/FlyPin.Camera";

    private static bool Matches(Stream input, Item item, CancellationToken token, FileStream? copy = null)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[65536];
        long remaining = item.Bytes;
        while (remaining > 0)
        {
            token.ThrowIfCancellationRequested();
            int n = input.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
            if (n == 0) return false;
            hash.AppendData(buffer, 0, n);
            copy?.Write(buffer, 0, n);
            remaining -= n;
        }
        return input.ReadByte() == -1 && Convert.ToHexStringLower(hash.GetHashAndReset()) == item.Sha256;
    }

    private static bool Intact(string root, Item item, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var path = Resolve(root, item.Path);
        if (!File.Exists(path) || new FileInfo(path).Length != item.Bytes ||
            !OperatingSystem.IsWindows() && Executable(item.Path) &&
            (File.GetUnixFileMode(path) & UnixFileMode.UserExecute) == 0) return false;
        using var stream = File.OpenRead(path);
        return Matches(stream, item, token);
    }

    private static HashSet<string> Damaged(string root, Manifest spec, CancellationToken token)
    {
        var damaged = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in spec.Files)
            if (!Intact(root, item, token)) damaged.Add(item.Path);
        return damaged;
    }

    // Feature startup checks a small, ordered subset. Only validated manifest
    // entries can become paths on disk, even when a requested name is absent.
    public static string? FindDamagedComponents(string root, IEnumerable<string> names, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Manifest spec;
        try
        {
            root = Path.GetFullPath(root);
            using var input = File.OpenRead(Resolve(root, ManifestName));
            spec = ReadManifest(input, input.Length);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or NotSupportedException or ArgumentException) { return ManifestName; }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string name in names)
        {
            token.ThrowIfCancellationRequested();
            if (!seen.Add(name)) continue;
            var item = Array.Find(spec.Files, entry => entry.Path == name);
            if (item == null) return name;
            try { if (!Intact(root, item, token)) return item.Path; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return item.Path; }
        }
        return null;
    }

    public static string[] Scan(string root, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        root = Path.GetFullPath(root);
        using var manifest = File.OpenRead(Resolve(root, ManifestName));
        return Damaged(root, ReadManifest(manifest, manifest.Length), token).ToArray();
    }

    public static int Repair(string root, string zip, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        root = Path.GetFullPath(root);
        // A signed macOS bundle must be replaced as a whole. Scan remains read-only.
        if (OperatingSystem.IsMacOS())
            for (DirectoryInfo? dir = new(root); dir != null; dir = dir.Parent)
                if (dir.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase))
                    throw new IOException("请使用同版本完整应用替换 FlyPin.app，以保留应用签名。");
        using var manifest = File.Open(Resolve(root, ManifestName), FileMode.Open, FileAccess.Read, FileShare.None);
        var spec = ReadManifest(manifest, manifest.Length);
        var damaged = Damaged(root, spec, token);
        if (damaged.Count == 0) return 0;
        CheckLink(zip);
        using var package = ZipFile.OpenRead(zip);
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in package.Entries)
        {
            token.ThrowIfCancellationRequested();
            bool directory = entry.FullName.EndsWith('/');
            string path = directory ? entry.FullName[..^1] : entry.FullName;
            CheckName(path, false);
            int kind = (entry.ExternalAttributes >> 16) & 0xf000;
            if ((kind != 0 && kind != (directory ? 0x4000 : 0x8000)) ||
                (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0 ||
                !entries.TryAdd(path, entry) || entries.Count > 32768)
                throw new InvalidDataException("离线包包含链接、重复条目或特殊文件。");
        }
        if (!entries.TryGetValue(ManifestName, out var info) || info.FullName != ManifestName)
            throw new InvalidDataException("请选择同版本的完整离线 ZIP。");
        using (var source = info.Open())
            if (!ReadManifest(source, info.Length).Files.SequenceEqual(spec.Files))
                throw new InvalidDataException("离线包组件版本与本机不一致。");

        var stage = Path.Combine(root, "env", ".repair-" + Guid.NewGuid().ToString("N"));
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(stage);
        else Directory.CreateDirectory(stage, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        bool keepBackup = false;
        var staged = new List<(string Relative, string Temporary)>();
        var changed = new Stack<(string Target, string? Backup)>();
        try
        {
            foreach (var item in spec.Files)
            {
                token.ThrowIfCancellationRequested();
                if (!entries.TryGetValue(item.Path, out var entry) || entry.FullName != item.Path || entry.Length != item.Bytes)
                    throw new InvalidDataException("离线包组件缺失或大小不符。");
                using var source = entry.Open();
                string temp = Path.Combine(stage, staged.Count + ".new");
                using var output = damaged.Contains(item.Path)
                    ? File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None) : null;
                if (!Matches(source, item, token, output)) throw new InvalidDataException("离线包组件校验失败。");
                if (output == null) continue;
                output.Flush(true);
                if (!OperatingSystem.IsWindows() && Executable(item.Path))
                    File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                        UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                staged.Add((item.Path, temp));
            }

            // No live file is changed until every payload matches this installation.
            foreach (var (relative, temp) in staged)
            {
                token.ThrowIfCancellationRequested();
                string target = Resolve(root, relative, create: true);
                string? backup = null;
                if (File.Exists(target))
                {
                    backup = temp + ".old";
                    File.Replace(temp, target, backup);
                }
                else File.Move(temp, target);
                changed.Push((target, backup));
            }
            token.ThrowIfCancellationRequested();
            return changed.Count;
        }
        catch
        {
            while (changed.TryPop(out var item))
            {
                try
                {
                    if (item.Backup != null) File.Move(item.Backup, item.Target, true);
                    else File.Delete(item.Target);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { keepBackup = true; }
            }
            if (keepBackup) throw new IOException("无法完整撤销修复，请保留备份目录 " + stage);
            throw;
        }
        finally
        {
            if (!keepBackup) Directory.Delete(stage, true);
        }
    }
}
