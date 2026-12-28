using FlyPin.Desktop;
using FlyPin.Updates;

internal static partial class Program
{
    private static string[]? LaunchDocuments(string[] args)
    {
        var paths = args is ["--launch", ..] ? args[1..] : args;
        if (paths.Length == 0) return null;
        // Resolve relative names before the editor is started with Live as its cwd.
        return DesktopActivation.LocalArguments(paths) ??
            throw new ArgumentException("请选择支持的本地图片、截图记录或视频，一次最多 20 个文件。");
    }

    private static string? LinuxProfileScope()
    {
        string? root = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (string.IsNullOrEmpty(root) || !Path.IsPathFullyQualified(root))
            root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile,
                Environment.SpecialFolderOption.DoNotVerify), ".local", "share");
        return Path.IsPathFullyQualified(root)
            ? "profile:" + Path.GetFullPath(Path.Combine(root, "FlyPin", "data")) : null;
    }

    // The host transaction lease is already held. A pending transaction must
    // still pass through recovery and the exclusive installation lease.
    private static async Task<int?> ForwardLaunch(string[]? documents)
    {
        if (Path.Exists(Path.Combine(Parent, ".FlyPin.flypin-pending")) || !File.Exists(Exe)) return null;
        RequireLauncher();
        if (File.Exists(Active) && File.GetAttributes(Active).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("锁文件不能是链接。");
        if (Win && !PortableRuntime.IsWindowsDesktop(Exe)) return null;

        string scope = Live + Path.DirectorySeparatorChar;
        using var current = DesktopActivation.ConnectExisting(scope);
        if (current != null) return await SendLaunch(current, documents);

        // A second click can arrive before the first process has created its
        // activation channel. Never take ownership of that mutex ourselves.
        // External Linux profiles may be shared by other installations, so
        // only consider that scope when this particular executable is running.
        if (!EditorRunning()) return null;
        string? external = Win ? null : LinuxProfileScope();
        for (int attempt = 0; attempt < 20; attempt++)
        {
            using var starting = DesktopActivation.ConnectExisting(scope) ??
                (external == null ? null : DesktopActivation.ConnectExisting(external));
            if (starting != null) return await SendLaunch(starting, documents);
            await Task.Delay(50);
        }
        throw new IOException("当前目录的 FlyPin 正在启动或退出，请稍后重试。");
    }

    private static async Task<int> SendLaunch(DesktopActivation editor, string[]? documents)
    {
        int result = documents == null ? await editor.Forward(DesktopAction.Open)
                                       : await editor.ForwardDocuments(documents);
        if (result != 0)
            Console.Error.WriteLine("未确认当前 FlyPin 窗口收到请求，请稍后重试。");
        return result;
    }
}
