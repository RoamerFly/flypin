using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace FlyPin.Desktop;

// Only a loose desktop installation may replace individual files. The enclosing
// package, its installer and the user's profile have separate ownership.
internal sealed record ComponentInstallation(string Kind, string? Folder, string Recovery, string? RepairZip = null)
{
    private static readonly string Version = typeof(SaveWindow).Assembly.GetName().Version!.ToString(3);
    internal string[] UpdateFormats { get; init; } = [];
    internal string Label => $"FlyPin {Version}  ·  {Kind}  ·  {RuntimeInformation.RuntimeIdentifier}";

    internal static ComponentInstallation Detect(string root)
    {
        var bin = new DirectoryInfo(root);
        if (OperatingSystem.IsMacOS())
        {
            var bundle = bin;
            while (bundle != null && !bundle.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase))
                bundle = bundle.Parent;
            string rid = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "osx-arm64" : "osx-x64";
            return new(PortableLaunch.ManagedBundle ? "macOS 托管应用" : "macOS 应用",
                bundle?.Parent?.FullName ?? bin.FullName, PortableLaunch.ManagedBundle
                    ? "使用原渠道提供的同版本、同架构完整托管包恢复，保留现有用户资料和回退备份。不要修改应用包内部文件，以免破坏签名。"
                    : $"从原渠道取得 FlyPin-{Version}-{rid}.dmg 或同版 ZIP。用其中完整、签名可信的 FlyPin.app 替换应用，不要单独改动包内文件。")
                { UpdateFormats = PortableLaunch.ManagedBundle ? ["zip"] : ["dmg", "zip"] };
        }

        bool windows = OperatingSystem.IsWindows();
        string zip = windows ? $"FlyPin-Desktop-{Version}-Windows-x64-portable.zip"
                             : $"FlyPin-{Version}-linux-x64-components.zip";
        if (windows)
        {
            if (File.Exists(Path.Combine(root, ".flypin-install.lock")) || Directory.Exists(Path.Combine(root, ".flypin-install")))
                return new("Windows 安装版", bin.FullName, "安装可能尚未完成。请等待安装程序结束后重新检查。若上次安装中断，使用原安装程序恢复，保留安装事务目录。");
            if (File.Exists(Path.Combine(root, ".flypin-desktop-install")) || File.Exists(Path.Combine(root, "Uninstall.exe")))
                return new("Windows 安装版", bin.FullName,
                    $"请用原安装程序 FlyPin-Desktop-{Version}-Windows-x64-installer.exe 在原位置重新安装。保留 env/data。", zip) { UpdateFormats = ["nsis"] };
        }
        else if (OperatingSystem.IsLinux())
        {
            string? mount = Environment.GetEnvironmentVariable("APPDIR");
            bool mounted = !string.IsNullOrEmpty(mount) && Path.IsPathFullyQualified(mount) &&
                Path.GetFullPath(mount) != "/" &&
                bin.FullName.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(mount)) + "/", StringComparison.Ordinal);
            if (mounted || bin.FullName.Contains("/.mount_", StringComparison.Ordinal))
            {
                // The inner executable disappears on exit. Only offer the folder
                // of an existing outer image, never the transient mount.
                string? image = Environment.GetEnvironmentVariable("APPIMAGE");
                string? folder = image != null && Path.IsPathFullyQualified(image) &&
                    image.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase) && File.Exists(image)
                    ? Path.GetDirectoryName(Path.GetFullPath(image)) : null;
                return new("Linux AppImage", folder,
                    $"请从原渠道取得 FlyPin-{Version}-linux-x64.AppImage，替换原来的整个 AppImage 文件。保留用户数据目录，勿修改临时挂载目录。") { UpdateFormats = ["AppImage"] };
            }
            if (Path.TrimEndingDirectorySeparator(bin.FullName) == "/opt/flypin" ||
                bin.FullName.StartsWith("/usr/", StringComparison.Ordinal))
                return new("Linux 系统安装版", bin.FullName,
                    $"使用原软件包管理器重新安装 flypin。DEB 对应 flypin_{Version}-1_amd64.deb，RPM 对应 flypin-{Version}-1.x86_64.rpm。不要混用两种包或手动覆盖系统文件。")
                    { UpdateFormats = File.Exists("/etc/debian_version") ? ["deb"] :
                        File.Exists("/etc/redhat-release") ? ["rpm"] : ["deb", "rpm"] };
        }
        else return new("当前系统", bin.FullName, "请通过原安装渠道恢复完整应用。");

        string full = PortableLaunch.Managed
            ? $"FlyPin-Desktop-{Version}-" + (windows ? "win-x64-managed.zip" : "linux-x64-managed.tar.gz")
            : windows ? zip : $"FlyPin-{Version}-linux-x64.tar.gz";
        return new(PortableLaunch.Managed ? "托管便携版" : "便携版",
            PortableLaunch.Managed ? bin.Parent?.FullName : bin.FullName,
            $"将同版完整包 {full} 解压至新的可写目录。保留原目录和数据备份，确认新副本可用后再迁移资料。", zip) { UpdateFormats = [windows ? "zip" : "tar.gz"] };
    }

    [DllImport("libc", EntryPoint = "access", SetLastError = true)]
    private static extern int Access(string path, int mode);

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true,
        SetLastError = true)]
    private static extern SafeFileHandle OpenDirectory(string path, uint access, FileShare share,
        IntPtr security, FileMode mode, uint flags, IntPtr template);

    // Query rights without creating probe files during a read-only scan.
    private static bool Writable(string directory)
    {
        if (!OperatingSystem.IsWindows()) return OperatingSystem.IsLinux() && Access(directory, 3) == 0;
        // FILE_ADD_FILE | FILE_ADD_SUBDIRECTORY, OPEN_EXISTING, BACKUP_SEMANTICS | OPEN_REPARSE_POINT.
        using var handle = OpenDirectory(directory, 0x06, FileShare.ReadWrite | FileShare.Delete,
            IntPtr.Zero, FileMode.Open, 0x02200000, IntPtr.Zero);
        return !handle.IsInvalid;
    }

    internal string? Blocked(string root, string[] damaged)
    {
        if (RepairZip == null) return "此安装方式需要整体恢复。";
        const string readOnly = "组件目录只读或当前账户无法写入。";
        try
        {
            var env = new DirectoryInfo(Path.Combine(root, "env"));
            for (DirectoryInfo? dir = env; dir != null; dir = dir.Parent)
                if (!dir.Exists || dir.LinkTarget != null || dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    return "安装路径含有链接或目录不可用。";
            if (!Writable(env.FullName)) return readOnly;
            var checkedDirs = new HashSet<string>(StringComparer.Ordinal);
            foreach (string relative in damaged)
            {
                // The validated relative paths are supplied only by RuntimeRepair.Scan.
                var file = new FileInfo(Path.Combine(root, relative));
                if (OperatingSystem.IsWindows() && file.Exists && file.IsReadOnly) return "部分组件文件只读。";
                var parent = file.Directory;
                while (parent != null && !parent.Exists) parent = parent.Parent;
                if (parent == null || checkedDirs.Add(parent.FullName) && !Writable(parent.FullName)) return readOnly;
            }
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return readOnly; }
    }

    internal static void RequireWritable(string root, string[] damaged)
    {
        var installation = Detect(root);
        if (installation.Blocked(root, damaged) is string reason)
            throw new IOException(reason + installation.Recovery);
    }
}
