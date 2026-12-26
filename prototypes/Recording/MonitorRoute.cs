using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

// Follow the local output on the desktop, keep fixture routing isolated.
// Never change another application's stream or the user's default device.
internal sealed class MonitorRoute(bool desktop)
{
    private readonly string streamName = "flypin-" + Guid.NewGuid().ToString("N");
    internal string Stream => streamName;

    private static async Task<string> Query(params string[] args)
    {
        var info = new ProcessStartInfo("pactl")
        {
            RedirectStandardOutput = true, UseShellExecute = false
        };
        // An explicit libpulse default would hide the server-side switch.
        info.Environment.Remove("PULSE_SINK");
        info.Environment.Remove("PULSE_SOURCE");
        info.Environment["LC_ALL"] = "C";
        foreach (string arg in args) info.ArgumentList.Add(arg);
        using var command = Process.Start(info) ?? throw new IOException("Audio server unavailable");
        try
        {
            var output = command.StandardOutput.ReadToEndAsync();
            await command.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3));
            if (command.ExitCode != 0) throw new IOException("Audio routing failed");
            return (await output).Trim();
        }
        finally { if (!command.HasExited) { command.Kill(); command.WaitForExit(); } }
    }

    private async Task<(int Index, int Source)> Current(int pid)
    {
        using var list = JsonDocument.Parse(await Query("-f", "json", "list", "source-outputs"));
        foreach (var stream in list.RootElement.EnumerateArray())
        {
            var props = stream.GetProperty("properties");
            if (!props.TryGetProperty("media.name", out var name) || name.GetString() != streamName ||
                !props.TryGetProperty("application.process.id", out var process) ||
                process.ToString() != pid.ToString(CultureInfo.InvariantCulture)) continue;
            return (stream.GetProperty("index").GetInt32(), stream.GetProperty("source").GetInt32());
        }
        throw new IOException("Recording monitor disconnected");
    }

    internal static async Task<string> DefaultMicrophone()
    {
        var name = await Query("get-default-source");
        if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl) ||
            name.EndsWith(".monitor", StringComparison.Ordinal))
            throw new IOException("没有可用的默认麦克风。");
        return name;
    }

    internal async Task<string> DefaultOutput()
    {
        var target = await Query("get-default-sink");
        if (string.IsNullOrWhiteSpace(target) || target.Any(char.IsControl) ||
            (!desktop && target is not ("flypin_test" or "flypin_second")))
            throw new IOException("Unexpected output in isolated session");
        return target;
    }

    // Short-lived fixture. A desktop backend should subscribe to graph changes.
    internal async Task Watch(Process encoder, string previous, CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(200));
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
            {
                string target = await DefaultOutput();
                if (target == previous || stop.IsCancellationRequested) continue;
                await Move(encoder, target);
                previous = target;
                Console.WriteLine("MONITOR " + target);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    private async Task Move(Process encoder, string target)
    {
        using var sources = JsonDocument.Parse(await Query("-f", "json", "list", "sources"));
        var desired = sources.RootElement.EnumerateArray()
            .Single(s => s.GetProperty("name").GetString() == target + ".monitor")
            .GetProperty("index").GetInt32();
        var current = await Current(encoder.Id);
        if (current.Source != desired)
        {
            await Query("move-source-output", current.Index.ToString(CultureInfo.InvariantCulture),
                        target + ".monitor");
            for (int i = 0; i < 20; i++)
            {
                await Task.Delay(50);
                if ((await Current(encoder.Id)).Source == desired) return;
            }
            throw new IOException("Output switch was not applied");
        }
    }
}
