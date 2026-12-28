namespace FlyPin.Updates;

// Run outside the installation after closing the application. Keep both old
// and rejected trees intact. Only the sibling directory names are switched.
public sealed partial class PortableSwitch
{
    private readonly string live;
    private readonly string prefix;
    private string Pending => prefix + "pending";
    private const string Marker = ".flypin-switch";
    internal Action<string>? Checkpoint { get; init; }

    public PortableSwitch(string installation)
    {
        var directory = new DirectoryInfo(installation);
        if (directory.Parent == null || !directory.Parent.Exists)
            throw new ArgumentException("需要独立的便携目录。",nameof(installation));
        live = Path.TrimEndingDirectorySeparator(directory.FullName);
        prefix = Path.Combine(directory.Parent.FullName,"." + directory.Name + ".flypin-");
    }

    internal static void NoLink(string path)
    {
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("便携更新不跟随链接 " + path);
    }

    // A custom NSIS destination can also be named "FlyPin". It must never
    // inherit portable leases or be renamed out from under its uninstaller.
    // A missing live tree is valid during interrupted-update recovery.
    public static void RequirePortable(string directory)
    {
        if (!OperatingSystem.IsWindows() || !Directory.Exists(directory)) return;
        NoLink(directory);
        foreach (var marker in new[] { ".flypin-desktop-install", "Uninstall.exe", ".flypin-install", ".flypin-install.lock" })
            if (Path.Exists(Path.Combine(directory,marker)))
                throw new InvalidDataException("此目录由安装程序管理，请使用安装包更新或修复。");
    }

    private static bool DesktopLauncher(string directory)
    {
        var exe=Path.Combine(directory,"FlyPin.exe");
        NoLink(exe);
        return PortableRuntime.IsWindowsDesktop(exe);
    }

    private FileStream Lock()
    {
        RequirePortable(live);
        string path = prefix+"lock";
        if (File.Exists(path)) NoLink(path);
        // Windows can signal process exit just before its final handle closes.
        for (int retry=0; ; retry++)
        {
            try { return new FileStream(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None); }
            catch (IOException error) when (OperatingSystem.IsWindows() &&
                (error.HResult & 0xffff)==32 && retry < 10)
            {
                Thread.Sleep(20);
            }
        }
    }

    internal static void Rename(string source,string destination)
    {
        for (int attempt=0; ; attempt++)
        {
            try { Directory.Move(source,destination); return; }
            catch (Exception error) when (OperatingSystem.IsWindows() &&
                error is IOException or UnauthorizedAccessException &&
                (error.HResult & 0xffff) is 5 or 32 or 33 && attempt<40 &&
                Directory.Exists(source) && !Directory.Exists(destination) && !File.Exists(destination))
            {
                Thread.Sleep(50);
            }
        }
    }

    internal static void Record(string path,string id,string? publishTo=null)
    {
        // A short write can leave an empty journal even before Pending exists.
        // Only clean up records created by this attempt, never a conflicting file.
        var file = new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        try
        {
            using (file)
            {
                file.Write(System.Text.Encoding.ASCII.GetBytes(id));
                file.Flush(true);
            }
            if (publishTo!=null) File.Move(path,publishTo);
        }
        catch
        {
            File.Delete(path);
            throw;
        }
    }

    public bool Recover()
    {
        using var lease = Lock();
        return Restore();
    }

    private bool Restore(bool verifiedRollback=false)
    {
        if (!File.Exists(Pending)) return false;
        NoLink(Pending);
        if (new FileInfo(Pending).Length==65) return AbortRollback(File.ReadAllText(Pending));
        if (new FileInfo(Pending).Length != 32 || !Guid.TryParseExact(File.ReadAllText(Pending),"N",out var token))
            throw new InvalidDataException("更新记录损坏，已保留所有目录。");
        string id = token.ToString("N"), old = prefix+id+".old";
        bool manual=File.Exists(prefix+id+".committed");
        string displaced=prefix+id+(manual?".newer":".failed");
        if (manual && !verifiedRollback)
        {
            // A previous run may have completed either directory rename.
            bool moved=Directory.Exists(displaced);
            if (!moved && !Directory.Exists(old)) throw new IOException("回退备份缺失。");
            VerifyBackup(moved ? displaced : live,Directory.Exists(old) ? old : live,id);
        }
        if (Directory.Exists(old))
        {
            NoLink(old);
            RequirePortable(old);
            if (Directory.Exists(live))
            {
                NoLink(live);
                var marker = Path.Combine(live,Marker);
                NoLink(marker);
                if (File.ReadAllText(marker) != id) throw new IOException("应用目录已变化，保留备份。");
                Rename(live,displaced);
                Checkpoint?.Invoke("rejected");
            }
            Rename(old,live);
            Checkpoint?.Invoke("restored");
        }
        if (!Directory.Exists(live) || (File.Exists(Path.Combine(live,Marker)) &&
            File.ReadAllText(Path.Combine(live,Marker)) == id))
            throw new IOException("找不到可恢复的旧版本。");
        string partial = Path.Combine(Path.GetDirectoryName(live)!,"unpack-"+id);
        if (Directory.Exists(partial))
        {
            NoLink(partial);
            Rename(partial,prefix+id+".interrupted");
        }
        File.Move(Pending,prefix+id+".reverted");
        return true;
    }

    internal static async Task Snapshot(string source,string target,CancellationToken cancel,bool preserveMode=false)
    {
        NoLink(source);
        Directory.CreateDirectory(target);
        foreach (string entry in Directory.EnumerateFileSystemEntries(source))
        {
            cancel.ThrowIfCancellationRequested();
            NoLink(entry);
            string copy = Path.Combine(target,Path.GetFileName(entry));
            if (Directory.Exists(entry))
            {
                await Snapshot(entry,copy,cancel,preserveMode);
                continue;
            }
            using var input = new FileStream(entry,FileMode.Open,FileAccess.Read,FileShare.Read);
            using (var output = new FileStream(copy,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                await input.CopyToAsync(output,cancel);
                output.Flush(true);
                if (output.Length != input.Length) throw new IOException("用户文件复制不完整。");
            }
            File.SetLastWriteTimeUtc(copy,File.GetLastWriteTimeUtc(entry));
            if (preserveMode && !OperatingSystem.IsWindows())
                File.SetUnixFileMode(copy,File.GetUnixFileMode(entry));
        }
        if (preserveMode && !OperatingSystem.IsWindows())
            File.SetUnixFileMode(target,File.GetUnixFileMode(source));
    }

    // The host reports success only after startup is confirmed. It must stop
    // any candidate process before reporting failure or throwing.
    public async Task<string> ApplyAsync(PackageTransfer transfer,Func<string,CancellationToken,Task<bool>> ready,
        CancellationToken cancel, Func<Task>? abortCandidate = null)
    {
        ArgumentNullException.ThrowIfNull(ready);
        using var lease = Lock();
        if (File.Exists(Pending)) throw new IOException("请先恢复中断的更新。");
        if (Path.GetDirectoryName(live) != transfer.StagingDirectory)
            throw new IOException("更新包必须暂存在便携目录的同级。");
        NoLink(live);
        NoLink(Path.Combine(live,"env"));
        cancel.ThrowIfCancellationRequested();
        if (OperatingSystem.IsWindows() && DesktopLauncher(live)!=transfer.IsDesktop)
            throw new InvalidDataException("更新包与当前 Windows 客户端类型不匹配。");

        RequireSpace(transfer.ExpandedBytes,cancel);
        var token = Guid.NewGuid();
        string id = token.ToString("N");
        string old = prefix+id+".old";
        string journal = prefix+id+".new";
        Record(journal,id,Pending);
        try
        {
            using var tree = await transfer.ExtractAsync(token,cancel,new FirstWrite(Checkpoint));
            NoLink(Path.Combine(live,tree.ProgramName));
            NoLink(tree.Root);
            Checkpoint?.Invoke("extracted");
            await tree.Recheck(cancel);
            RequireSpace(0,cancel);
            Checkpoint?.Invoke("copying-data");
            foreach (string folder in new[]{"data","temp"})
            {
                string source = Path.Combine(live,"env",folder);
                if (Directory.Exists(source))
                    await Snapshot(source,Path.Combine(tree.Root,"env",folder),cancel);
                else if (File.Exists(source)) throw new IOException("用户目录被文件占用。");
                Checkpoint?.Invoke("copied-"+folder);
            }
            cancel.ThrowIfCancellationRequested();
            Record(Path.Combine(tree.Root,BackupHash),Fingerprint(live,cancel));
            Record(Path.Combine(tree.Root,Marker),id);
            Checkpoint?.Invoke("prepared");
            Rename(live,old);
            Checkpoint?.Invoke("backup");
            tree.MoveTo(live);
            Checkpoint?.Invoke("activated");
            if (!await ready(live,cancel)) throw new IOException("新版本未确认启动。");
            cancel.ThrowIfCancellationRequested();
            Checkpoint?.Invoke("ready");
            File.Move(Pending,prefix+id+".committed");
        }
        catch
        {
            if (abortCandidate != null) await abortCandidate();
            Restore();
            throw;
        }
        Checkpoint?.Invoke("committed");
        return old;
    }

    private sealed class FirstWrite(Action<string>? callback) : IProgress<long>
    {
        private bool notified;
        public void Report(long value)
        {
            if (!notified) callback?.Invoke("extracting");
            notified=true;
        }
    }
}
