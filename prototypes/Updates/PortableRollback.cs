using System.Security.Cryptography;
using System.Text;

namespace FlyPin.Updates;

public sealed partial class PortableSwitch
{
    private const string BackupHash=".flypin-backup.sha256";

    // A local consistency check, independent of the downloaded package signature.
    internal static string Fingerprint(string root,CancellationToken cancel)
    {
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var dirs=new Stack<string>();
        dirs.Push(root);
        while (dirs.TryPop(out var dir))
        {
            NoLink(dir);
            foreach (string entry in Directory.EnumerateFileSystemEntries(dir).Order(StringComparer.Ordinal))
            {
                cancel.ThrowIfCancellationRequested();
                NoLink(entry);
                bool folder=Directory.Exists(entry);
                string relative=Path.GetRelativePath(root,entry);
                hash.AppendData(Encoding.UTF8.GetBytes((folder?"D":"F")+relative+"\0"));
                if (!OperatingSystem.IsWindows())
                    hash.AppendData(BitConverter.GetBytes((int)File.GetUnixFileMode(entry)));
                if (folder) dirs.Push(entry);
                else
                {
                    using var file=File.OpenRead(entry);
                    hash.AppendData(SHA256.HashData(file));
                }
            }
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static string ReadRecord(string path,int length)
    {
        NoLink(path);
        if (new FileInfo(path).Length!=length) throw new InvalidDataException("备份记录长度异常。");
        return File.ReadAllText(path);
    }

    private void VerifyBackup(string current,string old,string id,CancellationToken cancel=default)
    {
        NoLink(current);
        NoLink(old);
        RequirePortable(current);
        RequirePortable(old);
        if (OperatingSystem.IsWindows() && DesktopLauncher(current)!=DesktopLauncher(old))
            throw new InvalidDataException("备份与当前 Windows 客户端类型不匹配。");
        if (ReadRecord(Path.Combine(current,Marker),32)!=id ||
            ReadRecord(prefix+id+".committed",32)!=id ||
            ReadRecord(Path.Combine(current,BackupHash),64)!=Fingerprint(old,cancel))
            throw new InvalidDataException("备份或更新记录已变化，已保留两个版本。");
    }

    private string Latest()
    {
        if (File.Exists(Pending)) throw new IOException("请先恢复上次操作。");
        NoLink(live);
        if (!File.Exists(Path.Combine(live,Marker)) || !File.Exists(Path.Combine(live,BackupHash)))
            throw new InvalidOperationException("当前版本没有可核验的升级备份。");
        string id=ReadRecord(Path.Combine(live,Marker),32);
        if (!Guid.TryParseExact(id,"N",out var token) || token.ToString("N")!=id)
            throw new InvalidDataException("当前版本标记无效。");
        return id;
    }

    public string InspectBackup(CancellationToken cancel=default,bool forRestart=false)
    {
        using var lease=Lock();
        string id=Latest();
        VerifyBackup(live,prefix+id+".old",id,cancel);
        if (forRestart) CheckVolume(new Stack<string>(new[]{prefix+id+".old"}),Reserve,cancel);
        return id;
    }

    // Only undo the installation the user just inspected. Keep the entire newer
    // tree, including data that may be unreadable by the older application.
    public string Rollback(string expected)
    {
        using var lease=Lock();
        string id=Latest();
        if (id!=expected) throw new InvalidOperationException("当前版本已变化，请重新检查备份。");
        string newer=prefix+id+".newer";
        if (Path.Exists(newer) || Path.Exists(prefix+id+".reverted"))
            throw new IOException("回退目标已存在，已保留所有目录。");
        VerifyBackup(live,prefix+id+".old",id);
        Record(prefix+id+".new",id,Pending);
        Checkpoint?.Invoke("rollback-pending");
        Restore(verifiedRollback:true);
        return newer;
    }
}
