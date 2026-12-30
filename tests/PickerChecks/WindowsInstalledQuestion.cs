#nullable enable
// Compile with WindowsPackageLibraries.cs, StartupObject=WindowsInstalledQuestion.
// Arguments: packaged directory, --oversize, new evidence file.
// --disposable-account is reserved for a fresh, explicitly marked Windows account.
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;

internal static class WindowsInstalledQuestion
{
    private const string NativeMode="--disposable-account";
    private const string OversizeMode="--oversize";
    private const string ReaderMode="--fixture-reader";
    private const string Prefix="FlyPin-test-question-";
    private const BindingFlags StaticMethods=BindingFlags.NonPublic|BindingFlags.Static;
    private const string Reference="question-remembered.ref";
    private static void Require(bool success)
    {
        if (!success) throw new InvalidDataException();
    }

    private static void RequireDisposable()
    {
        Require(Environment.GetEnvironmentVariable("FLYPIN_ISOLATED_WINDOWS_ACCOUNT")=="fresh-disposable");
    }

    private sealed class Vault
    {
        private readonly Type vault,connection;
        private int nativeAttempts;
        internal Vault(string root,bool allowNative)
        {
            string file=Path.Combine(root,"FlyPin.Save.dll");
            Require(!File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint) &&
                !File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint));
            var payload=new WindowsPackageLibraries.Payload(file);
            var assembly=payload.Open();
            if (!allowNative)
            {
                // Fail closed even if a future build removes the Windows size check.
                NativeLibrary.SetDllImportResolver(assembly,(_,_,_) =>
                {
                    nativeAttempts++;
                    throw new DllNotFoundException();
                });
            }
            vault=assembly.GetType("FlyPin.Desktop.QuestionVault",true)!;
            connection=assembly.GetType("FlyPin.Desktop.ChatConnection",true)!;
            Require(assembly.GetName().Name=="FlyPin.Save" && assembly==payload.Loaded("FlyPin.Save.dll") &&
                assembly.GetType("Program",true)!.GetField("Startup",StaticMethods)==null &&
                vault.GetField("QuestionStoreForTest",StaticMethods)==null);
        }

        internal object Sample(bool oversized=false) => connection.GetMethod("Create",StaticMethods)!
            .Invoke(null,["https://synthetic.invalid/v1/chat/completions","offline-fixture",
                oversized ? new string('X',2561) : "synthetic-only"])!;
        internal void Remember(string directory,object? sample) =>
            vault.GetMethod("Remember",StaticMethods)!.Invoke(null,[directory,sample]);
        internal object? Restore(string directory) =>
            vault.GetMethod("Restore",StaticMethods)!.Invoke(null,[directory]);

        internal void Reject(string directory)
        {
            try { Remember(directory,Sample(true)); }
            catch (TargetInvocationException error) when (error.InnerException is IOException
                { Message:"连接信息超过 Windows 凭据库限制，请缩短后重试。" })
            {
                Require(nativeAttempts==0);
                return;
            }
            throw new InvalidDataException();
        }

        internal void VerifyGone(string directory)
        {
            Require(!File.Exists(Path.Combine(directory,Reference)) && Restore(directory)==null);
            // Restore alone short-circuits without a local approval. Also verify
            // that manual load cannot find the one synthetic item just deleted.
            try { vault.GetMethod("Load",StaticMethods)!.Invoke(null,[directory,null,null]); }
            catch (TargetInvocationException error) when (error.InnerException is IOException
                { Message:"本机尚未保存此资料目录的问答连接。" }) { return; }
            throw new InvalidDataException();
        }
    }

    // The parent creates a fresh directory. No command-line argument names a
    // profile or vault target. Children receive a per-process, one-use ticket
    // on their inherited pipe, never the connection or a credential name.
    private static string Fixture(string id)
    {
        Require(id.Length is >33 and <90 && id[32]=='-' && Guid.TryParseExact(id[..32],"N",out _) &&
            id.IndexOfAny(Path.GetInvalidFileNameChars())<0 && id==Path.GetFileName(id));
        return Path.GetFullPath(Path.Combine(Path.GetTempPath(),Prefix+id));
    }

    private static void VerifyChild(string root,string id,bool removed)
    {
        RequireDisposable();
        var start=new ProcessStartInfo(Environment.ProcessPath!) {
            UseShellExecute=false, CreateNoWindow=true, RedirectStandardInput=true
        };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        start.ArgumentList.Add(root);
        start.ArgumentList.Add(NativeMode);
        start.ArgumentList.Add(ReaderMode);
        using var process=Process.Start(start) ?? throw new IOException();
        string ticket=Guid.NewGuid().ToString("N");
        string marker=Path.Combine(Fixture(id),process.Id+".reader");
        bool created=false;
        try
        {
            using (var output=new StreamWriter(new FileStream(marker,FileMode.CreateNew,FileAccess.Write)))
            {
                created=true;
                output.WriteLine(ticket);
            }
            process.StandardInput.WriteLine(id);
            process.StandardInput.WriteLine(ticket);
            process.StandardInput.WriteLine(removed ? "absent" : "present");
            process.StandardInput.Close();
            Require(process.WaitForExit(15000) && process.ExitCode==0 && process.Id!=Environment.ProcessId);
        }
        finally
        {
            if (!process.HasExited) { process.Kill(); process.WaitForExit(); }
            if (created) File.Delete(marker);
        }
    }

    private static void ReadFixture(string root)
    {
        RequireDisposable();
        Require(Console.IsInputRedirected);
        string folder=Fixture(Console.ReadLine() ?? "");
        string ticket=Console.ReadLine() ?? "";
        string? phase=Console.ReadLine();
        string marker=Path.Combine(folder,Environment.ProcessId+".reader");
        Require(Guid.TryParseExact(ticket,"N",out _) && phase is "present" or "absent" &&
            !File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint) &&
            !File.GetAttributes(marker).HasFlag(FileAttributes.ReparsePoint) &&
            File.ReadAllText(marker).Trim()==ticket);
        var vault=new Vault(root,true);
        if (phase=="present") Require(vault.Sample().Equals(vault.Restore(folder)));
        else vault.VerifyGone(folder);
    }

    private static void Exercise(string root,bool native)
    {
        var vault=new Vault(root,native);
        var temp=Directory.CreateTempSubdirectory(Prefix+Guid.NewGuid().ToString("N")+"-");
        string id=temp.Name[Prefix.Length..];
        string folder=temp.FullName;
        string reference=Path.Combine(folder,Reference);
        bool written=false;
        Require(folder.Equals(Fixture(id),StringComparison.OrdinalIgnoreCase) && !temp.Attributes.HasFlag(FileAttributes.ReparsePoint) &&
            Directory.GetFileSystemEntries(folder).Length==0);
        try
        {
            vault.Reject(folder);
            Require(!File.Exists(reference) && Directory.GetFileSystemEntries(folder).Length==0);
            if (!native) return;

            RequireDisposable();
            vault.Remember(folder,vault.Sample());
            written=true;
            var approval=File.ReadAllText(reference);
            Require(Guid.TryParseExact(approval,"N",out _));
            vault.Reject(folder);
            Require(File.ReadAllText(reference)==approval);
            VerifyChild(root,id,false);
            vault.Remember(folder,null);
            written=false;
            VerifyChild(root,id,true);
        }
        finally
        {
            if (written) vault.Remember(folder,null);
            if (File.Exists(reference)) File.Delete(reference);
            Directory.Delete(folder,false);
        }
    }

    public static int Main(string[] args)
    {
        try
        {
            Require(OperatingSystem.IsWindows() && args.Length==3 && args[1] is OversizeMode or NativeMode);
            bool native=args[1]==NativeMode;
            if (native) RequireDisposable();
            string root=Path.GetFullPath(args[0]);
            if (native && args[2]==ReaderMode) { ReadFixture(root); return 0; }
            Require(!Path.Exists(args[2]));
            Exercise(root,native);
            using var output=new FileStream(args[2],FileMode.CreateNew,FileAccess.Write);
            JsonSerializer.Serialize(output,new {
                check="F08-20",mode=args[1],nonDiagnostic=true,oversizedRejected=true,
                newApprovalRolledBack=true,nativeBlocked=!native,
                disposableAccount=native ? new { replacementRolledBack=true,childRestored=true,childConfirmedDeleted=true } : null,
                privateFixtureRemoved=true
            },new JsonSerializerOptions { WriteIndented=true });
            Console.WriteLine(native ? "PASS F08-20 disposable Windows account, synthetic connection lifecycle"
                : "PASS F08-20 shipping Windows size rejection and reference rollback, native calls blocked");
            return 0;
        }
        catch (Exception)
        {
            // No exception, account, ticket, approval, connection or target values in evidence.
            Console.Error.WriteLine("FAIL F08-20 Windows question fixture");
            return 1;
        }
    }
}
