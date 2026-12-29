using System.Buffers.Binary;
using System.Diagnostics;
using System.Text.Json;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace FlyPin.Desktop;

internal enum DesktopAction : byte { Capture = 1, Open = 2, Custom = 3, Copy = 4, Pin = 5, Restore = 6, ClosePins = 7, UnsupportedDocument = 8 }

// Scope activation to one installation, desktop and OS user. Shortcuts are still
// one byte. Document requests use a separate, bounded list of local file paths.
internal sealed class DesktopActivation : IDisposable
{
    private readonly string name;
    private readonly Mutex owner;
    private readonly CancellationTokenSource stop = new();
    private Task? listener;
    internal bool IsOwner { get; }

    [DllImport("kernel32", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share,
        nint security, FileMode disposition, uint flags, nint template);
    [DllImport("kernel32", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder buffer,
        uint capacity, uint flags);

    private static string WindowsDirectoryScope(string scope)
    {
        // Both AppContext.BaseDirectory and the managed host normally use
        // the on-disk spelling plus one trailing separator. Keep that address
        // compatible with running builds. Do not fold distinct case-sensitive
        // directories, profile identifiers or links into a shared owner.
        string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(scope));
        const uint directoryHandle = 0x02000000; // FILE_FLAG_BACKUP_SEMANTICS
        using var directory = CreateFileW(path, 0, FileShare.ReadWrite | FileShare.Delete,
            0, FileMode.Open, directoryHandle, 0);
        if (!directory.IsInvalid)
        {
            var buffer = new StringBuilder(path.Length + 16);
            uint count = GetFinalPathNameByHandleW(directory, buffer, (uint)buffer.Capacity, 0);
            if (count > 0 && count < buffer.Capacity)
            {
                var actual = buffer.ToString();
                if (actual.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) actual = @"\\" + actual[8..];
                else if (actual.StartsWith(@"\\?\", StringComparison.Ordinal)) actual = actual[4..];
                if (string.Equals(actual, path, StringComparison.OrdinalIgnoreCase)) path = actual;
            }
        }
        return Path.EndsInDirectorySeparator(path) ? path : path + Path.DirectorySeparatorChar;
    }

    private static string Address(string scope)
    {
        if (OperatingSystem.IsWindows() && Path.IsPathFullyQualified(scope))
            scope = WindowsDirectoryScope(scope);
        var session = OperatingSystem.IsWindows() ? Process.GetCurrentProcess().SessionId.ToString()
            : Environment.GetEnvironmentVariable("WAYLAND_DISPLAY") ?? Environment.GetEnvironmentVariable("DISPLAY");
        var key = Encoding.UTF8.GetBytes($"{Environment.UserName}\n{session}\n{scope}");
        return "fp-" + Convert.ToHexString(SHA256.HashData(key).AsSpan(0, 10));
    }

    // The managed launcher must only contact an existing editor. Never take
    // the single-instance mutex away from the application about to start.
    internal static DesktopActivation? ConnectExisting(string scope)
    {
        string name = Address(scope);
        return Mutex.TryOpenExisting(name, out var existing) ? new DesktopActivation(name, existing) : null;
    }

    private DesktopActivation(string name, Mutex existing)
    {
        this.name = name;
        owner = existing;
    }

    internal DesktopActivation(string scope)
    {
        name = Address(scope);
        owner = new Mutex(false, name);
        try { IsOwner = owner.WaitOne(0); }
        catch (AbandonedMutexException) { IsOwner = true; }
    }

    private const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;

    private const byte Documents = 0x80, PinDocuments = 0x81;
    private const int MaxBytes = 256 * 1024;
    internal const int MaxDocuments = 20;

    internal static bool LocalDocument(string? path)
    {
        if (path is not { Length: > 0 and <= 32767 } || path.Any(char.IsControl) || path.Contains("://", StringComparison.Ordinal) ||
            !Path.IsPathFullyQualified(path) || path.StartsWith("//", StringComparison.Ordinal) ||
            path.StartsWith(@"\\", StringComparison.Ordinal)) return false;
        if (OperatingSystem.IsWindows() &&
            (path.Length < 3 || path[1] != ':' || path.AsSpan(2).IndexOfAny(":*?\"<>|") >= 0)) return false;
        return IsImage(path) || Path.GetExtension(path).ToLowerInvariant() is ".flypin" or ".mp4" or ".webm";
    }

    internal static bool IsImage(string path) => Path.GetExtension(path).ToLowerInvariant() is
        ".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp" or ".gif" or ".ico" or ".tif" or ".tiff";

    // Preserve the command installed by the original Windows Explorer menu.
    internal static string[]? DocumentArguments(string[] args, out bool pin)
    {
        pin = args is ["--pin-file", ..];
        var paths = LocalArguments(pin ? args[1..] : args);
        return pin && paths != null && !paths.All(IsImage) ? null : paths;
    }

    internal static string[]? LocalArguments(string[] args)
    {
        if (args.Length is < 1 or > MaxDocuments ||
            args.Any(p => p.StartsWith("--", StringComparison.Ordinal) || p.Contains("://", StringComparison.Ordinal)))
            return null;
        try
        {
            var files = args.Select(p => Path.GetFullPath(p)).ToArray();
            if (!files.All(LocalDocument)) return null;
            var unique = files.Distinct(OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).ToArray();
            return JsonSerializer.SerializeToUtf8Bytes(unique).Length <= MaxBytes ? unique : null;
        }
        catch (Exception e) when (e is ArgumentException or IOException or NotSupportedException) { return null; }
    }

    internal Task<int> Forward(DesktopAction action) => Send([(byte)action]);

    internal Task<int> ForwardDocuments(string[] files, bool pin = false)
    {
        if (files.Length is < 1 or > MaxDocuments || !files.All(LocalDocument) ||
            (pin && !files.All(IsImage))) return Task.FromResult(2);
        var body = JsonSerializer.SerializeToUtf8Bytes(files);
        if (body.Length > MaxBytes) return Task.FromResult(2);
        var command = new byte[5 + body.Length];
        command[0] = pin ? PinDocuments : Documents;
        BinaryPrimitives.WriteInt32LittleEndian(command.AsSpan(1), body.Length);
        body.CopyTo(command, 5);
        return Send(command);
    }

    private async Task<int> Send(byte[] command)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, Options);
            await pipe.ConnectAsync(timeout.Token);
            await pipe.WriteAsync(command, timeout.Token);
            byte[] response = new byte[1];
            await pipe.ReadExactlyAsync(response, timeout.Token);
            return response[0] == command[0] ? 0 : 2;
        }
        catch (Exception e) when (e is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"无法连接当前 FlyPin 窗口。{e.Message}");
            return 2;
        }
    }

    internal void Listen(Action<DesktopAction> activate, Action<string[], bool>? openFiles = null)
    {
        if (!IsOwner || listener != null) throw new InvalidOperationException();
        listener = Task.Run(async () => {
            var token = stop.Token;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1,
                        PipeTransmissionMode.Byte, Options);
                    await pipe.WaitForConnectionAsync(token);
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(2));
                    byte[] command = new byte[1];
                    await pipe.ReadExactlyAsync(command, timeout.Token);
                    if (command[0] is Documents or PinDocuments && openFiles != null)
                    {
                        var header = new byte[4];
                        await pipe.ReadExactlyAsync(header, timeout.Token);
                        int size = BinaryPrimitives.ReadInt32LittleEndian(header);
                        if (size is < 1 or > MaxBytes) continue;
                        var body = new byte[size];
                        await pipe.ReadExactlyAsync(body, timeout.Token);
                        var files = JsonSerializer.Deserialize<string[]>(body);
                        if (files is not { Length: > 0 and <= MaxDocuments } || !files.All(LocalDocument)) continue;
                        bool pin = command[0] == PinDocuments;
                        if (pin && !files.All(IsImage)) continue;
                        openFiles(files, pin);
                    }
                    else
                    {
                        var action = (DesktopAction)command[0];
                        if (!Enum.IsDefined(action)) continue;
                        activate(action);
                    }
                    await pipe.WriteAsync(command, timeout.Token);
                }
                catch (JsonException) { }
                catch (OperationCanceledException) { }
                catch (IOException) { await Task.Delay(80); }
            }
        });
    }

    public void Dispose()
    {
        stop.Cancel();
        try { listener?.GetAwaiter().GetResult(); }
        finally
        {
            stop.Dispose();
            if (IsOwner) owner.ReleaseMutex();
            owner.Dispose();
        }
    }
}
