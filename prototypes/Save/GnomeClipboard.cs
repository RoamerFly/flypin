using System.Diagnostics;
using Avalonia.Controls;

namespace FlyPin.Desktop;

// M1: keep the native selection owner independent of Avalonia's stream adapter.
// Only send bytes on stdin. Never put clipboard data in argv or a temporary file.
internal static class GnomeClipboard
{
    internal static bool Required(Window window) =>
        OperatingSystem.IsLinux() &&
        window.PlatformImpl?.GetType().Assembly.GetName().Name == "Avalonia.Wayland" &&
        (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "")
            .Split(':').Contains("GNOME", StringComparer.OrdinalIgnoreCase);

    internal static async Task Publish(string mime, byte[] bytes)
    {
        var helper = Path.Combine(AppContext.BaseDirectory, "env", "bin", "wl-copy");
        if (!File.Exists(helper)) helper = "/usr/bin/wl-copy";
        if (!File.Exists(helper))
            throw new IOException("GNOME 剪贴板组件 wl-copy 缺失，请修复运行环境。");
        var info = new ProcessStartInfo(helper)
        {
            RedirectStandardInput = true,
            UseShellExecute = false,
            ArgumentList = { "--type", mime }
        };
        using var owner = Process.Start(info) ?? throw new IOException("无法启动剪贴板组件。");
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
