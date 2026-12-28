using System.Diagnostics;

namespace FlyPin.Desktop;

// M1: keep the native selection owner independent of Avalonia's stream adapter.
// Only send bytes on stdin. Never put clipboard data in argv or a temporary file.
internal static class GnomeClipboard
{
    internal static async Task Publish(string mime, byte[] bytes)
    {
        var helper = Path.Combine(AppContext.BaseDirectory, "env", "bin", "wl-copy");
        // Old or development layouts might only have the distribution helper.
        if (!File.Exists(helper) && File.Exists("/usr/bin/wl-copy")) helper = "/usr/bin/wl-copy";
        if (!File.Exists(helper) || OperatingSystem.IsLinux() &&
            (File.GetUnixFileMode(helper) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) == 0)
            throw new IOException("GNOME 剪贴板助手无法运行。请在设置中检查和修复组件 env/bin/wl-copy。");
        var info = new ProcessStartInfo(helper)
        {
            RedirectStandardInput = true,
            UseShellExecute = false,
            ArgumentList = { "--type", mime }
        };
        using var owner = new Process { StartInfo = info };
        try
        {
            if (!owner.Start()) throw new IOException("无法启动剪贴板组件。");
        }
        catch (System.ComponentModel.Win32Exception error)
        {
            throw new IOException("无法启动 GNOME 剪贴板助手。请检查组件及目录执行权限。", error);
        }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        try
        {
            await owner.StandardInput.BaseStream.WriteAsync(bytes, timeout.Token);
            owner.StandardInput.Close();
            await owner.WaitForExitAsync(timeout.Token);
            if (owner.ExitCode != 0) throw new IOException($"系统剪贴板写入失败 ({owner.ExitCode})。");
        }
        catch (OperationCanceledException)
        {
            if (!owner.HasExited) owner.Kill(entireProcessTree: true);
            throw new IOException("等待系统剪贴板超时。");
        }
    }
}
