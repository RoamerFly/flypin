using System.Security.Cryptography;
using System.Text;
using static FlyPin.Updates.PortableSwitch;

namespace FlyPin.Updates;

// The host verifies package and platform signatures before supplying the staged
// bundle fingerprint. Keep both generations on their respective volumes.
public sealed class BundleSwitch
{
    public static string UserProfileRoot => BundleProfile.UserRoot;
    private readonly string live, root, data, journal, location;
    internal Action<string>? Checkpoint { get; init; }

    internal Func<string,long> FreeBytes { get; init; } = Available;

    private void RequireSpace(string destination,string? source,CancellationToken cancel)
    {
        var dirs=new Stack<string>();
        if (source!=null) dirs.Push(source);
        long required=Estimate(dirs,Reserve,cancel);
        long available=FreeBytes(destination);
        if (available<required) throw new PortableSpaceException(required,available);
    }

    public BundleSwitch(string application,string profileRoot)
    {
        live=Path.TrimEndingDirectorySeparator(Path.GetFullPath(application));
        root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(profileRoot));
        if (Path.GetFileName(live)!="FlyPin.app" || Path.GetFileName(root)!="FlyPin" ||
            Within(live,root) || Within(root,live))
            throw new ArgumentException("应用与用户资料必须位于独立目录。");
        data=Path.Combine(root,"data");
        journal=BundleProfile.Journal(root);
        location=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(live)));
    }

    private static bool Within(string child,string parent) =>
        child.StartsWith(parent+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);

    private static string Inspect(string app,CancellationToken cancel)
    {
        NoLink(app);
        string bin=Path.Combine(app,"Contents","MacOS");
        if (!File.Exists(Path.Combine(app,"Contents","Info.plist")) ||
            !File.Exists(Path.Combine(bin,"FlyPin.Save")) ||
            Path.Exists(Path.Combine(bin,"env","data")) || Path.Exists(Path.Combine(bin,"env","temp")))
            throw new InvalidDataException("应用包缺少入口或包含本地用户资料。");
        return Fingerprint(app,cancel);
    }

    private string AppName(string id,string suffix) =>
        Path.Combine(Path.GetDirectoryName(live)!,".FlyPin-"+id+"."+suffix);
    private string ProfileName(string id,string suffix) => Path.Combine(root,"."+id+"."+suffix);

    public BundleStage BeginStage() => new(Path.GetDirectoryName(live)!,root,location);

    public bool Recover()
    {
        using var staging=BundleProfile.Lease(root,".bundle-staging");
        using var owner=BundleProfile.Lease(root,".bundle-owner");
        using var active=BundleProfile.Lease(root,".bundle-active");
        bool restored=Restore();
        BundleStage.Sweep(Path.GetDirectoryName(live)!,root,location);
        return restored;
    }

    private string[] ReadRecord(string path)
    {
        NoLink(path);
        if (new FileInfo(path).Length!=BundleProfile.RecordSize)
            throw new InvalidDataException("应用更新记录长度异常。");
        string[] parts=File.ReadAllText(path).Split(':');
        if (parts.Length!=5 || !Guid.TryParseExact(parts[0],"N",out _) ||
            parts[1]!=location || parts[4] is not ("0" or "1") ||
            parts.Skip(2).Take(2).Any(x=>x.Length!=64 || !x.All(char.IsAsciiHexDigit)))
            throw new InvalidDataException("更新记录与应用位置不符。");
        return parts;
    }

    private bool Restore()
    {
        if (!File.Exists(journal)) return false;
        var parts=ReadRecord(journal);
        string id=parts[0], backup=AppName(id,"old"), saved=ProfileName(id,"old");
        bool appMoved=Directory.Exists(backup), dataMoved=Directory.Exists(saved);
        if (Inspect(appMoved ? backup : live,default)!=parts[2] ||
            (appMoved && Directory.Exists(live) && Inspect(live,default)!=parts[3]))
            throw new IOException("应用包发生变化，已保留所有目录。");
        if (dataMoved) NoLink(saved);
        if (parts[4]=="1" && !dataMoved && !Directory.Exists(data))
            throw new IOException("找不到原用户资料。");
        if (Directory.Exists(data))
        {
            NoLink(data);
            string marker=Path.Combine(data,".trial-"+id);
            if (dataMoved || parts[4]=="0")
            {
                NoLink(marker);
                if (new FileInfo(marker).Length!=32 || File.ReadAllText(marker)!=id)
                    throw new IOException("用户目录发生变化，已保留所有资料。");
                Rename(data,ProfileName(id,"failed"));
                Checkpoint?.Invoke("data-rejected");
            }
            else if (Path.Exists(marker)) throw new IOException("旧资料备份缺失。");
        }
        if (dataMoved) Rename(saved,data);
        Checkpoint?.Invoke("data-restored");
        if (appMoved)
        {
            if (Directory.Exists(live)) Rename(live,AppName(id,"failed"));
            Checkpoint?.Invoke("app-rejected");
            Rename(backup,live);
        }
        Checkpoint?.Invoke("app-restored");
        string copy=ProfileName(id,"copy");
        if (Directory.Exists(copy))
        {
            NoLink(copy);
            Rename(copy,ProfileName(id,"interrupted"));
        }
        File.Move(journal,ProfileName(id,"reverted"));
        return true;
    }

    // List only generations associated with the current application. Validate
    // both retained trees again under the update leases before any trial.
    public IEnumerable<string> Backups(CancellationToken cancel)
    {
        string current=Inspect(live,cancel);
        foreach (string file in Directory.EnumerateFiles(root,".*.committed"))
        {
            cancel.ThrowIfCancellationRequested();
            string id=Path.GetFileNameWithoutExtension(file).TrimStart('.');
            if (!Guid.TryParseExact(id,"N",out _) || !File.Exists(ProfileName(id,"digest"))) continue;
            string[] record;
            try { record=ReadRecord(file); }
            catch (InvalidDataException) { continue; }
            if (record[0]==id && record[3]==current) yield return id;
        }
    }

    public Task<string> ApplyAsync(string expectedTree,Func<string,CancellationToken,Task<bool>> ready,
        Func<Task> stop,CancellationToken cancel,string? verifiedBundle=null) =>
        SwitchAsync(expectedTree,ready,stop,cancel,verifiedBundle,null,null);

    public async Task<string> RollbackAsync(string backup,Func<string,Task> verify,
        Func<string,CancellationToken,Task<bool>> ready,Func<Task> stop,CancellationToken cancel)
    {
        if (!Guid.TryParseExact(backup,"N",out _)) throw new InvalidDataException("备份标识无效。");
        using var stage=BeginStage();
        return await SwitchAsync("",ready,stop,cancel,stage.Application,backup,verify,stage);
    }

    public async Task<(string Id,Version Version)> PreviewRollbackAsync(
        Func<string,CancellationToken,Task<Version>> verify,CancellationToken cancel)
    {
        using var stage=BeginStage();
        using var owner=BundleProfile.Lease(root,".bundle-owner");
        if (Path.Exists(journal)) throw new IOException("请先恢复上次更新。");
        var choices=Backups(cancel).Take(2).ToArray();
        if (choices.Length!=1) throw new InvalidOperationException(choices.Length==0
            ? "没有匹配当前应用的旧版备份。" : "找到多份备份，请通过更新宿主指定回退编号。");
        string id=choices[0];
        var (expected,source,_)=await CopyBackup(id,Inspect(live,cancel),stage,cancel);
        RequireSpace(root,source,cancel);
        var version=await verify(stage.Application,cancel);
        if (Inspect(stage.Application,cancel)!=expected) throw new InvalidDataException("旧版副本已变化。");
        return (id,version);
    }

    private async Task<(string,string?,string)> CopyBackup(string backup,string before,BundleStage stage,CancellationToken cancel)
    {
        var saved=ReadRecord(ProfileName(backup,"committed"));
        if (saved[0]!=backup || saved[3]!=before) throw new InvalidDataException("备份与当前应用不符。");
        string original=AppName(backup,"old");
        string expectedTree=saved[2];
        if (Inspect(original,cancel)!=expectedTree) throw new InvalidDataException("原应用备份已改变。");
        string? source=saved[4]=="1" ? ProfileName(backup,"old") : null;
        string digest=ProfileName(backup,"digest");
        NoLink(digest);
        if (new FileInfo(digest).Length!=64) throw new InvalidDataException("资料校验记录损坏。");
        string savedDigest=File.ReadAllText(digest);
        if (savedDigest!=(source==null ? new string('0',64) : Fingerprint(source,cancel)))
            throw new InvalidDataException("原资料备份已改变。");
        RequireSpace(Path.GetDirectoryName(live)!,original,cancel);
        stage.PrepareCopy(original);
        await Snapshot(original,stage.Application,cancel,true);
        return (expectedTree,source,savedDigest);
    }

    private async Task<string> SwitchAsync(string expectedTree,Func<string,CancellationToken,Task<bool>> ready,
        Func<Task> stop,CancellationToken cancel,string? verifiedBundle,string? backup,Func<string,Task>? verify,BundleStage? stage=null)
    {
        using var owner=BundleProfile.Lease(root,".bundle-owner");
        using var active=BundleProfile.Lease(root,".bundle-active");
        if (Path.Exists(journal)) throw new IOException("请先恢复上次更新。");
        string next=verifiedBundle ?? Path.Combine(Path.GetDirectoryName(live)!,"FlyPin.next.app");
        if (verifiedBundle!=null && (Path.GetFileName(next)!="FlyPin.app" ||
            Directory.GetParent(next)?.Parent?.FullName!=Path.GetDirectoryName(live) ||
            !Directory.GetParent(next)!.Name.StartsWith(".flypin-stage-",StringComparison.Ordinal)))
            throw new IOException("候选应用不在同级暂存目录。");
        string before=Inspect(live,cancel);
        string? source=Directory.Exists(data) ? data : null;
        string? savedDigest=null;
        if (backup!=null)
        {
            (expectedTree,source,savedDigest)=await CopyBackup(backup,before,stage!,cancel);
            Checkpoint?.Invoke("staged");
            await verify!(next);
        }
        if (Inspect(next,cancel)!=expectedTree || before==expectedTree)
            throw new InvalidDataException("候选应用不匹配或没有变化。");
        bool existing=Directory.Exists(data);
        if (existing) NoLink(data);
        else if (Path.Exists(data)) throw new IOException("用户目录被文件占用。");
        // Recheck the profile volume after staging the application. The two
        // roots may share a device, or be on entirely different volumes.
        RequireSpace(root,source,cancel);
        string id=Guid.NewGuid().ToString("N"), copy=ProfileName(id,"copy");
        string record=string.Join(":",id,location,before,expectedTree,existing?"1":"0");
        Record(ProfileName(id,"new"),record,journal);
        bool started=false;
        try
        {
            Checkpoint?.Invoke("pending");
            string currentDigest=existing ? Fingerprint(data,cancel) : new string('0',64);
            Record(ProfileName(id,"digest"),currentDigest);
            if (source!=null)
            {
                await Snapshot(source,copy,cancel,true);
                if ((savedDigest ?? currentDigest)!=Fingerprint(copy,cancel))
                    throw new IOException("资料副本与原件不一致。");
            }
            else if (OperatingSystem.IsWindows()) Directory.CreateDirectory(copy);
            else Directory.CreateDirectory(copy,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
            Record(Path.Combine(copy,".trial-"+id),id);
            Checkpoint?.Invoke("copied");
            if (Inspect(next,cancel)!=expectedTree) throw new IOException("候选应用已变化。");
            if (existing!=Directory.Exists(data) || (existing && Fingerprint(data,cancel)!=currentDigest) ||
                Inspect(live,cancel)!=before) throw new IOException("切换前应用或资料已变化。");
            Rename(live,AppName(id,"old"));
            Checkpoint?.Invoke("app-saved");
            Rename(next,live);
            Checkpoint?.Invoke("app-active");
            if (existing) Rename(data,ProfileName(id,"old"));
            Checkpoint?.Invoke("data-saved");
            Rename(copy,data);
            Checkpoint?.Invoke("data-active");
            cancel.ThrowIfCancellationRequested();
            active.Dispose();
            started=true;
            if (!await ready(id,cancel)) throw new IOException("候选程序未确认启动。");
            cancel.ThrowIfCancellationRequested();
            try
            {
                using var missing=BundleProfile.Lease(root,".bundle-active");
                throw new InvalidOperationException("候选程序未持有资料锁。");
            }
            catch (IOException e) when ((e.HResult & 0xffff) is 11 or 32 or 35) { }
            Checkpoint?.Invoke("ready");
            File.Move(journal,ProfileName(id,backup==null ? "committed" : "rolled-back"));
        }
        catch
        {
            if (started)
            {
                await stop();
                using var stopped=BundleProfile.Lease(root,".bundle-active");
                Restore();
            }
            else Restore();
            throw;
        }
        try { File.Delete(Path.Combine(data,".trial-"+id)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return id;
    }
}
