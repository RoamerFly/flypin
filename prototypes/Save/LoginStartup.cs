using System.Text;
using FlyPin.Core;
using Microsoft.Win32;
#if CLASSIC_NATIVE
using Registry = FlyPin.Desktop.RegistrationFixture;
#endif

namespace FlyPin.Desktop;

// Only an explicit settings change writes a per-user entry. Another copy
// (including the old Windows client) keeps ownership of its own registration.
internal static class LoginStartup
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "FlyPin";
    private const string Conflict = "已有其他启动项使用此名称，请先在系统中检查原有 FlyPin 启动项。";
    private const string Temporary = "请先将 FlyPin 移至固定目录，再设置登录启动。";

    private static bool Inside(string path, string directory)
    {
        if (!Path.IsPathFullyQualified(directory)) return false;
        string relative = Path.GetRelativePath(directory, path);
        return !Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    internal static string? Executable =>
#if CLASSIC_NATIVE
        RegistrationFixture.Executable ??
#endif
        Environment.ProcessPath;

    internal static bool IsTrayLaunch(string[] args) => OperatingSystem.IsWindows() && args is ["--tray"];

    private static string Launcher()
    {
        string path = Executable ?? throw new IOException("无法读取程序路径。");
        var bin = new DirectoryInfo(AppContext.BaseDirectory);
        if (PortableLaunch.Managed)
        {
            var root = PortableLaunch.ManagedBundle ? bin.Parent?.Parent?.Parent : bin.Parent;
            if (root == null) throw new IOException("找不到便携包启动目录。");
            path = Path.Combine(root.FullName, "host", OperatingSystem.IsWindows() ? "FlyPin.Host.exe" : "FlyPin.Host");
        }
        else if (Path.GetFileNameWithoutExtension(path).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            throw new IOException("请使用 FlyPin 应用启动后设置登录启动。");
        else if (OperatingSystem.IsMacOS() && FlyPin.Updates.BundleProfile.Root != null)
            path = bin.Parent!.Parent!.FullName;
        else if (OperatingSystem.IsLinux())
        {
            // Never register the AppImage's ephemeral inner executable.
            string? mount = Environment.GetEnvironmentVariable("APPDIR");
            if (!string.IsNullOrEmpty(mount) && Path.IsPathFullyQualified(mount) &&
                Path.GetFullPath(mount) != "/" && Inside(path, mount))
            {
                path = Environment.GetEnvironmentVariable("APPIMAGE") ?? throw new IOException(Temporary);
                if (!Path.IsPathFullyQualified(path) || Inside(path, mount)) throw new IOException(Temporary);
            }
            else if (path == "/opt/flypin/FlyPin.Save" && File.Exists("/usr/bin/flypin") &&
                File.ResolveLinkTarget("/usr/bin/flypin", true)?.FullName == path)
                path = "/usr/bin/flypin";
        }
        path = Path.GetFullPath(path);
        if (Inside(path, Path.GetTempPath()) || (!OperatingSystem.IsWindows() &&
            (path.StartsWith("/tmp/") || path.StartsWith("/var/tmp/") || path.StartsWith("/run/user/") ||
             path.Contains("/.mount_") || path.Contains("/AppTranslocation/") || path.StartsWith("/Volumes/"))))
            throw new IOException(Temporary);
        if (OperatingSystem.IsMacOS() && path.EndsWith(".app", StringComparison.OrdinalIgnoreCase) &&
            Directory.Exists(path)) return path;
        if (!File.Exists(path)) throw new IOException("请确认 FlyPin 启动程序仍在原目录。");
        if (!OperatingSystem.IsWindows() && (File.GetUnixFileMode(path) &
            (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) == 0)
            throw new IOException("FlyPin 启动程序没有执行权限。");
        return path;
    }

    private static (string Path, byte[] Contents) UserFile(string launcher)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!Path.IsPathFullyQualified(home)) throw new IOException("无法确定用户目录。");
        if (OperatingSystem.IsMacOS())
            return (Path.Combine(home, "Library", "LaunchAgents", LoginEntry.Label + ".plist"),
                Encoding.UTF8.GetBytes(LoginEntry.Mac(launcher, PortableLaunch.Managed)));
        if (!OperatingSystem.IsLinux()) throw new IOException("当前系统暂不支持登录启动。");
        string? config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (string.IsNullOrEmpty(config) || !Path.IsPathFullyQualified(config)) config = Path.Combine(home, ".config");
        return (Path.Combine(config, "autostart", LoginEntry.Label + ".desktop"),
            Encoding.UTF8.GetBytes(LoginEntry.Linux(launcher, PortableLaunch.Managed)));
    }

    // null reads the current registration without creating keys or directories.
    private static bool Registration(bool? requested)
    {
        string launcher = Launcher();
        if (OperatingSystem.IsWindows())
        {
            string expected = LoginEntry.Windows(launcher, PortableLaunch.Managed);
            using var key = requested == true ? Registry.CurrentUser.CreateSubKey(RunKey) :
                Registry.CurrentUser.OpenSubKey(RunKey, writable: requested.HasValue);
            if (key == null) return false;
            bool present = key.GetValueNames().Contains(Name, StringComparer.OrdinalIgnoreCase);
            if (present)
            {
                // An in-place upgrade from 1.0.1 may still have the explicit
                // tray switch. Never take ownership of another copy's command.
                string? actual = key.GetValue(Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                bool oldTray = !PortableLaunch.Managed &&
                    string.Equals(actual, expected + " --tray", StringComparison.OrdinalIgnoreCase);
                if (key.GetValueKind(Name) != RegistryValueKind.String ||
                    !oldTray && !string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                    throw new IOException(Conflict);
            }
            if (requested == true && !present) key.SetValue(Name, expected, RegistryValueKind.String);
            if (requested == false && present) key.DeleteValue(Name);
            return requested ?? present;
        }

        var (path, contents) = UserFile(launcher);
        var file = new FileInfo(path);
        if (file.LinkTarget != null || Directory.Exists(path)) throw new IOException(Conflict);
        if (file.Exists)
        {
            if (file.Length != contents.Length || !File.ReadAllBytes(path).AsSpan().SequenceEqual(contents))
                throw new IOException(Conflict);
            if (requested == false) File.Delete(path);
            return requested ?? true;
        }
        if (requested != true) return false;

        string parent = file.DirectoryName!;
        Directory.CreateDirectory(parent, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string temporary = Path.Combine(parent, ".flypin-" + Guid.NewGuid().ToString("N"));
        using var stream = new FileStream(temporary, new FileStreamOptions {
            Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
        });
        try
        {
            stream.Write(contents);
            stream.Close();
            File.Move(temporary, path, overwrite: false);
        }
        catch { File.Delete(temporary); throw; }
        return true;
    }

    internal static (bool Enabled, string? Unavailable) Read()
    {
        try { return (Registration(null), null); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            System.Security.SecurityException or ArgumentException or NotSupportedException)
        {
            return (false, error.Message);
        }
    }

    internal static void Set(bool enabled) => Registration(enabled);
}
