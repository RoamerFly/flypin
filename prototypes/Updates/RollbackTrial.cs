namespace FlyPin.Updates;

public sealed partial class PortableSwitch
{
    // Start a private copy so even a failed startup that migrates settings
    // cannot alter either the original backup or the newer user's files.
    public async Task<string> TryRollbackAsync(string expected,Func<string,CancellationToken,Task<bool>> ready,
        CancellationToken cancel,Func<Task> stop)
    {
        using var lease=Lock();
        string id=Latest();
        if (id!=expected) throw new InvalidOperationException("当前版本已变化，请重新检查备份。");
        string old=prefix+id+".old", newer=prefix+id+".newer";
        if (Path.Exists(newer) || Path.Exists(prefix+id+".reverted"))
            throw new IOException("回退目标已存在，已保留所有目录。");
        VerifyBackup(live,old,id,cancel);
        CheckVolume(new Stack<string>(new[]{old}),Reserve,cancel);
        string nonce=Guid.NewGuid().ToString("N"), trial=prefix+nonce+".trial";
        string record=id+":"+nonce;
        if (Path.Exists(trial)) throw new IOException("试运行目录已存在。");
        Record(prefix+nonce+".new",record,Pending);
        try
        {
            await Snapshot(old,trial,cancel,true);
            VerifyBackup(live,trial,id,cancel);
            Record(Path.Combine(trial,".flypin-trial-"+nonce),nonce);
            Checkpoint?.Invoke("trial-prepared");
            Rename(live,newer);
            Checkpoint?.Invoke("trial-saved");
            Rename(trial,live);
            Checkpoint?.Invoke("trial-starting");
            if (!await ready(live,cancel)) throw new IOException("旧版未确认启动。");
            cancel.ThrowIfCancellationRequested();
            Checkpoint?.Invoke("trial-ready");
            File.Move(Pending,prefix+id+".reverted");
        }
        catch
        {
            await stop();
            AbortRollback(record);
            throw;
        }
        // Once committed, failure to remove the small marker cannot undo startup.
        try { File.Delete(Path.Combine(live,".flypin-trial-"+nonce)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return newer;
    }

    private bool AbortRollback(string record)
    {
        if (record.Length!=65 || record[32]!=':' || !Guid.TryParseExact(record[..32],"N",out var token) ||
            !Guid.TryParseExact(record[33..],"N",out var attempt))
            throw new InvalidDataException("回退记录损坏，已保留所有目录。");
        string id=token.ToString("N"), nonce=attempt.ToString("N");
        string newer=prefix+id+".newer", trial=prefix+nonce+".trial";
        string source=Directory.Exists(newer) ? newer : live;
        NoLink(source);
        RequirePortable(source);
        if (ReadRecord(Path.Combine(source,Marker),32)!=id || ReadRecord(prefix+id+".committed",32)!=id)
            throw new IOException("新版标记不匹配，已保留所有目录。");
        if (source==newer)
        {
            if (Directory.Exists(live))
            {
                NoLink(live);
                if (ReadRecord(Path.Combine(live,".flypin-trial-"+nonce),32)!=nonce)
                    throw new IOException("试运行目录已变化。");
                Rename(live,trial);
                Checkpoint?.Invoke("trial-rejected");
            }
            Rename(newer,live);
            Checkpoint?.Invoke("trial-resumed");
        }
        if (Directory.Exists(trial))
        {
            NoLink(trial);
            Rename(trial,prefix+nonce+".unconfirmed");
        }
        File.Move(Pending,prefix+nonce+".cancelled");
        return true;
    }
}
