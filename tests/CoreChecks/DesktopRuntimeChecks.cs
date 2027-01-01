using System.IO.Compression;
using System.Reflection;
using FlyPin.Updates;

internal static class DesktopRuntimeChecks
{
    internal static void Run()
    {
        // Lightweight default checks need no Windows artifacts. Opt in with
        // the actual staged desktop archive, never an installed application.
        string? archive = Environment.GetEnvironmentVariable("FLYPIN_DESKTOP_ZIP");
        if (string.IsNullOrWhiteSpace(archive))
        {
            Console.WriteLine("SKIP Windows desktop archive (set FLYPIN_DESKTOP_ZIP)");
            return;
        }
        var temp = Directory.CreateTempSubdirectory("FlyPin-桌面升级-");
        try
        {
            string root = temp.FullName;
            ZipFile.ExtractToDirectory(archive, root);
            string editor = Path.Combine(root, "FlyPin.Save.dll");
            Version assembly = AssemblyName.GetAssemblyName(editor).Version
                ?? throw new InvalidDataException("Missing desktop assembly version");
            var release = new Version(assembly.Major, assembly.Minor, assembly.Build);
            if (!PortableRuntime.IsWindowsDesktop(Path.Combine(root, "FlyPin.exe")) ||
                PortableRuntime.IsWindowsDesktop(editor))
                throw new IOException("Desktop apphost and managed image were not distinguished");
            PortableRuntime.Validate(root, "win-x64", release, desktop: true);
            void Reject(Version version, bool desktop, string reason)
            {
                try { PortableRuntime.Validate(root, "win-x64", version, desktop); }
                catch (InvalidDataException) { return; }
                throw new IOException("Desktop package accepted with " + reason);
            }
            Reject(release, false, "legacy package identity");
            Reject(new Version(release.Major, release.Minor, release.Build + 1), true, "wrong version");
            File.Delete(Path.Combine(root, "env", "recorder", "NAudio.Wasapi.dll"));
            Reject(release, true, "missing audio component");
            Console.WriteLine($"PASS Windows desktop {release}, package channel, version and missing audio rejection");
        }
        finally { temp.Delete(true); }
    }
}
