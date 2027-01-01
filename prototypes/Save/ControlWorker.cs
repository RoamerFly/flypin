using Avalonia;
using System.Diagnostics;

namespace FlyPin.Desktop;

internal readonly record struct SnapWindow(nint Handle,uint ProcessId,PixelRect Bounds,uint ThreadId=0);

internal static partial class DesktopCapture
{
    internal static int RunControlWorker()
    {
        if (!Console.IsOutputRedirected || !Console.IsInputRedirected) return 2;
        if (OperatingSystem.IsMacOS())
        {
            try { return MacPointer.CollectControls(); }
            catch (Exception) { return 4; }
        }
        if (OperatingSystem.IsLinux() && !UsesPortal)
        {
            try { return CollectAtSpi(); }
            catch (Exception) { return 4; }
        }
        if (!OperatingSystem.IsWindows()) return 2;
        // The application entry point is STA. UI Automation runs on a separate MTA thread.
        try { return Task.Run(CollectControls).GetAwaiter().GetResult(); }
        catch (Exception) { return 4; }
    }

    internal static async Task<List<PixelRect>> ReadControls(SnapWindow window,CancellationToken token,
        int timeoutMs = 900) => (await ProbeControls(window,token,timeoutMs)).Boxes;

    internal static async Task<(List<PixelRect> Boxes,bool Denied)> ProbeControls(SnapWindow window,CancellationToken token,
        int timeoutMs = 900)
    {
        token.ThrowIfCancellationRequested();
        if (OperatingSystem.IsWindows() && !SameSnapWindow(window)) return ([],false);
        var exe = Environment.ProcessPath ?? throw new IOException();
        var start = new ProcessStartInfo(exe) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true
        };
        if (Path.GetFileNameWithoutExtension(exe) == "dotnet") start.ArgumentList.Add(typeof(Program).Assembly.Location);
        start.ArgumentList.Add("--snap-controls");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(timeoutMs);
        using var worker = Process.Start(start) ?? throw new IOException();
        using var stop = timeout.Token.Register(() => {
            try { if (!worker.HasExited) worker.Kill(); }
            catch (Exception) { }
        });
        try
        {
            using (var writer = new BinaryWriter(worker.StandardInput.BaseStream))
            {
                writer.Write((long)window.Handle);
                writer.Write(window.ProcessId);
                if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
                {
                    writer.Write(window.Bounds.X);
                    writer.Write(window.Bounds.Y);
                    writer.Write(window.Bounds.Width);
                    writer.Write(window.Bounds.Height);
                }
            }
            using var data = new MemoryStream();
            await worker.StandardOutput.BaseStream.CopyToAsync(data,timeout.Token);
            await worker.WaitForExitAsync(timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();
            if (OperatingSystem.IsMacOS() && worker.ExitCode==MacPointer.AxUnavailableExit)
                throw new OperationCanceledException("macOS accessibility provider unavailable",token);
            bool denied=OperatingSystem.IsWindows() && worker.ExitCode==RestrictedControlsExit ||
                OperatingSystem.IsMacOS() && worker.ExitCode==MacPointer.AxDeniedExit;
            if ((OperatingSystem.IsWindows() && !SameSnapWindow(window)) || (worker.ExitCode!=0 && !denied) ||
                data.Length%16!=0 || data.Length>16*SnapBox.Limit) return ([],false);
            data.Position = 0;
            using var reader = new BinaryReader(data);
            var controls = new List<PixelRect>();
            while (data.Position<data.Length)
                controls.Add(new(reader.ReadInt32(),reader.ReadInt32(),reader.ReadInt32(),reader.ReadInt32()));
            return (controls,denied);
        }
        catch (IOException) when (timeout.IsCancellationRequested)
        {
            throw new OperationCanceledException(timeout.Token);
        }
        finally
        {
            if (!worker.HasExited)
            {
                worker.Kill();
                await worker.WaitForExitAsync();
            }
        }
    }
}
