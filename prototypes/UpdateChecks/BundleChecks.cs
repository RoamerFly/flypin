using System.Diagnostics;
using FlyPin.Updates;

internal static class BundleChecks
{
    static void Require(bool good,string reason)
    {
        if (!good) throw new Exception(reason);
    }
    static string Fingerprint(string tree) => PortableSwitch.Fingerprint(tree,default);
    static string Settings(string root) => Path.Combine(root,"data","settings.xml");
    static string Binary(string folder) => Path.Combine(folder,"Contents","MacOS","FlyPin.Save");
    static string Live(string work) => Path.Combine(work,"FlyPin.app");
    static string Next(string work) => Path.Combine(work,"FlyPin.next.app");

    static void Put(string path,string value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path,value);
    }

    static void Seed(string work,string root,bool data=true)
    {
        Put(Binary(Live(work)),"old");
        Put(Binary(Next(work)),"new");
        foreach (var app in new[]{Live(work),Next(work)})
            Put(Path.Combine(app,"Contents","Info.plist"),"test");
        Put(Path.Combine(work,"录制目录",".FlyPin-session","clip.mkv"),"external clip");
        if (data)
        {
            Put(Settings(root),"old profile");
            Put(Path.Combine(root,"data","恢复 记录","index.json"),"old ledger");
        }
    }

    static void Original(string work,string root,bool data=true)
    {
        Require(File.ReadAllText(Binary(Live(work)))=="old","original executable");
        if (data)
        {
            Require(File.ReadAllText(Settings(root))=="old profile","original profile");
            Require(File.ReadAllText(Path.Combine(root,"data","恢复 记录","index.json"))=="old ledger","ledger");
        }
        else Require(!Directory.Exists(Path.Combine(root,"data")),"unexpected first profile");
        Require(File.ReadAllText(Path.Combine(work,"录制目录",".FlyPin-session","clip.mkv"))=="external clip","clip");
        Require(!File.Exists(BundleProfile.Journal(root)),"unexpected journal");
    }

    static async Task WithFolders(Func<string,string,Task> test)
    {
        var apps=Directory.CreateTempSubdirectory("FlyPin-app-");
        var profiles=OperatingSystem.IsLinux() && Directory.Exists("/dev/shm")
            ? Directory.CreateDirectory(Path.Combine("/dev/shm","FlyPin-profile-"+Guid.NewGuid().ToString("N")),
                UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute)
            : Directory.CreateTempSubdirectory("FlyPin-profile-");
        try { await test(apps.FullName,Path.Combine(profiles.FullName,"Application Support","FlyPin")); }
        finally { apps.Delete(true); profiles.Delete(true); }
    }

    internal static async Task Child(string work,string root,string point)
    {
        Require(new DirectoryInfo(work).Name.StartsWith("FlyPin-app-") &&
            new DirectoryInfo(root).Parent!.Parent!.Name.StartsWith("FlyPin-profile-"),"fixture only");
        bool rollback=point.StartsWith("rollback-");
        string stepName=rollback ? point["rollback-".Length..] : point;
        var updater=new BundleSwitch(Live(work),root)
        {
            Checkpoint=step=>{
                if (step!=stepName) return;
                Console.WriteLine("reached "+point);
                Console.Out.Flush();
                Thread.Sleep(Timeout.Infinite);
            }
        };
        FileStream? client=null;
        Task<bool> Trial(string id,CancellationToken cancel)
        {
            client=BundleProfile.Enter(root,id);
            Put(Settings(root),"modified trial");
            return Task.FromResult(stepName=="ready");
        }
        Task Stop() { client?.Dispose(); return Task.CompletedTask; }
        if (rollback) await updater.RollbackAsync(updater.Backups(default).Single(),_=>Task.CompletedTask,Trial,Stop,default);
        else
        {
            using var stage=updater.BeginStage();
            stage.PrepareCopy(Next(work));
            Put(Binary(stage.Application),"partial");
            updater.Checkpoint!("partial");
            File.Delete(Binary(stage.Application));
            await PortableSwitch.Snapshot(Next(work),stage.Application,default,true);
            updater.Checkpoint!("staged");
            await updater.ApplyAsync(Fingerprint(Next(work)),Trial,Stop,default,stage.Application);
        }
    }

    static async Task<string> Upgrade(string work,string root)
    {
        var updater=new BundleSwitch(Live(work),root);
        FileStream? client=null;
        try
        {
            string id=await updater.ApplyAsync(Fingerprint(Next(work)),(token,_)=>{
                client=BundleProfile.Enter(root,token);
                Put(Settings(root),"new profile");
                Put(Path.Combine(root,"data","new.png"),"later");
                return Task.FromResult(true);
            },()=>{client?.Dispose();return Task.CompletedTask;},default);
            Require(updater.Backups(default).Single()==id,"missing rollback option");
            return id;
        }
        finally { client?.Dispose(); }
    }

    static void Updated(string work,string root)
    {
        Require(File.ReadAllText(Binary(Live(work)))=="new","missing newer executable");
        Require(File.ReadAllText(Settings(root))=="new profile","missing newer settings");
        Require(File.ReadAllText(Path.Combine(root,"data","new.png"))=="later","missing new record");
        Require(!File.Exists(BundleProfile.Journal(root)),"pending rollback");
    }

    static async Task Interrupt(string point)
    {
        await WithFolders(async (work,root)=>{
            Seed(work,root);
            bool rollback=point.StartsWith("rollback-");
            if (rollback) await Upgrade(work,root);
            var start=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,RedirectStandardOutput=true};
            if (Path.GetFileNameWithoutExtension(start.FileName)=="dotnet")
                start.ArgumentList.Add(typeof(BundleChecks).Assembly.Location);
            foreach (var arg in new[]{"--bundle-child",work,root,point}) start.ArgumentList.Add(arg);
            using var child=Process.Start(start)!;
            var updater=new BundleSwitch(Live(work),root);
            try
            {
                Require(await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(25))=="reached "+point,point);
                try { updater.Recover(); throw new Exception("concurrent host"); } catch(IOException) { }
            }
            finally
            {
                if (!child.HasExited) child.Kill();
                await child.WaitForExitAsync();
            }
            bool pending=point is not ("partial" or "staged" or "rollback-staged");
            var other=new BundleSwitch(Path.Combine(work,"other","FlyPin.app"),root);
            if (pending)
            {
                try { using var bad=BundleProfile.Enter(root,null); throw new Exception("unguarded startup"); }
                catch(IOException) { }
                try { other.Recover(); throw new Exception("recovered unrelated app"); }
                catch (InvalidDataException) { }
            }
            else Require(!other.Recover(),"unrelated recovery");
            Require(Directory.GetDirectories(work,".flypin-stage-*").Length==1,"lost stage");
            Require(updater.Recover()==pending && !updater.Recover(),"one recovery");
            Require(!Directory.EnumerateDirectories(work,".flypin-stage-*").Any(),"abandoned stage");
            Require(!Directory.EnumerateFiles(root,".stage-*").Any(),"abandoned receipt");
            if (rollback) Updated(work,root);
            else Original(work,root);
            Console.WriteLine("PASS interrupted "+point);
        });
    }

    static async Task Rollback(string work,string root,bool existing)
    {
        Seed(work,root,existing);
        var updater=new BundleSwitch(Live(work),root);
        string backup=await Upgrade(work,root);
        string saved=Path.Combine(root,"."+backup+".old","settings.xml");
        string old=Binary(Path.Combine(work,".FlyPin-"+backup+".old"));
        FileStream? client=null;
        bool accept=false;
        Task<bool> Trial(string token,CancellationToken cancel)
        {
            client=BundleProfile.Enter(root,token);
            Require(File.ReadAllText(Binary(Live(work)))=="old","wrong generation");
            Require(!File.Exists(Path.Combine(root,"data","new.png")),"new files leaked");
            if (existing) Require(File.ReadAllText(Settings(root))=="old profile","wrong settings");
            else Require(!File.Exists(Settings(root)),"expected clean profile");
            Put(Settings(root),"trial change");
            return Task.FromResult(accept);
        }
        Task Stop() { client?.Dispose(); return Task.CompletedTask; }
        Task<string> Attempt()=>updater.RollbackAsync(backup,_=>Task.CompletedTask,Trial,Stop,default);
        try
        {
            foreach (var volume in new[]{work,root})
            {
                var crowded=new BundleSwitch(Live(work),root){FreeBytes=path=>path==volume ? 0 : long.MaxValue};
                try
                {
                    await crowded.RollbackAsync(backup,_=>Task.CompletedTask,Trial,Stop,default);
                    throw new Exception("ignored insufficient capacity");
                }
                catch (PortableSpaceException error) when (error.AvailableBytes==0) { }
                Updated(work,root);
            }
            Console.WriteLine("PASS rollback low space on application and profile volumes existing="+existing);
            foreach (string target in existing ? new[]{saved,old} : new[]{old})
            {
                string before=File.ReadAllText(target);
                Put(target,"changed");
                try { await Attempt(); throw new Exception("accepted modified backup"); }
                catch (InvalidDataException) { }
                Put(target,before);
                Updated(work,root);
            }
            try
            {
                await updater.RollbackAsync(backup,_=>throw new InvalidDataException("trust"),Trial,Stop,default);
                throw new Exception("trust check skipped");
            }
            catch (InvalidDataException e) when (e.Message=="trust") { }
            Updated(work,root);
            try { await Attempt(); throw new Exception("failed trial committed"); }
            catch (IOException e) when (e.Message.Contains("未确认启动")) { }
            Updated(work,root);
            accept=true;
            string retained=await Attempt();
            Require(File.ReadAllText(Path.Combine(root,"."+retained+".old","new.png"))=="later","lost newer record");
            Require(File.ReadAllText(Binary(Path.Combine(work,".FlyPin-"+retained+".old")))=="new","lost newer app");
            Require(!updater.Backups(default).Any(),"offered forward switch");
            Require(File.ReadAllText(Settings(root))=="trial change","missing trial changes");
            Require(File.ReadAllText(old)=="old" && (!existing || File.ReadAllText(saved)=="old profile"),"original modified");
            Console.WriteLine("PASS rollback trust, tamper, rejected launch, retry, retained profiles existing="+existing);
        }
        finally { client?.Dispose(); }
    }

    static Task ProtectUnknown(string work,string root)
    {
        Seed(work,root);
        var updater=new BundleSwitch(Live(work),root);
        string unrelated=Path.Combine(work,".flypin-stage-"+Guid.NewGuid().ToString("N"),"keep.txt");
        Put(unrelated,"unrelated");
        var stage=updater.BeginStage();
        stage.PrepareCopy(Next(work));
        string owned=Binary(stage.Application);
        Put(owned,"owned");
        string foreign=Path.Combine(stage.Application,"Contents","notes.txt");
        Put(foreign,"user");
        stage.Dispose();
        updater.Recover();
        Require(File.ReadAllText(owned)=="owned" && File.ReadAllText(foreign)=="user","unknown content removed");
        File.Delete(foreign);
        string marker=Path.Combine(stage.Folder,".flypin-inventory");
        var inventory=File.ReadAllBytes(marker);
        Put(marker,"broken");
        updater.Recover();
        Require(File.Exists(owned),"invalid inventory");
        File.WriteAllBytes(marker,inventory);
        if (!OperatingSystem.IsWindows())
        {
            File.Delete(owned);
            File.CreateSymbolicLink(owned,unrelated);
            updater.Recover();
            Require(new FileInfo(owned).LinkTarget!=null,"link removed");
            File.Delete(owned);
        }
        updater.Recover();
        Require(!Directory.Exists(stage.Folder) && File.ReadAllText(unrelated)=="unrelated","cleanup scope");
        Original(work,root);
        Console.WriteLine("PASS retained unknown content, invalid inventory and unrelated staging");
        return Task.CompletedTask;
    }

    private sealed class DelayedInput : TextReader
    {
        internal readonly TaskCompletionSource<string?> Line=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override string? ReadLine()=>Line.Task.GetAwaiter().GetResult();
    }

    static async Task Consent(string work,string root)
    {
        Seed(work,root);
        string backup=await Upgrade(work,root);
        var updater=new BundleSwitch(Live(work),root);
        using var profile=BundleProfile.Enter(root,null);
        var start=new ProcessStartInfo(Environment.ProcessPath!)
            {UseShellExecute=false,RedirectStandardInput=true,RedirectStandardOutput=true};
        if (Path.GetFileNameWithoutExtension(start.FileName)=="dotnet")
            start.ArgumentList.Add(typeof(BundleChecks).Assembly.Location);
        start.ArgumentList.Add("--consent-owner");
        using var child=Process.Start(start)!;
        try
        {
            Require(await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10))=="ready","client");
            async Task<(string,string)> Preview(CancellationToken cancel)
            {
                var (id,version)=await updater.PreviewRollbackAsync((app,ct)=>{
                    Require(File.ReadAllText(Binary(app))=="old","preview wrong app");
                    return Task.FromResult(new Version(0,0,3));
                },cancel);
                Require(backup==id && !Directory.EnumerateDirectories(work,".flypin-stage-*").Any(),"preview residue");
                return ("BACKUP "+id+" "+version,"ROLLBACK "+id);
            }
            foreach (string reply in new[]{"","APPLY","ROLLBACK "+Guid.NewGuid().ToString("N"),"ROLLBACK "+backup})
            {
                using var output=new StringWriter();
                try
                {
                    await ClientConsent.Request(child,Preview,new StringReader(reply),output);
                    Require(reply=="ROLLBACK "+backup,"accepted wrong confirmation");
                }
                catch (OperationCanceledException) when (reply!="ROLLBACK "+backup) { }
                Require(output.ToString().Trim()=="BACKUP "+backup+" 0.0.3","prompt");
                Updated(work,root);
            }
            var input=new DelayedInput();
            try
            {
                await ClientConsent.Request(child,Preview,input,TextWriter.Null,TimeSpan.FromMilliseconds(100));
                throw new Exception("no timeout");
            }
            catch (TimeoutException) { }
            finally { input.Line.TrySetResult(null); }
            await ClientConsent.Request(child,_=>Task.FromResult(("READY 0.0.5","APPLY")),
                new StringReader("APPLY"),TextWriter.Null);
            try
            {
                await ClientConsent.Request(child,async cancel=>{
                    using var stage=updater.BeginStage();
                    stage.PrepareCopy(Live(work));
                    Put(Binary(stage.Application),"partial");
                    child.Kill();
                    await Task.Delay(10000,cancel);
                    throw new Exception("owner exit ignored");
                },TextReader.Null,TextWriter.Null);
                throw new Exception("accepted closed client");
            }
            catch (OperationCanceledException) { }
            Require(!Directory.EnumerateDirectories(work,".flypin-stage-*").Any(),"cancel residue");
            Updated(work,root);
            Console.WriteLine("PASS consent, cancellation, wrong generation, timeout, preview with active profile and editor exit");
        }
        finally
        {
            if (!child.HasExited) child.Kill();
            await child.WaitForExitAsync();
        }
    }

    internal static async Task Run()
    {
        await WithFolders(Consent);
        await Interrupt("partial");
        await WithFolders(ProtectUnknown);
        foreach (var point in new[]{"staged","pending","copied","app-saved","app-active","data-saved","data-active",
            "ready","data-rejected","data-restored","app-rejected","app-restored"})
        {
            await Interrupt(point);
            await Interrupt("rollback-"+point);
        }

        foreach (bool existing in new[]{false,true})
            await WithFolders((work,root)=>Rollback(work,root,existing));

        foreach (bool existing in new[]{false,true})
        await WithFolders(async (work,root)=>{
            Seed(work,root,existing);
            var updater=new BundleSwitch(Live(work),root);
            string expected=Fingerprint(Next(work));
            Task Stop() => Task.CompletedTask;
            Task<bool> Never(string id,CancellationToken token) => throw new Exception("unexpected launch");
            using (BundleProfile.Enter(root,null))
            {
                try { await updater.ApplyAsync(expected,Never,Stop,default); throw new Exception("busy"); }
                catch(IOException) { }
            }
            try { await updater.ApplyAsync("wrong",Never,Stop,default); throw new Exception("digest"); }
            catch(InvalidDataException) { }
            Original(work,root,existing);
            var changed=new BundleSwitch(Live(work),root)
            {
                Checkpoint=point=>{ if(point=="copied") Put(Binary(Next(work)),"altered"); }
            };
            try { await changed.ApplyAsync(expected,Never,Stop,default); throw new Exception("accepted changed package"); }
            catch(IOException e) when (e.Message.Contains("候选应用已变化")) { }
            Original(work,root,existing);
            Put(Binary(Next(work)),"new");
            if (existing && !OperatingSystem.IsWindows())
            {
                string link=Path.Combine(root,"data","external-link");
                File.CreateSymbolicLink(link,Binary(Live(work)));
                try { await updater.ApplyAsync(expected,Never,Stop,default); throw new Exception("followed profile link"); }
                catch (IOException e) when (e.Message.Contains("链接")) { }
                File.Delete(link);
                Original(work,root,existing);
            }
            try
            {
                await updater.ApplyAsync(expected,(id,_)=>{
                    try { using var bad=BundleProfile.Enter(root,Guid.NewGuid().ToString("N")); throw new Exception("wrong token"); }
                    catch(IOException) { }
                    using var candidate=BundleProfile.Enter(root,id);
                    Put(Settings(root),"test mutation");
                    return Task.FromResult(true);
                },Stop,default);
                throw new Exception("accepted readiness without lease");
            }
            catch(InvalidOperationException error) when (error.Message.Contains("资料锁")) { }
            Original(work,root,existing);
            Console.WriteLine("PASS guarded launch, missing lease and failed migration existing="+existing);
        });
    }

    internal static Task Stage(string initial,string stage) => WithFolders(async (work,root)=>{
        string data=Path.Combine(root,"data");
        void SaveUpdates(string startup,string skipped)
        {
            Put(Path.Combine(data,"update-startup.txt"),startup);
            Put(Path.Combine(data,"update-skip.txt"),skipped);
        }
        void CheckUpdates(string path,string startup,string skipped)
        {
            Require(File.ReadAllText(Path.Combine(path,"update-startup.txt"))==startup &&
                    File.ReadAllText(Path.Combine(path,"update-skip.txt"))==skipped,"update preferences "+path);
        }
        SaveUpdates("0","1.2.3");
        Put(Settings(root),"old profile");
        Put(Path.Combine(root,"data","恢复 记录","index.json"),"old ledger");
        Put(Path.Combine(work,"录制目录",".FlyPin-session","clip.mkv"),"external clip");
        await PortableSwitch.Snapshot(Path.Combine(initial,"Contents"),Path.Combine(Live(work),"Contents"),default,true);
        string before=Fingerprint(Live(work));
        await PortableSwitch.Snapshot(Path.Combine(stage,"Contents"),Path.Combine(Next(work),"Contents"),default,true);
        string expected=Fingerprint(Next(work));
        var updater=new BundleSwitch(Live(work),root);
        FileStream? client=null;
        try
        {
            try
            {
                await updater.ApplyAsync(expected,(token,_)=>{
                    client=BundleProfile.Enter(root,token);
                    Put(Settings(root),"rejected profile");
                    SaveUpdates("1","1.2.4");
                    return Task.FromResult(false);
                },()=>{client?.Dispose();return Task.CompletedTask;},default);
                throw new Exception("committed rejected app");
            }
            catch(IOException error) when (error.Message.Contains("未确认启动")) { }
            Require(Fingerprint(Live(work))==before && File.ReadAllText(Settings(root))=="old profile","pair not restored");
            string failed=Directory.GetDirectories(work,"*.failed").Single();
            Require(Fingerprint(failed)==expected,"rejected bundle changed");
            CheckUpdates(data,"0","1.2.3");
            CheckUpdates(Directory.GetDirectories(root,"*.failed").Single(),"1","1.2.4");
            Require(File.ReadAllText(Path.Combine(Directory.GetDirectories(root,"*.failed").Single(),"settings.xml"))=="rejected profile","migration leaked");
            using var staging=updater.BeginStage();
            staging.PrepareCopy(failed);
            string staged=staging.Application;
            Directory.Move(failed,staged);
            Console.WriteLine("PASS rejected staged update restored original bundle and profile "+before);
            string id=await updater.ApplyAsync(expected,(token,_)=>{
                client=BundleProfile.Enter(root,token);
                Require(File.ReadAllText(Settings(root))=="old profile","missing settings");
                CheckUpdates(data,"0","1.2.3");
                Put(Settings(root),"migrated profile");
                return Task.FromResult(true);
            },()=>{client?.Dispose();return Task.CompletedTask;},default,staged);
            Require(Fingerprint(Live(work))==expected,"app changed");
            Require(Fingerprint(Path.Combine(work,".FlyPin-"+id+".old"))==before,"old app changed");
            Require(File.ReadAllText(Path.Combine(root,"."+id+".old","settings.xml"))=="old profile","old data changed");
            Require(File.ReadAllText(Settings(root))=="migrated profile","migration");
            Require(File.ReadAllText(Path.Combine(work,"录制目录",".FlyPin-session","clip.mkv"))=="external clip","clip changed");
            Require(File.ReadAllText(Path.Combine(root,"data","恢复 记录","index.json"))=="old ledger","lost ledger");
            Require(!File.Exists(BundleProfile.Journal(root)),"pending");
            Console.WriteLine("PASS staged bundle unchanged; profile migrated; paired backups retained "+expected);
            staging.Dispose();
            client!.Dispose();
            Put(Path.Combine(root,"data","new.png"),"later");
            SaveUpdates("1","1.2.5");
            string retained=await updater.RollbackAsync(id,path=>{
                Require(Fingerprint(path)==before,"wrong rollback candidate");
                return Task.CompletedTask;
            },(token,_)=>{
                client=BundleProfile.Enter(root,token);
                return Task.FromResult(true);
            },()=>{client?.Dispose();return Task.CompletedTask;},default);
            Require(Fingerprint(Live(work))==before && File.ReadAllText(Settings(root))=="old profile","rollback pair");
            Require(Fingerprint(Path.Combine(work,".FlyPin-"+retained+".old"))==expected,"missing retained app");
            Require(File.ReadAllText(Path.Combine(root,"."+retained+".old","new.png"))=="later","lost new profile");
            CheckUpdates(data,"0","1.2.3");
            CheckUpdates(Path.Combine(root,"."+retained+".old"),"1","1.2.5");
            Console.WriteLine("PASS startup and skip settings isolated across failed, accepted and rolled-back profiles");
            Console.WriteLine("PASS rollback to previous staged app and earlier profile, new profile retained");
        }
        finally { client?.Dispose(); }
    });
}
