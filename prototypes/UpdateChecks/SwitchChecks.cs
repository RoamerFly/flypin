using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using FlyPin.Updates;

internal static partial class SwitchChecks
{
    private static readonly bool Win = OperatingSystem.IsWindows();
    private const string Folder = "FlyPin 便携";
    private const string Profile = "env/data/历史 记录/settings.xml";
    private const string Clip = "env/temp/recording-test/clip.bin";
    private static readonly string Asset = Win ? "FlyPin-1.0.1-Windows-x64-portable.zip" : "FlyPin-0.0.9-linux-x64.tar.gz";

    private static void Require(bool ok,string what)
    {
        if (!ok) throw new Exception("Failed "+what);
    }

    private static PackageCatalog.Selection Selection(bool repair=false)
    {
        using var key = RSA.Create(2048);
        using var verifier = RSA.Create();
        verifier.ImportParameters(key.ExportParameters(false));
        var rid = Win ? "win-x64":"linux-x64";
        var format = Win ? "zip":"tar.gz";
        var old = Win ? "1.0.0":"0.0.4";
        var package = new
        {
            rid,format,asset=Asset,length=repair ? 168169774 : Win ? 168162320:199667338,
            sha256=repair ? "1109b0267ca05aff80be7a08896e4e56f57e0ae2a5307f5dea0f9563b6a43e9a" : Win ? "b85a717af225bd37eca83ad2ecb1edeb12dfa2a2631e8c96beb3595931eb7bd0"
                : "3ab7f7a528e30c9272df165d1864bac95f29512402fbd845e82b4e83bc24bf81",
            expandedBytes=repair ? 331184525 : Win ? 331172102:501367078,
            treeSha256=repair ? "432e045f27b930a20c95cad512469828aa6a1675ec33d6475ff3b169f9b4c2ba" : Win ? "3ebe9ae488103c2781a3d2ba0ba057a97db72b6555a28fe8f742708b0414c1fa"
                : "87de1384e288b004ec4250bda6658103614e06a09bc39ba935b0661d0ec654cc"
        };
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema=2,product="FlyPin",channel="stable",version=Win ? "1.0.1":"0.0.9",
            minimumVersion=old,notes="便携切换测试",packages=new[]{package}
        });
        var signature = key.SignData(payload,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        return PackageCatalog.Read(JsonSerializer.SerializeToUtf8Bytes(new{payload,signature}),verifier)
            .Select(rid,format,Version.Parse(old));
    }

    private static void Seed(string parent,bool repair=false)
    {
        string live = Path.Combine(parent,Folder);
        using var source = File.OpenRead(Win ? "artifacts/release-1.0.0/FlyPin-1.0.0-Windows-x64-portable.zip"
            : "artifacts/linux-test-0.0.4/FlyPin-0.0.4-linux-x64.tar.gz");
        Require(Convert.ToHexString(SHA256.HashData(source)) == (Win ?
            "D2F0D4F1F92D2AD391A839DF76D385A5ABDFD80EB6635F3288A0CEB30B73E432" :
            "0B8345F5C8CDDF92144DD080A6329F32EB68080A26A8F832DE69E6C80086B0D9"),"old fixture digest");
        source.Position=0;
        if (Win) ZipFile.ExtractToDirectory(source,live);
        else
        {
            using var gzip = new GZipStream(source,CompressionMode.Decompress);
            TarFile.ExtractToDirectory(gzip,parent,false);
            Directory.Move(Path.Combine(parent,"flypin"),live);
        }
        foreach (string relative in new[]{Profile,Clip})
        {
            string path = Path.Combine(live,relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path,"old "+relative);
        }
        File.WriteAllText(Path.Combine(parent,"outside.txt"),"untouched");
        File.Copy(repair ? "artifacts/verification/ocr-repair/FlyPin.zip" : Path.Combine(Win ? "artifacts/windows-1.0.1":"artifacts/linux-test-0.0.9",Asset),Path.Combine(parent,Asset));
    }

    private static string Fingerprint(string root)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var path in Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            hash.AppendData(System.Text.Encoding.UTF8.GetBytes(Path.GetRelativePath(root,path)));
            using var file = File.OpenRead(path);
            hash.AppendData(SHA256.HashData(file));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static void ProfileMatches(string live,string expected)
    {
        Require(File.ReadAllText(Path.Combine(live,Profile)) == expected,"profile");
        Require(File.ReadAllText(Path.Combine(live,Clip)) == "old "+Clip,"clip");
    }

    internal static async Task Child(string parent,string step)
    {
        var home = new DirectoryInfo(parent);
        Require(home.Parent?.FullName == Path.TrimEndingDirectorySeparator(Path.GetTempPath()) &&
            home.Name.StartsWith("FlyPin-switch-",StringComparison.Ordinal),"private parent");
        var updater = new PortableSwitch(Path.Combine(parent,Folder))
        {
            Checkpoint = name =>
            {
                if (name!=step && "undo-"+name!=step) return;
                Console.WriteLine("checkpoint "+step);
                Console.Out.Flush();
                Thread.Sleep(Timeout.Infinite);
            }
        };
        if (step.StartsWith("trial-",StringComparison.Ordinal))
        {
            await updater.TryRollbackAsync(updater.InspectBackup(),(path,_)=>{
                File.WriteAllText(Path.Combine(path,Profile),"trial mutation");
                return Task.FromResult(step=="trial-ready");
            },default,()=>Task.CompletedTask);
            throw new Exception("missed trial checkpoint");
        }
        if (step=="rollback-pending")
        {
            updater.Rollback(updater.InspectBackup());
            throw new Exception("missed rollback checkpoint");
        }
        if (step.StartsWith("undo-",StringComparison.Ordinal))
        {
            updater.Recover();
            throw new Exception("missed recovery checkpoint");
        }
        using var input = File.OpenRead(Path.Combine(parent,Asset));
        using var transfer = await PackageTransfer.StageAsync(Selection(),input,parent,null,default);
        await updater.ApplyAsync(transfer,(root,_) =>
        {
            ProfileMatches(root,"old "+Profile);
            File.WriteAllText(Path.Combine(root,Profile),"new");
            return Task.FromResult(step is not ("restored" or "rejected"));
        },default);
    }

    private static async Task Interrupt(string parent,string step)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute=false, RedirectStandardOutput=true, CreateNoWindow=true
        };
        if (Path.GetFileNameWithoutExtension(start.FileName)=="dotnet")
            start.ArgumentList.Add(typeof(SwitchChecks).Assembly.Location);
        start.ArgumentList.Add("--switch-child");
        start.ArgumentList.Add(parent);
        start.ArgumentList.Add(step);
        using var child=Process.Start(start)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        try
        {
            Require(await child.StandardOutput.ReadLineAsync(timeout.Token)=="checkpoint "+step,"reach "+step);
            bool busy=false;
            try { new PortableSwitch(Path.Combine(parent,Folder)).Recover(); }
            catch(IOException) { busy=true; }
            Require(busy,"second updater must not enter");
        }
        finally
        {
            if (!child.HasExited) child.Kill();
            await child.WaitForExitAsync();
        }
    }

    internal static async Task Probe(bool repair=false)
    {
        if (repair && !Win) throw new PlatformNotSupportedException();
        if (!Win && !OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        var work=Directory.CreateTempSubdirectory("FlyPin-switch-");
        try
        {
            string live = Path.Combine(work.FullName,Folder);
            Seed(work.FullName,repair);
            string original = Fingerprint(live);
            var updater = new PortableSwitch(live);
            using var input = File.OpenRead(Path.Combine(work.FullName,Asset));
            using var transfer = await PackageTransfer.StageAsync(Selection(repair),input,work.FullName,null,default);
            string backup;
            try
            {
                backup = await updater.ApplyAsync(transfer,async (root,cancel) =>
                {
                    ProfileMatches(root,"old "+Profile);
                    var start = new ProcessStartInfo(repair ? "pwsh" : Win ? "python":"xvfb-run")
                    {
                        UseShellExecute=false, CreateNoWindow=true,
                        RedirectStandardOutput=true, RedirectStandardError=true
                    };
                    if (!Win)
                    {
                        foreach (var arg in new[]{"-a","dbus-run-session","--","python3"})
                            start.ArgumentList.Add(arg);
                        start.Environment.Remove("WAYLAND_DISPLAY");
                        start.Environment["HOME"]=work.FullName;
                        start.Environment["FLYPIN_XVFB_TEST"]="1";
                    }
                    if (repair)
                    {
                        start.Environment["FLYPIN_FIXTURE_APP"]=root;
                        start.Environment["FLYPIN_FIXTURE_ZIP"]=Path.Combine(work.FullName,Asset);
                        start.ArgumentList.Add("-NoProfile");
                        start.ArgumentList.Add("-Command");
                        start.ArgumentList.Add("$ErrorActionPreference='Stop'; . ./tests/Invoke-ComponentFixture.ps1; Invoke-ComponentFixture $env:FLYPIN_FIXTURE_APP $env:FLYPIN_FIXTURE_ZIP");
                    }
                    else foreach (var arg in new[]{"-X","utf8","-Bu",
                        Win ? "prototypes/UpdateChecks/probe_windows.py":"prototypes/Save/verify_formats.py",
                        Path.Combine(root,Win ? "FlyPin.exe":"FlyPin.Save")})
                        start.ArgumentList.Add(arg);
                    using var probe=Process.Start(start)!;
                    var stdout = probe.StandardOutput.ReadToEndAsync();
                    var stderr = probe.StandardError.ReadToEndAsync();
                    using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
                    timeout.CancelAfter(TimeSpan.FromMinutes(4));
                    try { await probe.WaitForExitAsync(timeout.Token); }
                    finally
                    {
                        if (!probe.HasExited) { probe.Kill(true); await probe.WaitForExitAsync(); }
                    }
                    Console.Write(await stdout);
                    Console.Write(await stderr);
                    return probe.ExitCode==0;
                },default);
            }
            catch
            {
                Require(Fingerprint(live)==original,"probe failure rollback");
                Console.WriteLine("PASS restored original after failed application probe");
                throw;
            }
            Require(Fingerprint(backup)==original,"successful switch retained old installation");
            ProfileMatches(live,"old "+Profile);
            Require(!updater.Recover(),"confirmed launch");
            Console.WriteLine(repair ? "PASS component probe committed and portable profile retained" : "PASS application probe committed and portable profile retained");
        }
        finally { work.Delete(true); }
    }

    internal static async Task Run()
    {
        if (!Win && !OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        var work=Directory.CreateTempSubdirectory("FlyPin-switch-");
        try
        {
            string live = Path.Combine(work.FullName,Folder);
            Seed(work.FullName);
            string original=Fingerprint(live);
            Console.WriteLine($"PASS baseline {original} {Directory.GetFiles(live,"*",SearchOption.AllDirectories).Length} files");
            var updater = new PortableSwitch(live);
            void Original()
            {
                Require(original==Fingerprint(live),"old installation bytes");
                ProfileMatches(live,"old "+Profile);
                Require(File.ReadAllText(Path.Combine(work.FullName,"outside.txt"))=="untouched","external file");
            }
            using (var input=File.OpenRead(Path.Combine(work.FullName,Asset)))
            using (var transfer=await PackageTransfer.StageAsync(Selection(),input,work.FullName,null,default))
            {
                {
                    long available=0;
                    var target=Selection();
                    var limited=new PortableSwitch(live) { FreeBytes=_=>available };
                    long need;
                    try { limited.CheckSpace(target,default); throw new Exception("accepted empty volume"); }
                    catch (PortableSpaceException error) { need=error.RequiredBytes; }
                    Require(need>=target.Length+target.ExpandedBytes+PortableSwitch.Reserve+6*4096,"snapshot budget");
                    available=need;
                    limited.CheckSpace(target,default);
                    available--;
                    try { limited.CheckSpace(target,default); throw new Exception("accepted short volume"); }
                    catch (PortableSpaceException error) { Require(error.AvailableBytes==need-1,"one byte short"); }
                    foreach (bool afterExtraction in new[]{false,true})
                    {
                        available=afterExtraction ? need-target.Length : need-target.Length-1;
                        bool extracted=false;
                        var shrinking=new PortableSwitch(live)
                        {
                            FreeBytes=_=>available,
                            Checkpoint=step=>{ if (step=="extracted") {extracted=true; available=0;} }
                        };
                        try
                        {
                            await shrinking.ApplyAsync(transfer,(_,_)=>throw new Exception("started without space"),default);
                            throw new Exception("switched without space");
                        }
                        catch (PortableSpaceException) { Require(extracted==afterExtraction,"space check phase"); }
                        Original();
                        Require(!updater.Recover() && !Directory.EnumerateDirectories(work.FullName,"unpack-*").Any()
                            && !Directory.EnumerateDirectories(work.FullName,"*.old").Any(),"low space cleanup");
                    }
                    Console.WriteLine("PASS exact space, one byte short, post-stage and post-extraction loss, originals intact");
                }
                {
                    var altered = new PortableSwitch(live) { Checkpoint = step =>
                    {
                        if (step=="extracted")
                        {
                            var root=Directory.GetDirectories(work.FullName,"unpack-*").Single();
                            File.WriteAllText(Path.Combine(root,"unexpected.txt"),"changed");
                        }
                    }};
                    try
                    {
                        await altered.ApplyAsync(transfer,(_,_)=>Task.FromResult(true),default);
                        throw new Exception("Unexpected file not rejected");
                    }
                    catch(InvalidDataException) { Original(); }
                }
                try
                {
                    await updater.ApplyAsync(transfer,async (root,_) =>
                    {
                        ProfileMatches(root,"old "+Profile);
                        await ArchiveChecks.Tools(root,!Win);
                        File.WriteAllText(Path.Combine(root,Profile),"failed startup");
                        return false;
                    },default);
                    throw new Exception("Expected startup failure");
                }
                catch(IOException e) when(e.Message.Contains("未确认启动")) { Original(); }
                Console.WriteLine("PASS extra file rejected, startup refused, original bytes and external file preserved");
            }
            foreach (string step in new[]{"extracting","copied-data","prepared","backup","activated","ready","rejected","restored","committed"})
            {
                await Interrupt(work.FullName,step);
                Require(updater.Recover()==(step!="committed"),"recovery "+step);
                Require(!updater.Recover(),"recovery idempotence");
                Require(!Directory.EnumerateDirectories(work.FullName,"unpack-*").Any(),"no loose staging tree");
                Require(!Directory.EnumerateFiles(work.FullName,"*.pending").Any(),"no pending journal");
                if (step!="committed") Original();
                else
                {
                    ProfileMatches(live,"new");
                    await ArchiveChecks.Tools(live,!Win);
                    string receipt=Directory.GetFiles(work.FullName,"*.committed").Single();
                    Require(Fingerprint(Path.ChangeExtension(receipt,"old"))==original,"backup intact");
                }
                Console.WriteLine($"PASS exclusive lock, kill at {step}, recovered twice");
            }
            string id=updater.InspectBackup();
            string stem=Path.Combine(work.FullName,"."+Folder+".flypin-"+id);
            string old=stem+".old";
            File.WriteAllText(Path.Combine(live,Clip),"new recording");
            string updated=Fingerprint(live);
            try { updater.Rollback(Guid.NewGuid().ToString("N")); throw new Exception("accepted stale token"); }
            catch (InvalidOperationException) { }
            File.AppendAllText(Path.Combine(old,Profile),"changed");
            try { updater.Rollback(id); throw new Exception("accepted altered backup"); }
            catch (InvalidDataException) { }
            File.WriteAllText(Path.Combine(old,Profile),"old "+Profile);
            Directory.CreateDirectory(stem+".newer");
            try { updater.Rollback(id); throw new Exception("overwrote occupied destination"); }
            catch (IOException) { }
            Directory.Delete(stem+".newer");
            Require(!updater.Recover() && Fingerprint(live)==updated && Fingerprint(old)==original,"rollback guards");
            Console.WriteLine("PASS stale token, changed backup and occupied destination preserved both versions");
            var full=new PortableSwitch(live) { FreeBytes=_=>0 };
            try { full.InspectBackup(forRestart:true); throw new Exception("accepted trial without space"); }
            catch (PortableSpaceException) { }
            foreach (string point in new[]{"trial-prepared","trial-saved","trial-starting","trial-ready","trial-rejected","trial-resumed"})
            {
                await Interrupt(work.FullName,point);
                Require(updater.Recover() && !updater.Recover(),"recover failed trial once");
                Require(Fingerprint(live)==updated && Fingerprint(old)==original,"trial integrity "+point);
                Require(!Directory.Exists(stem+".newer") && updater.InspectBackup()==id,"retryable "+point);
                Console.WriteLine("PASS rollback trial interrupted at "+point+", newer and backup intact");
            }
            foreach (string point in new[]{"rollback-pending","undo-rejected","undo-restored"})
            {
                await Interrupt(work.FullName,point);
                Console.WriteLine("PASS exclusive rollback kill at "+point);
            }
            Require(updater.Recover() && !updater.Recover(),"resume rollback only once");
            Original();
            Require(Fingerprint(stem+".newer")==updated,"retained newer installation and data");
            Require(!Directory.Exists(old) && File.Exists(stem+".reverted"),"rollback receipt");
            Console.WriteLine("PASS rollback after three interruptions, old and new fingerprints intact");
        }
        finally { work.Delete(true); }
    }
}
