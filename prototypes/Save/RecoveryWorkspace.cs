using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace FlyPin.Desktop;

// Called only while the original session.lock is held. A workspace is a
// disposable copy, never the original recording or an arbitrary sibling.
internal sealed class RecoveryWorkspace : IDisposable
{
    private const string Marker = ".flypin-recovery";
    private readonly DirectoryInfo directory;
    private readonly HashSet<string> copied;
    private readonly FileInfo? receipt;
    private readonly string? nonce;
    internal string Location => directory.FullName;

    private static bool Regular(FileSystemInfo item) =>
        (item.Attributes & FileAttributes.ReparsePoint) == 0 && item.LinkTarget == null;

    private static bool Generated(string name) => name is "session.lock" or "session.ffconcat"
        or "size.txt" or "format.txt" or "output.mp4" or "ink.ffconcat" ||
        Regex.IsMatch(name, @"\A(?:clip-[0-9]{6}-[0-9]{10}\.mkv|[0-9a-f]{32}\.(?:repair\.mkv|sync\.mkv|normalized\.mkv|mp4|tmp))\z");

    private static bool StorageFailure(Exception e) => e is IOException or UnauthorizedAccessException;

    internal RecoveryWorkspace(DirectoryInfo source, FileInfo[] inputs, CancellationToken token)
    {
        copied = inputs.Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
        var parent = source.Parent!.FullName;
        var id = Guid.NewGuid().ToString("N");
        directory = new DirectoryInfo(Path.Combine(parent, ".recover-" + id));
        var ledger = new DirectoryInfo(Path.Combine(Portable.Data, "recovery"));
        // Receipts never supply paths. Match source location, input names,
        // sizes and modification times before comparing copied bytes.
        var version = new StringBuilder(source.FullName);
        foreach (var file in inputs.OrderBy(f => f.Name, StringComparer.Ordinal))
            version.Append('\0').Append(file.Name).Append('\0').Append(file.Length)
                   .Append('\0').Append(file.LastWriteTimeUtc.Ticks);
        string prefix = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(version.ToString()))) + "-";
        try
        {
            ledger.Create();
            ledger.Refresh();
            if (Regular(ledger))
            {
                foreach (var old in ledger.GetFiles(prefix + "*.work"))
                {
                    token.ThrowIfCancellationRequested();
                    if (!old.Name.StartsWith(prefix, StringComparison.Ordinal) ||
                        !old.Name.EndsWith(".work", StringComparison.Ordinal)) continue;
                    string key = old.Name[prefix.Length..^5];
                    if (!Guid.TryParseExact(key, "N", out var parsed) || parsed.ToString("N") != key) continue;
                    try { Reclaim(new DirectoryInfo(Path.Combine(parent, ".recover-" + key)), old, inputs, token); }
                    catch (Exception e) when (StorageFailure(e)) { /* Busy or inaccessible. */ }
                }
                receipt = new FileInfo(Path.Combine(ledger.FullName, prefix + id + ".work"));
            }
        }
        catch (Exception e) when (StorageFailure(e)) { /* Read-only portable profile. */ }
        token.ThrowIfCancellationRequested();
        if (directory.Exists || directory.LinkTarget != null) throw new IOException("恢复工作目录已存在。");
        directory.Create();
        directory.Refresh();
        if (!Regular(directory)) throw new IOException("恢复工作目录无效。");
        if (receipt == null) return;
        try
        {
            string value = Guid.NewGuid().ToString("N");
            using (var record = receipt.Open(FileMode.CreateNew, FileAccess.Write, FileShare.None))
                record.Write(Encoding.ASCII.GetBytes(value));
            nonce = value;
            using var tag = File.Open(Path.Combine(Location, Marker), FileMode.CreateNew, FileAccess.Write, FileShare.None);
            tag.Write(Encoding.ASCII.GetBytes(value));
        }
        catch (Exception e) when (StorageFailure(e)) { /* Export is still usable without crash cleanup. */ }
    }

    private static string? ReadStamp(FileInfo file)
    {
        file.Refresh();
        if (!file.Exists || !Regular(file) || file.Length != 32) return null;
        string value = File.ReadAllText(file.FullName);
        return Guid.TryParseExact(value, "N", out _) ? value : null;
    }

    private static void Reclaim(DirectoryInfo dir, FileInfo record, FileInfo[] inputs, CancellationToken token)
    {
        if (!dir.Exists || !Regular(dir) || ReadStamp(record) is not string value ||
            ReadStamp(new FileInfo(Path.Combine(dir.FullName, Marker))) != value) return;
        var files = dir.GetFileSystemInfos();
        var names = inputs.ToDictionary(f => f.Name, StringComparer.Ordinal);
        // A completed output might still be the only finished export.
        if (files.Any(f => f.Name == "output.mp4" || f is not FileInfo || !Regular(f) ||
            !(f.Name == Marker || names.ContainsKey(f.Name) || Generated(f.Name)))) return;

        // A recorder may outlive a Unix editor. Never reclaim while it owns
        // the work lease, or if a copied input no longer matches the original.
        var lease = files.SingleOrDefault(f => f.Name == "session.lock") as FileInfo;
        using (var held = lease?.Open(FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            foreach (FileInfo file in files)
            {
                token.ThrowIfCancellationRequested();
                if (names.TryGetValue(file.Name, out var original) && !IsCopy(file, original, token)) return;
            }
            foreach (var file in files)
                if (file.Name != Marker && file.Name != "session.lock") file.Delete();
        }
        lease?.Delete();
        File.Delete(Path.Combine(dir.FullName, Marker));
        dir.Delete();
        record.Delete();
    }

    private static bool IsCopy(FileInfo copy, FileInfo original, CancellationToken token)
    {
        if (copy.Length > original.Length || !Regular(original)) return false;
        using var a = copy.OpenRead();
        using var b = original.OpenRead();
        byte[] x = new byte[65536], y = new byte[65536];
        int n;
        while ((n = a.Read(x)) > 0)
        {
            token.ThrowIfCancellationRequested();
            b.ReadExactly(y.AsSpan(0, n));
            if (!x.AsSpan(0, n).SequenceEqual(y.AsSpan(0, n))) return false;
        }
        return true;
    }

    public void Dispose()
    {
        directory.Refresh();
        if (!directory.Exists || !Regular(directory)) return;
        var files = directory.GetFileSystemInfos();
        if (files.Any(f => f is not FileInfo || !Regular(f) ||
            !(f.Name == Marker || copied.Contains(f.Name) || Generated(f.Name)))) return;
        foreach (var file in files) file.Delete();
        directory.Delete();
        if (receipt != null && nonce != null)
        {
            try { if (ReadStamp(receipt) == nonce) receipt.Delete(); }
            catch (Exception e) when (StorageFailure(e)) { }
        }
    }
}
