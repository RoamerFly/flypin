// Compile into the same test-only console as InstallTransaction. No part of
// this launcher or its private hive is included in a distribution package.
using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

internal static class WindowsLegacyUpgrade
{
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int RegLoadAppKeyW(string path, out SafeRegistryHandle hive, int rights, int options, int reserved);
    [DllImport("advapi32.dll", ExactSpelling = true)]
    static extern int RegOverridePredefKey(IntPtr key, SafeRegistryHandle hive);

    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\FlyPin";
    static void Require(bool ok)
    {
        if (!ok) throw new InvalidOperationException("Private migration fixture unavailable");
    }

    static void SetUp(RegistryKey hive, string root, string phase)
    {
        string uninstall = "\"" + Path.Combine(root, "Uninstall.exe") + "\"";
        using (var key = hive.CreateSubKey(Key))
        {
            key.SetValue("DisplayName", "FlyPin");
            key.SetValue("Publisher", "RoamerFly");
            key.SetValue("DisplayVersion", "1.0.1");
            key.SetValue("InstallLocation", phase == "wrong-path" ? root + ".other" : root);
            key.SetValue("DisplayIcon", Path.Combine(root, "FlyPin.exe"));
            key.SetValue("UninstallString", uninstall);
            key.SetValue("QuietUninstallString", uninstall + " /S",
                phase == "wrong-type" ? RegistryValueKind.ExpandString : RegistryValueKind.String);
            if (phase == "extra") key.SetValue("Custom", "Unrelated application");
        }
    }

    public static int Main(string[] args)
    {
        try
        {
            Require(args.Length == 1);
            string folder = Path.GetDirectoryName(typeof(WindowsLegacyUpgrade).Assembly.Location);
            string prefix = "FlyPin-legacy101-";
            Guid id;
            Require(Path.GetDirectoryName(folder) == Path.GetTempPath().TrimEnd('\\') &&
                Path.GetFileName(folder).StartsWith(prefix, StringComparison.Ordinal) &&
                Guid.TryParseExact(Path.GetFileName(folder).Substring(prefix.Length), "N", out id));
            string root = Path.Combine(folder, "旧版 目录");
            string source = Path.Combine(folder, "incoming");
            foreach (var directory in new[] { folder, root, source })
                Require((File.GetAttributes(directory) & FileAttributes.ReparsePoint) == 0);
            string nonce = Guid.NewGuid().ToString("N");
            string file = Path.Combine(folder, nonce + ".hiv");
            SafeRegistryHandle handle;
            Require(RegLoadAppKeyW(file, out handle, 0x2001f, 1, 0) == 0 && !handle.IsInvalid);
            using (handle)
            using (var hive = RegistryKey.FromHandle(handle))
            {
                // All writes use the new application hive directly. Check the
                // per-process mapping through the same view as the real helper.
                using (var proof = hive.CreateSubKey("Proof")) proof.SetValue("Nonce", nonce);
                SetUp(hive, root, args[0]);
                Require(RegOverridePredefKey(new IntPtr(unchecked((int)0x80000001)), handle) == 0);
                using (var user = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry32))
                using (var proof = user.OpenSubKey("Proof"))
                    Require(proof != null && (string)proof.GetValue("Nonce") == nonce);
                string mode = args[0] == "isolated" ? "classic-isolated" : "classic-registered";
                using (var stop = args[0] == "locked" ?
                    File.Open(Path.Combine(root, "FlyPin.exe"), FileMode.Open, FileAccess.Read, FileShare.Read) :
                    args[0] == "rollback" ? File.Open(Path.Combine(root, @"env\licenses\ZXing-LICENSE.txt"),
                        FileMode.Open, FileAccess.Read, FileShare.None) : null)
                    return InstallTransaction.Main(new[] { source, root + @"\.", mode, "--from-1.0.1" });
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 90;
        }
    }
}
