using System.Diagnostics;
using System.Net.Sockets;
using Tmds.DBus.Protocol;

namespace FlyPin.Desktop;

// M1: keep the native selection owner independent of Avalonia's stream adapter.
// Only send bytes on stdin. Never put clipboard data in argv or a temporary file.
internal static class GnomeClipboard
{
    private static string? FindHelper()
    {
        var helper = Path.Combine(AppContext.BaseDirectory, "env", "bin", "wl-copy");
        // Old or development layouts might only have the distribution helper.
        if (!File.Exists(helper) && File.Exists("/usr/bin/wl-copy")) helper = "/usr/bin/wl-copy";
        if (!File.Exists(helper) || OperatingSystem.IsLinux() &&
            (File.GetUnixFileMode(helper) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) == 0)
            return null;
        return helper;
    }

    // A standalone Mutter session may have no desktop label. A session bus
    // can also be shared with a nested compositor such as Weston. Only use
    // the bridge if the current display and the Mutter service have one owner.
    internal static async ValueTask<bool> UsesUnlabelledMutter()
    {
        string? Env(string name) => Environment.GetEnvironmentVariable(name);
        if (!OperatingSystem.IsLinux() || !string.IsNullOrEmpty(Env("XDG_CURRENT_DESKTOP")) ||
            !string.IsNullOrEmpty(Env("DISPLAY")) || !string.IsNullOrEmpty(Env("WAYLAND_SOCKET")) ||
            Env("WAYLAND_DISPLAY") is not { Length:>0 } display) return false;
        try
        {
            if (FindHelper() == null || DBusAddress.Session is not { } address) return false;
            if (!Path.IsPathFullyQualified(display))
            {
                if (Path.GetFileName(display) != display || Env("XDG_RUNTIME_DIR") is not { } runtime ||
                    !Path.IsPathFullyQualified(runtime)) return false;
                display = Path.Combine(runtime, display);
            }
            using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(350));
            using var bus = new DBusConnection(address);
            await bus.ConnectAsync().AsTask().WaitAsync(timeout.Token).ConfigureAwait(false);
            uint owner = await bus.CallMethodAsync(OwnerQuery(bus),
                static (response, _) => response.GetBodyReader().ReadUInt32())
                .WaitAsync(timeout.Token).ConfigureAwait(false);
            if (owner == 0) return false;
            using var socket = new Socket(AddressFamily.Unix,SocketType.Stream,ProtocolType.Unspecified);
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(display),timeout.Token).ConfigureAwait(false);
            // Linux SOL_SOCKET/SO_PEERCRED returns pid, uid, gid (three native
            // 32-bit words). No protocol messages are sent on this connection.
            const int socketLevel = 1, peerCredentials = 17;
            var credentials = new byte[12];
            return socket.GetRawSocketOption(socketLevel,peerCredentials,credentials) == credentials.Length &&
                BitConverter.ToUInt32(credentials) == owner;
        }
        catch (Exception) { return false; } // The native offer remains the default.
    }

    private static MessageBuffer OwnerQuery(DBusConnection bus)
    {
        const string service = "org.freedesktop.DBus";
        using var writer = bus.GetMessageWriter();
        writer.WriteMethodCallHeader(service,"/org/freedesktop/DBus",service,"GetConnectionUnixProcessID","s");
        writer.WriteString("org.gnome.Mutter.DisplayConfig");
        return writer.CreateMessage();
    }

    internal static async Task Publish(string mime, byte[] bytes)
    {
        var helper = FindHelper() ??
            throw new IOException("GNOME 剪贴板助手无法运行。请在设置中检查和修复组件 env/bin/wl-copy。");
        var info = new ProcessStartInfo(helper)
        {
            RedirectStandardInput = true,
            UseShellExecute = false,
            ArgumentList = { "--type", mime }
        };
        // wl-clipboard 2.2.1 pipes stdin through cat. A desktop launcher
        // may supply no PATH, or one containing the current directory. Only
        // resolve the helper's tools in system directories, never change FlyPin's PATH.
        info.Environment["PATH"] = "/usr/bin:/bin";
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
