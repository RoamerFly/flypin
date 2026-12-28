using System.Diagnostics;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.InteropServices;
using FlyPin.Desktop;
using FlyPin.Updates;

internal static partial class Program
{
    private static async Task CheckAppleTool(CancellationToken cancel,string tool,params string[] args)
    {
        var info=new ProcessStartInfo(tool){UseShellExecute=false};
        foreach (string arg in args) info.ArgumentList.Add(arg);
        using var process=Process.Start(info) ?? throw new IOException("无法检查应用签名。");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill();
            cancel.ThrowIfCancellationRequested();
            throw new IOException("应用签名检查超时。");
        }
        if (process.ExitCode!=0) throw new InvalidDataException("应用签名或系统信任检查未通过。");
    }

    private static string TrustedMacTeam()
    {
        string? team=Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>()
            .SingleOrDefault(a=>a.Key=="FlyPinTeam")?.Value;
        if (team is not {Length:10} || !team.All(c=>char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c)))
            throw new InvalidOperationException("更新宿主未配置可信的 Apple 开发团队。");
        return team;
    }

    private static async Task<Version> VerifyMac(string app,string rid,CancellationToken cancel=default)
    {
        string team=TrustedMacTeam();
        string requirement="identifier \"app.flypin.desktop\" and anchor apple generic and " +
            "certificate leaf[subject.OU] = \""+team+"\" and certificate leaf[field.1.2.840.113635.100.6.1.13] exists";
        await CheckAppleTool(cancel,"/usr/bin/codesign","--verify","--deep","--strict","--all-architectures",app);
        // The application identifier applies to the outer bundle, not its nested helpers.
        await CheckAppleTool(cancel,"/usr/bin/codesign","--verify","--strict","-R="+requirement,app);
        await CheckAppleTool(cancel,"/usr/sbin/spctl","--assess","--type","execute",app);
        var version=MacBundle.Inspect(app,rid);
        MacBundle.CheckExecutables(app,rid);
        return version;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    private static async Task<int> ForwardMacLaunch(string rid,string profile,string[]? documents)
    {
        // A standalone .app and a managed .app share the profile address.
        // Only activate the running executable of this verified installation.
        string journal=Path.Combine(profile,".bundle-pending");
        if (Path.Exists(journal))
            throw new IOException("更新尚未完成，请退出 FlyPin 后通过启动器恢复。");
        RequireLauncher();
        await VerifyMac(Live,rid);
        using var editor=DesktopActivation.ConnectExisting("profile:"+Path.Combine(profile,"data"));
        if (editor==null || Path.Exists(journal) || !EditorRunning())
            throw new IOException("当前 FlyPin 正在启动、更新或退出，请稍后重试。");
        return await SendLaunch(editor,documents);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    private static async Task<int> MacMain(string[] args)
    {
        bool launch=args.Length==0 || args[0]=="--launch" || !args[0].StartsWith("--",StringComparison.Ordinal);
        if (new DirectoryInfo(AppContext.BaseDirectory).Name!="host" ||
            !launch && args is not (["--recover"] or ["--apply"] or ["--verify"] or ["--backup"] or ["--rollback",_] or ["--client",_,_] or ["--client-rollback",_,_]))
            throw new ArgumentException("在 host 目录中运行 --launch、--recover、--verify、--apply、--backup 或 --rollback ID。");
        string[]? documents=launch ? LaunchDocuments(args) : null;
        string rid=RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.Arm64=>"osx-arm64", Architecture.X64=>"osx-x64",
            _=>throw new PlatformNotSupportedException()
        };
        using var host=Lease(Path.Combine(Parent,".FlyPin.host-lock"));
        string profile=BundleSwitch.UserProfileRoot;
        var updater=new BundleSwitch(Live,profile);
        if (args is ["--client",var pid,var stamp]) return await MacClient(updater,rid,pid,stamp,false);
        if (args is ["--client-rollback",var owner,var identity]) return await MacClient(updater,rid,owner,identity,true);
        if (launch)
        {
            if (EditorRunning()) return await ForwardMacLaunch(rid,profile,documents);
        }
        else CheckLegacyOwner();
        bool recovered=updater.Recover();
        if (recovered) Console.WriteLine("已恢复上一版应用和用户资料。");
        if (args is ["--recover"]) return 0;
        var installed=await VerifyMac(Live,rid);
        if (launch)
        {
            using var current=Launch(null,documents:documents);
            return 0;
        }
        if (recovered) return 3;
        if (args is ["--backup"])
        {
            var backups=updater.Backups(default).ToArray();
            if (backups.Length==0) Console.WriteLine("没有匹配当前应用的备份。");
            foreach (var id in backups) Console.WriteLine("回退至对应应用及资料副本请运行 FlyPin.Host --rollback "+id);
            return 0;
        }
        if (args is ["--rollback",var backup])
        {
            async Task VerifyPrevious(string candidate)
            {
                if (await VerifyMac(candidate,rid)>=installed)
                    throw new InvalidDataException("回退目标必须是更早版本。");
                CheckLegacyOwner();
            }
            return await StartMacUpdate((ready,stop)=>updater.RollbackAsync(backup,VerifyPrevious,ready,stop,default),true);
        }
        var catalog=Catalog();
        var item=catalog.Select(rid,"zip",installed);
        if (item.Action!=UpdateAction.Stage)
        {
            Console.WriteLine(item.Action);
            return item.Action==UpdateAction.Current ? 0 : 4;
        }
        using (var staging=updater.BeginStage())
        {
            var (app,expected)=await PrepareMac(staging,item,catalog.Version,rid,default);
            if (args is ["--verify"])
            {
                Console.WriteLine("已核验 "+rid+" "+catalog.Version);
                return 0;
            }
            CheckLegacyOwner();
            return await StartMacUpdate((ready,stop)=>updater.ApplyAsync(expected,ready,stop,default,app),false);
        }
    }

    private static async Task<(string,string)> PrepareMac(BundleStage staging,PackageCatalog.Selection item,
        Version version,string rid,CancellationToken cancel)
    {
        using var source=File.OpenRead(Path.Combine(Input,item.Asset));
        using var transfer=await PackageTransfer.StageAsync(item,source,Parent,null,cancel);
        string app=await transfer.ExtractMacAsync(staging,cancel);
        string expected=MacBundle.Fingerprint(app,cancel);
        if (await VerifyMac(app,rid,cancel)!=version || MacBundle.Fingerprint(app,cancel)!=expected)
            throw new InvalidDataException("更新包版本不符或验证期间内容已变化。");
        return (app,expected);
    }

    private static async Task<int> MacClient(BundleSwitch updater,string rid,string pid,string stamp,bool rollback)
    {
        BundleStage? stage=null;
        string? backup=null,app=null,expected=null;
        Version? installed=null,target=null;
        bool exited=false;
        try
        {
            await WaitOwner(pid,stamp,previous=>ClientConsent.Request(previous,async cancel=>
            {
                installed=await VerifyMac(Live,rid,cancel);
                if (rollback)
                {
                    (backup,target)=await updater.PreviewRollbackAsync((path,ct)=>VerifyMac(path,rid,ct),cancel);
                    if (target>=installed) throw new InvalidDataException("回退目标必须是更早版本。");
                    return ("BACKUP "+backup+" "+target,"ROLLBACK "+backup);
                }
                var catalog=Catalog();
                var item=catalog.Select(rid,"zip",installed);
                if (item.Action!=UpdateAction.Stage)
                    throw new InvalidOperationException(item.Action==UpdateAction.Current
                        ? "已是当前版本。" : "请下载完整安装包迁移。");
                stage=updater.BeginStage();
                target=catalog.Version;
                (app,expected)=await PrepareMac(stage,item,target,rid,cancel);
                return ("READY "+target,"APPLY");
            },Console.In,Console.Out));
            exited=true;
            CheckLegacyOwner();
            if (await VerifyMac(Live,rid)!=installed) throw new InvalidDataException("当前应用版本已改变。");
            if (rollback)
            {
                async Task VerifyPrevious(string candidate)
                {
                    if (await VerifyMac(candidate,rid)!=target) throw new InvalidDataException("旧版与确认版本不符。");
                    CheckLegacyOwner();
                }
                return await StartMacUpdate((ready,stop)=>updater.RollbackAsync(backup!,VerifyPrevious,ready,stop,default),true);
            }
            if (await VerifyMac(app!,rid)!=target) throw new InvalidDataException("候选版本已改变。");
            return await StartMacUpdate((ready,stop)=>updater.ApplyAsync(expected!,ready,stop,default,app!),false);
        }
        catch (Exception error)
        {
            if (!exited)
            {
                string message=error switch
                {
                    InvalidDataException or InvalidOperationException or PortableSpaceException=>error.Message,
                    TimeoutException or OperationCanceledException=>"更新检查已取消或超时。",
                    _=>rollback ? "无法验证旧版，请检查备份和磁盘空间。" : "无法验证更新，请检查更新清单、完整包和磁盘空间。"
                };
                Console.WriteLine("ERROR "+message.Replace('\r',' ').Replace('\n',' '));
            }
            else
            {
                stage?.Dispose();
                CheckLegacyOwner();
                updater.Recover();
                if (await VerifyMac(Live,rid)==installed)
                {
                    using var fallback=Launch(null,true,rollback);
                }
            }
            return 1;
        }
        finally { stage?.Dispose(); }
    }

    private static async Task<int> StartMacUpdate(Func<Func<string,CancellationToken,Task<bool>>,Func<Task>,Task<string>> change,bool rollback)
    {
        NamedPipeServerStream? pipe=null;
        Process? child=null;
        async Task Stop()
        {
            if (child==null || child.HasExited) return;
            child.Kill(true);
            await child.WaitForExitAsync();
        }
        async Task<bool> Ready(string id,CancellationToken cancel)
        {
            pipe=new NamedPipeServerStream("flypin-ready-"+id,PipeDirection.InOut,1,
                PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
            child=Launch(id,rollback:rollback);
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(TimeSpan.FromSeconds(25));
            child.EnableRaisingEvents=true;
            void Exit(object? s,EventArgs e) { try { timeout.Cancel(); } catch (ObjectDisposedException) { } }
            child.Exited+=Exit;
            try
            {
                if (child.HasExited) return false;
                await pipe.WaitForConnectionAsync(timeout.Token);
                byte[] pid=new byte[4];
                await pipe.ReadExactlyAsync(pid,timeout.Token);
                if (BitConverter.ToInt32(pid)!=child.Id) return false;
                await Task.Delay(300,timeout.Token);
                return !child.HasExited;
            }
            finally { child.Exited-=Exit; }
        }
        try
        {
            string backup=await change(Ready,Stop);
            pipe!.WriteByte(1);
            pipe.Flush();
            Console.WriteLine((rollback ? "已回退，保留新版和新增资料。" : "已更新，保留原版和资料。")+" 备份编号 "+backup);
            return 0;
        }
        finally { child?.Dispose(); pipe?.Dispose(); }
    }
}
