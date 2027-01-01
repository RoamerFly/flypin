#if !NET
using System;
using System.IO;

// Compile separately as a .NET Framework console fixture in an empty FlyPin/
// next to a packaged host. Only the explicit rollback fixture approves a switch.
[assembly: System.Reflection.AssemblyVersion("1.0.1.0")]
internal static class FrameworkClient
{
    static int Main(string[] args)
    {
        // Model the bundle directory and standard streams without Apple services.
        const string token="1234567890abcdef1234567890abcdef";
        if (args.Length==3 && (args[0]=="--client" || args[0]=="--client-rollback"))
        {
            var owner=System.Diagnostics.Process.GetProcessById(int.Parse(args[1]));
            if (owner.StartTime.ToUniversalTime().Ticks.ToString()!=args[2]) return 10;
            bool undo=args[0]=="--client-rollback";
            Console.WriteLine(undo ? "BACKUP "+token+" 0.0.3" : "READY 0.0.5");
            string line=Console.ReadLine();
            File.WriteAllText(undo ? "undo.txt" : "update.txt",line ?? "cancel");
            return 0;
        }
        if (args.Length==2 && args[0]=="--bundle")
        {
            string host=Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"..","..","..","host","FlyPin.Host"));
            bool managed=args[1]=="managed";
            Environment.SetEnvironmentVariable("FLYPIN_BUNDLE_HOST",managed ? host : args[1]=="other" ? host+".other" : null);
            if (!PortableLaunch.Enter(true) || PortableLaunch.Managed!=managed ||
                Environment.GetEnvironmentVariable("FLYPIN_BUNDLE_HOST")!=null) return 11;
            if (!managed) return 0;
            using (var request=PortableLaunch.PrepareAsync().GetAwaiter().GetResult())
            {
                if (request.VersionText!="0.0.5") return 12;
                request.Accept();
            }
            using (var request=PortableLaunch.PrepareAsync(true).GetAwaiter().GetResult())
            {
                if (!request.RollbackPrompt.Contains("Library/Application Support/FlyPin")) return 13;
            }
            return 0;
        }
        if (!PortableLaunch.Enter() || !PortableLaunch.Managed) return 2;
        string folder=AppDomain.CurrentDomain.BaseDirectory;
        if (args.Length==0 && File.Exists(Path.Combine(folder,"..","expect-relaunch")))
        {
            if (PortableLaunch.FailureNotice().StartsWith("回退未完成"))
            {
                File.WriteAllText(Path.Combine(folder,"fallback.txt"),"newer");
                return 0;
            }
            if (File.Exists(Path.Combine(folder,"..","reject-trial")))
            {
                File.WriteAllText(Path.Combine(folder,"changed.txt"),"older modified data");
                return 7;
            }
            if (!PortableLaunch.Confirm()) return 8;
            File.WriteAllText(Path.Combine(folder,"restored.txt"),"started");
            return 0;
        }
        if (args.Length==1 && args[0].StartsWith("--offer-"))
        {
            string data=Path.Combine(folder,"env","data");
            string offered=PortableLaunch.OfferAsync(data,"").GetAwaiter().GetResult();
            bool show=args[0]=="--offer-skip" || args[0]=="--offer-next";
            if (offered!=(show ? "1.0.2" : "")) return 14;
            if (args[0]=="--offer-skip")
            {
                if (PortableLaunch.OfferAsync(data,"1.0.2").GetAwaiter().GetResult()!="") return 15;
                PortableLaunch.Skip(data,offered);
            }
            if (args[0]=="--offer-hidden") PortableLaunch.Skip(data,"1.0.1");
            Console.WriteLine("PASS Windows local startup "+args[0]);
            return 0;
        }
        bool rollback=args.Length==1 && args[0].StartsWith("--undo");
        if (args.Length == 1 && args[0] == "--hold")
        {
            Console.WriteLine("holding");
            Console.ReadLine();
            return 0;
        }
        try
        {
            using (var pending = PortableLaunch.PrepareAsync(rollback).GetAwaiter().GetResult())
            {
                if (rollback)
                {
                    if (pending.VersionText!="1.0.1" || !pending.RollbackPrompt.Contains(".newer")) return 4;
                    if (args[0]=="--undo-confirm") pending.Accept();
                    else if (args[0]!="--undo-cancel") return 5;
                    Console.WriteLine("PASS Windows rollback "+args[0]);
                    return 0;
                }
                if (args.Length != 0 || pending.VersionText != "1.0.2") return 3;
                Console.WriteLine("PASS verified Windows candidate "+pending.VersionText+" and cancelled");
                return 0;
            }
        }
        catch (IOException error)
        {
            if (args.Length != 1 || !error.Message.Contains(rollback ? "没有可核验" : args[0]) ||
                (rollback && args[0]!="--undo-missing")) throw;
            Console.WriteLine("PASS framework client rejected package: "+error.Message);
            return 0;
        }
    }
}
#endif
