using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

// Follow the local output on the desktop, keep fixture routing isolated.
// Never change another application's stream or the user's default device.
internal sealed class MonitorRoute(bool desktop, string? selectedOutput = null, string? selectedMic = null)
{
    private readonly string streamName = "flypin-" + Guid.NewGuid().ToString("N");
    internal string Stream => streamName;

    private static async Task<string> Query(params string[] args)
    {
        var info = new ProcessStartInfo(RecordingHost.AudioToolPath("pactl") ?? throw new IOException("找不到 pactl。"))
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

    // The recorder opens a sink through its monitor. Only advertise outputs
    // for which that source is actually available. IDs remain the unlocalized
    // Pulse names so changing the language does not change the route.
    internal static async Task<RecordingAudioDevice[]> ListDevices()
    {
        var listings = await Task.WhenAll(Query("-f", "json", "list", "sinks"),
            Query("-f", "json", "list", "sources"));
        using var sinks = JsonDocument.Parse(listings[0]);
        using var sources = JsonDocument.Parse(listings[1]);
        var microphones = new List<RecordingAudioDevice>();
        var monitors = new HashSet<string>(StringComparer.Ordinal);
        static string Label(JsonElement device, string name) =>
            device.TryGetProperty("description", out var description) && description.ValueKind == JsonValueKind.String &&
            description.GetString() is { Length: > 0 } text ? text : name;
        foreach (var source in sources.RootElement.EnumerateArray())
        {
            string? name = source.GetProperty("name").GetString();
            if (string.IsNullOrWhiteSpace(name)) continue;
            if (name.EndsWith(".monitor", StringComparison.Ordinal))
            {
                monitors.Add(name[..^".monitor".Length]);
                continue;
            }
            if (source.TryGetProperty("properties", out var props) &&
                props.TryGetProperty("device.class", out var kind) && kind.ToString() == "monitor") continue;
            microphones.Add(new RecordingAudioDevice(name, Label(source, name), false));
        }
        var result = new List<RecordingAudioDevice>();
        foreach (var sink in sinks.RootElement.EnumerateArray())
        {
            string? name = sink.GetProperty("name").GetString();
            if (name != null && monitors.Contains(name))
                result.Add(new RecordingAudioDevice(name, Label(sink, name), true));
        }
        result.AddRange(microphones);
        return result.Where(device => device.Valid).ToArray();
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
        if (desktop && selectedOutput != null) return selectedOutput;
        var target = await Query("get-default-sink");
        if (string.IsNullOrWhiteSpace(target) || target.Any(char.IsControl) ||
            (!desktop && target is not ("flypin_test" or "flypin_second")))
            throw new IOException("Unexpected output in isolated session");
        return target;
    }

    // Routing metadata can briefly disappear even while the encoder is receiving audio.
    internal async Task Watch(Process encoder, string previous, CancellationToken stop)
    {
        bool retrying = false;
        string? pinnedSource = selectedMic ?? (desktop && selectedOutput != null ? selectedOutput + ".monitor" : null);
        string channel = selectedMic != null ? "MIC" : "MONITOR";
        bool pinned = pinnedSource != null;
        int? sourceIndex = null;
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(pinned ? 750 : 200));
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
            {
                try
                {
                    if (pinned)
                    {
                        // A server may move a stream on default changes or unplug.
                        // Inspect only this encoder's stream. Re-open the selected
                        // source if moved instead of using a different input.
                        var current = await Current(encoder.Id);
                        if (current.Source != sourceIndex)
                        {
                            using var list = JsonDocument.Parse(await Query("-f", "json", "list", "sources"));
                            bool matched = list.RootElement.EnumerateArray().Any(s =>
                                s.GetProperty("index").GetInt32() == current.Source &&
                                s.GetProperty("name").GetString() == pinnedSource);
                            if (!matched)
                            {
                                if (!stop.IsCancellationRequested && !encoder.HasExited) encoder.Kill();
                                return;
                            }
                            sourceIndex = current.Source;
                        }
                        if (retrying) Console.Error.WriteLine(channel + "_CONNECTED");
                        retrying = false;
                        continue;
                    }
                    string target = await DefaultOutput();
                    if (stop.IsCancellationRequested || (target == previous && !retrying)) continue;
                    await Move(encoder, target);
                    if (retrying) Console.Error.WriteLine(channel + "_CONNECTED");
                    retrying = false;
                    if (target != previous) Console.WriteLine("MONITOR " + target);
                    previous = target;
                }
                catch (Exception e) when (e is IOException or TimeoutException or JsonException
                    or InvalidOperationException or KeyNotFoundException or FormatException
                    or System.ComponentModel.Win32Exception)
                {
                    if (stop.IsCancellationRequested || encoder.HasExited) return;
                    if (!retrying) Console.Error.WriteLine(channel + "_RETRY");
                    retrying = true;
                    await Task.Delay(400, stop);
                }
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
