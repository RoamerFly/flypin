using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace FlyPin.Desktop;

// Scope shortcuts to one installation and desktop. Only an action byte crosses
// the pipe. No file names, image data, or arbitrary commands are accepted.
internal sealed class DesktopActivation : IDisposable
{
    private readonly string name;
    private readonly Mutex owner;
    private readonly CancellationTokenSource stop = new();
    private Task? listener;
    internal bool IsOwner { get; }

    internal DesktopActivation(string scope)
    {
        var session = OperatingSystem.IsWindows() ? Process.GetCurrentProcess().SessionId.ToString()
            : Environment.GetEnvironmentVariable("WAYLAND_DISPLAY") ?? Environment.GetEnvironmentVariable("DISPLAY");
        var key = Encoding.UTF8.GetBytes($"{Environment.UserName}\n{session}\n{scope}");
        name = "fp-" + Convert.ToHexString(SHA256.HashData(key).AsSpan(0, 10));
        owner = new Mutex(false, name);
        try { IsOwner = owner.WaitOne(0); }
        catch (AbandonedMutexException) { IsOwner = true; }
    }

    private const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;

    internal async Task<int> Forward(bool capture)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, Options);
            await pipe.ConnectAsync(timeout.Token);
            byte[] command = [capture ? (byte)1 : (byte)2];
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

    internal void Listen(Action<bool> activate)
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
                    if (command[0] is not (1 or 2)) continue;
                    activate(command[0] == 1);
                    await pipe.WriteAsync(command, timeout.Token);
                }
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
