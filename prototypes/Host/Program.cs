using System.Diagnostics;
using System.IO.Pipes;
using System.Reflection;
using System.Security.Cryptography;
using FlyPin.Updates;

// host/FlyPin.Host stays outside the portable FlyPin/ tree throughout recovery.
// No package URLs, installation paths or public keys are accepted on the command line.
internal static partial class Program
{
    private static readonly bool Win = OperatingSystem.IsWindows();
    private static readonly string Parent = Directory.GetParent(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory))!.FullName;
    private static readonly string Live = Path.Combine(Parent,OperatingSystem.IsMacOS() ? "FlyPin.app" : "FlyPin");
    private static readonly string Exe = Path.Combine(Live,OperatingSystem.IsMacOS() ? "Contents/MacOS/FlyPin.Save" : Win ? "FlyPin.exe":"FlyPin.Save");
    private static readonly string Active = Path.Combine(Parent,".FlyPin.active");
    private static readonly string Input = Path.Combine(Parent,"incoming");

    private static FileStream Lease(string path)
    {
        if (File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("锁文件不能是链接。");
        return new FileStream(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
    }

    private static void RequireLauncher()
    {
        PortableSwitch.RequirePortable(Live);
        if (File.GetAttributes(Live).HasFlag(FileAttributes.ReparsePoint) ||
            File.GetAttributes(Exe).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("程序路径包含链接。");
    }

    private static Process Launch(string? token,bool failed=false,bool rollback=false,string[]? documents=null)
    {
        RequireLauncher();
        var start = new ProcessStartInfo(Exe) { UseShellExecute=false, WorkingDirectory=Live };
        if (documents != null)
        {
            if (Win && !PortableRuntime.IsWindowsDesktop(Exe))
                throw new InvalidDataException("此旧版不支持从启动器打开文件。");
            foreach (string path in documents) start.ArgumentList.Add(path);
        }
        if (OperatingSystem.IsMacOS()) start.Environment["FLYPIN_BUNDLE_HOST"]=Environment.ProcessPath!;
        start.Environment.Remove("FLYPIN_PORTABLE_READY");
        start.Environment.Remove("FLYPIN_PORTABLE_RESULT");
        start.Environment.Remove("FLYPIN_PORTABLE_OPERATION");
        if (failed) start.Environment["FLYPIN_PORTABLE_RESULT"]="failed";
        if (rollback) start.Environment["FLYPIN_PORTABLE_OPERATION"]="rollback";
        if (token != null) start.Environment["FLYPIN_PORTABLE_READY"]=token;
        return Process.Start(start) ?? throw new IOException("无法启动 FlyPin。");
    }

    // A Windows apphost is a native executable. Decide the product from the
    // launcher itself, never from an incoming asset or an unrelated sibling DLL.
    private static (Version Version, bool Desktop) Installed(string? directory=null)
    {
        string root=directory ?? Live;
        PortableSwitch.RequirePortable(root);
        string path=Path.Combine(root,OperatingSystem.IsMacOS() ? "Contents/MacOS/FlyPin.Save.dll" : "FlyPin.Save.dll");
        bool desktop=false;
        if (Win)
        {
            string launcher=Path.Combine(root,"FlyPin.exe");
            if (File.GetAttributes(launcher).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("程序路径包含链接。");
            desktop=PortableRuntime.IsWindowsDesktop(launcher);
            if (!desktop) path=launcher;
        }
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("程序版本文件不能是链接。");
        var assembly=AssemblyName.GetAssemblyName(path);
        if (desktop && assembly.Name!="FlyPin.Save")
            throw new InvalidDataException("桌面程序组件不匹配。");
        var version=assembly.Version ?? throw new InvalidDataException("程序版本缺失。");
        return (new Version(version.Major,version.Minor,version.Build),desktop);
    }

    private static long StartIdentity(Process process)
    {
        if (Win || OperatingSystem.IsMacOS()) return process.StartTime.ToUniversalTime().Ticks;
        // Linux field 22 is the kernel start tick. Converting it to UTC via
        // boot time loses precision and can vary between processes.
        string stat=File.ReadAllText($"/proc/{process.Id}/stat");
        return long.Parse(stat[(stat.LastIndexOf(')')+2)..].Split(' ')[19],System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task WaitOwner(string number,string ticks,Func<Process,Task>? prepare=null)
    {
        if (!int.TryParse(number,out int pid) || pid<=0 || !long.TryParse(ticks,out long time))
            throw new InvalidDataException("原进程标识无效。");
        using var previous = Process.GetProcessById(pid);
        if (StartIdentity(previous) != time ||
            !string.Equals(previous.MainModule?.FileName,Exe,Win ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InvalidDataException("原进程身份不符。");
        if (prepare!=null) await prepare(previous);
        else Console.WriteLine("Waiting for FlyPin "+pid);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await previous.WaitForExitAsync(timeout.Token);
    }

    private static void CheckLegacyOwner()
    {
        if (EditorRunning()) throw new IOException("当前目录的 FlyPin 仍在运行。");
    }

    private static bool EditorRunning()
    {
        // Older portable editors do not hold .FlyPin.active. Match only the
        // executable in this installation, including a second desktop session.
        var instances=Process.GetProcessesByName(Win ? "FlyPin" : "FlyPin.Save");
        try
        {
            foreach (var process in instances)
            {
                string? path;
                try { path=process.MainModule?.FileName; }
                catch (InvalidOperationException) { continue; }
                catch (System.ComponentModel.Win32Exception) when (process.HasExited) { continue; }
                if (string.Equals(path,Exe,Win ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                    return true;
            }
            return false;
        }
        finally { foreach (var process in instances) process.Dispose(); }
    }

    private static PackageCatalog Catalog()
    {
        using var key=RSA.Create();
        using var resource=Assembly.GetExecutingAssembly().GetManifestResourceStream("HostKey.xml")!;
        using var reader=new StreamReader(resource);
        key.FromXmlString(reader.ReadToEnd());
        using var file=File.OpenRead(Path.Combine(Input,"catalog.json"));
        if (file.Length is 0 or > PackageCatalog.CatalogLimit) throw new InvalidDataException("更新清单长度异常。");
        var data = new byte[file.Length];
        file.ReadExactly(data);
        return PackageCatalog.Read(data,key);
    }

    private static async Task<int> Client(string pid,string identity,bool rollback)
    {
        PackageTransfer? staged=null;
        PackageCatalog? manifest=null;
        string? backup=null;
        bool exited=false;
        try
        {
            await WaitOwner(pid,identity,async previous =>
            {
                if (File.Exists(Path.Combine(Parent,".FlyPin.flypin-pending")))
                    throw new IOException("请先通过启动器恢复上次更新。");
                await ClientConsent.Request(previous,async cancel =>
                {
                    string ready;
                    if (rollback)
                    {
                        backup=new PortableSwitch(Live).InspectBackup(cancel,forRestart:true);
                        var previousInstall=Installed(Path.Combine(Parent,".FlyPin.flypin-"+backup+".old"));
                        ready="BACKUP "+backup+" "+previousInstall.Version.ToString(3);
                    }
                    else
                    {
                        manifest=Catalog();
                        var current=Installed();
                        var target=manifest.Select(Win ? "win-x64":"linux-x64",Win ? "zip":"tar.gz",
                            current.Version,desktop:current.Desktop);
                        if (target.Action!=UpdateAction.Stage)
                            throw new InvalidOperationException(target.Action==UpdateAction.Current
                                ? "已是当前版本。" : "请下载完整安装包迁移。");
                        using var input=File.OpenRead(Path.Combine(Input,target.Asset));
                        new PortableSwitch(Live).CheckSpace(target,cancel);
                        staged=await PackageTransfer.StageAsync(target,input,Parent,null,cancel);
                        using (var proof=await staged.ExtractPortableAsync(cancel))
                        {
                            if (Installed(proof.Root)!=(manifest.Version,current.Desktop))
                                throw new InvalidDataException("更新包版本不符。");
                        }
                        ready="READY "+manifest.Version;
                    }
                    return (ready,rollback ? "ROLLBACK "+backup : "APPLY");
                },Console.In,Console.Out);
            });
            exited=true;
            using var active=Lease(Active);
            CheckLegacyOwner();
            return await Apply(new PortableSwitch(Live),active,manifest,staged,backup);
        }
        catch (Exception error)
        {
            if (!exited)
            {
                string message=error switch
                {
                    FileNotFoundException or DirectoryNotFoundException when rollback => "找不到完整的旧版备份。",
                    FileNotFoundException or DirectoryNotFoundException => "未找到更新清单或对应的完整包，请检查 incoming 文件夹。",
                    PortableSpaceException or InvalidDataException or InvalidOperationException => error.Message,
                    OperationCanceledException or TimeoutException => "更新检查已取消或超时，请重新检查。",
                    _ => "未能准备更新，请检查可用空间和文件占用。"
                };
                Console.WriteLine("ERROR "+message.Replace('\n',' ').Replace('\r',' '));
            }
            else if (!File.Exists(Path.Combine(Parent,".FlyPin.flypin-pending")) &&
                (rollback || Installed().Version<manifest!.Version))
            {
                using var active=Lease(Active);
                CheckLegacyOwner();
                active.Dispose();
                using var fallback=Launch(null,true,rollback);
            }
            return 1;
        }
        finally { staged?.Dispose(); }
    }

    // A startup hint never takes the installation lease, extracts files or
    // authorizes a switch. The normal client preflight repeats all checks.
    private static async Task<int> Offer(string ignored)
    {
        if (new DirectoryInfo(AppContext.BaseDirectory).Name!="host" ||
            !File.Exists(Path.Combine(Input,"catalog.json"))) return 0;
        Version? skipped=null;
        if (ignored!="-" && !Version.TryParse(ignored,out skipped)) throw new InvalidDataException("跳过版本无效。");
        string rid=System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier;
        if (rid is not ("win-x64" or "linux-x64" or "osx-arm64" or "osx-x64")) return 0;
        var catalog=Catalog();
        var current=Installed();
        var item=catalog.Select(rid,rid=="linux-x64" ? "tar.gz" : "zip",
            current.Version,desktop:current.Desktop,skipped:skipped);
        if (item.Action!=UpdateAction.Stage) return 0;
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        using var source=File.OpenRead(Path.Combine(Input,item.Asset));
        await PackageTransfer.VerifyAsync(item,source,timeout.Token);
        Console.WriteLine("OFFER "+catalog.Version);
        return 0;
    }

    private static async Task<int> Main(string[] args)
    {
        try
        {
            Console.OutputEncoding=new System.Text.UTF8Encoding(false);
            if (args is ["--offer",var ignored]) return await Offer(ignored);
            // Packaging check only. No host lock, profile or application is opened.
            if (args is ["--check-team",var team])
            {
                if (TrustedMacTeam()!=team) throw new InvalidDataException("宿主与签名团队不一致。");
                Console.WriteLine("PASS signing team");
                return 0;
            }
            if (OperatingSystem.IsMacOS()) return await MacMain(args);
            if ((!Win && !OperatingSystem.IsLinux()) ||
                System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture != System.Runtime.InteropServices.Architecture.X64)
                throw new PlatformNotSupportedException("仅支持 Windows 和 Linux 的 x64 便携包。");
            bool launch=args.Length==0 || args[0]=="--launch" || !args[0].StartsWith("--",StringComparison.Ordinal);
            if (new DirectoryInfo(AppContext.BaseDirectory).Name!="host" ||
                !launch && args is not (["--recover"] or ["--backup"] or ["--rollback",_] or ["--apply"] or ["--apply-after",_,_] or ["--client",_,_] or ["--client-rollback",_,_]))
                throw new ArgumentException("在 host 目录中运行 --launch、--recover、--backup、--rollback ID、--apply 或 --apply-after PID START_ID。");
            string[]? documents=launch ? LaunchDocuments(args) : null;
            PortableSwitch.RequirePortable(Live);
            using var hostLock=Lease(Path.Combine(Parent,".FlyPin.host-lock"));
            if (args is ["--client",var ownerId,var identity]) return await Client(ownerId,identity,false);
            if (args is ["--client-rollback",var clientId,var stamp]) return await Client(clientId,stamp,true);
            if (args is ["--apply-after",var pid,var start]) await WaitOwner(pid,start);
            if (launch && await ForwardLaunch(documents) is int forwarded) return forwarded;
            using var active=Lease(Active);
            CheckLegacyOwner();
            var updater=new PortableSwitch(Live);
            if (args is ["--backup"])
            {
                string id=updater.InspectBackup();
                Console.WriteLine("Backup "+id);
                Console.WriteLine("回退会恢复升级时的旧程序和旧数据。之后新增的记录与录制仅保留在同级 .FlyPin.flypin-"+id+".newer 目录。");
                Console.WriteLine("确认回退请运行 FlyPin.Host --rollback "+id);
                return 0;
            }
            if (args is ["--rollback",var expected])
            {
                string retained=updater.Rollback(expected);
                Console.WriteLine("Restored backup. 新版和新增数据保留在 "+Path.GetFileName(retained));
                return 0;
            }
            bool restored=updater.Recover();
            Console.WriteLine(restored ? "Recovered previous installation" : "No pending transaction");
            if (args is ["--recover"]) return 0;
            if (launch)
            {
                active.Dispose();
                using var launched=Launch(null,documents:documents);
                Console.WriteLine("Launched FlyPin "+launched.Id);
                return 0;
            }
            // Never reapply the interrupted package in the same recovery run.
            if (restored) return 3;
            var current=Installed();
            if (Win && !current.Desktop && Mutex.TryOpenExisting(@"Local\FlyPin.Desktop",out var owner))
            {
                owner.Dispose();
                throw new IOException("请先退出正在运行的 FlyPin。");
            }
            var catalog=Catalog();
            var pick=catalog.Select(Win ? "win-x64":"linux-x64",Win ? "zip":"tar.gz",
                current.Version,desktop:current.Desktop);
            if (pick.Action!=UpdateAction.Stage)
            {
                Console.WriteLine(pick.Action);
                return pick.Action==UpdateAction.Current ? 0 : 4;
            }
            using var input=File.OpenRead(Path.Combine(Input,pick.Asset));
            updater.CheckSpace(pick,default);
            using var transfer=await PackageTransfer.StageAsync(pick,input,Parent,null,default);
            return await Apply(updater,active,catalog,transfer);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.GetType().Name+" "+error.Message);
            return 1;
        }
    }

    private static async Task<int> Apply(PortableSwitch updater,FileStream active,PackageCatalog? catalog,PackageTransfer? transfer,string? rollback=null)
    {
        string token=Guid.NewGuid().ToString("N");
        using var pipe=new NamedPipeServerStream("flypin-ready-"+token,PipeDirection.InOut,1,
            PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        Process? child=null;
        async Task Stop()
        {
            if (child==null || child.HasExited) return;
            child.Kill(true);
            await child.WaitForExitAsync();
        }

        try
        {
            async Task<bool> Ready(string _,CancellationToken cancel)
            {
                if (rollback==null && Installed().Version!=catalog!.Version) throw new InvalidDataException("候选程序版本与清单不符。");
                active.Dispose();
                child=Launch(token);
                Console.WriteLine("Started candidate "+child.Id);
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
                timeout.CancelAfter(TimeSpan.FromSeconds(25));
                child.EnableRaisingEvents=true;
                void Exited(object? sender,EventArgs e) { try { timeout.Cancel(); } catch (ObjectDisposedException) { } }
                child.Exited+=Exited;
                try
                {
                    if (child.HasExited) return false;
                    await pipe.WaitForConnectionAsync(timeout.Token);
                    byte[] reply=new byte[4];
                    await pipe.ReadExactlyAsync(reply,timeout.Token);
                    if (BitConverter.ToInt32(reply)!=child.Id) return false;
                    await Task.Delay(300,timeout.Token);
                    try { using var missing=Lease(Active); return false; }
                    catch (IOException e) when ((e.HResult & 0xffff) is 11 or 32) { }
                    return !child.HasExited;
                }
                finally { child.Exited-=Exited; }
            }
            string backup=rollback==null
                ? await updater.ApplyAsync(transfer!,Ready,default,Stop)
                : await updater.TryRollbackAsync(rollback,Ready,default,Stop);
            pipe.WriteByte(1);
            pipe.Flush();
            Console.WriteLine("Committed "+(catalog?.Version ?? Installed().Version)+" backup "+Path.GetFileName(backup));
            return 0;
        }
        finally { child?.Dispose(); }
    }
}
