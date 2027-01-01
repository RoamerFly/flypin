using FlyPin.Updates;

internal static partial class SwitchChecks
{
    internal static async Task FullVolume(string volume)
    {
        // Never simulate exhaustion on an ordinary temporary or user volume.
        const long max=1536L*1024*1024;
        Require(OperatingSystem.IsLinux() &&
            System.Text.RegularExpressions.Regex.IsMatch(volume,@"^/tmp/flypin-space-[A-Za-z0-9]{8}$") &&
            File.ReadLines("/proc/self/mounts").Any(line=>line.StartsWith($"flypin-space {volume} tmpfs ")) &&
            !Directory.EnumerateFileSystemEntries(volume).Any(),"dedicated tmpfs");
        var disk=new DriveInfo(volume);
        Require(disk.TotalSize==max && disk.AvailableFreeSpace==max,"bounded empty volume");
        Seed(volume);
        string live=Path.Combine(volume,Folder);
        string clip=Path.Combine(live,"env/temp/recording-test/large.bin");
        File.WriteAllBytes(clip,new byte[4*1024*1024]);
        File.WriteAllBytes(Path.Combine(live,"env/data/history.bin"),new byte[1024*1024]);
        string original=Fingerprint(live);
        using var input=File.OpenRead(Path.Combine(volume,Asset));
        using var transfer=await PackageTransfer.StageAsync(Selection(),input,volume,null,default);
        foreach (var phase in new[]{"extracting","copying-data","copied-data","copied-temp","journal"})
        {
            string filler=Path.Combine(volume,"pressure");
            bool filled=false;
            void Fill()
            {
                long leave=phase is "extracting" or "copying-data" or "copied-data" ? 131072 : 0;
                long amount=disk.AvailableFreeSpace-leave;
                Require(amount>0 && amount<=max,"pressure bounds");
                using var stream=new FileStream(filler,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                var block=new byte[1024*1024];
                for (long n=0;n<amount;n+=block.Length)
                    stream.Write(block,0,(int)Math.Min(block.Length,amount-n));
                stream.Flush(true);
                Require(disk.AvailableFreeSpace==leave,"pressure achieved");
                filled=true;
            }
            var updater=new PortableSwitch(live)
            {
                FreeBytes=path=>
                {
                    long available=PortableSwitch.Available(path);
                    Require(available==disk.AvailableFreeSpace,"volume selection");
                    if (phase=="journal" && !filled) Fill();
                    return available;
                },
                Checkpoint=step=>{if(step==phase) Fill();}
            };
            try
            {
                await updater.ApplyAsync(transfer,(_,_)=>throw new Exception("candidate ran on full volume"),default);
                throw new Exception("update succeeded despite full volume");
            }
            catch (IOException error) when (filled && error.HResult==28)
            {
                if (phase=="copying-data") Require(error.Message.Contains("/env/data/"),"history write");
                if (phase=="copied-data") Require(error.Message.Contains("/env/temp/"),"clip write");
                Console.WriteLine($"ENOSPC {phase}: {error.Message}");
            }
            finally { File.Delete(filler); }
            Require(!updater.Recover() && Fingerprint(live)==original,"original bytes after "+phase);
            ProfileMatches(live,"old "+Profile);
            Require(File.ReadAllText(Path.Combine(volume,"outside.txt"))=="untouched","outside sentinel");
            foreach (var pattern in new[]{"unpack-*","*.old","*.pending","*.new"})
                Require(!Directory.EnumerateFileSystemEntries(volume,pattern).Any(),"left "+pattern+" after "+phase);
            Console.WriteLine("PASS full volume rollback "+phase);
        }
        var retry=new PortableSwitch(live);
        var backup=await retry.ApplyAsync(transfer,(root,_)=>{
            ProfileMatches(root,"old "+Profile);
            Require(File.ReadAllBytes(clip).Length==4*1024*1024,"complete clip");
            return Task.FromResult(true);
        },default);
        Require(Fingerprint(backup)==original && !retry.Recover(),"retry and backup");
        Console.WriteLine("PASS retry after space released, backup byte-identical");
    }
}
