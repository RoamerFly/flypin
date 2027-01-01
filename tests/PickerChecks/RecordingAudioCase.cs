using System.Diagnostics;
using System.Text.Json;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task<string> CheckRecordingAudio(string directory, CancellationToken stop)
    {
        await Task.Yield();
        stop.ThrowIfCancellationRequested();
        RecordingAudioDevice[] samples = [
            new("output-B", "USB 扬声器", true), new("output-A", "USB 扬声器", true),
            new("mic-1", "外接麦克风", false)
        ];
        var devices = JsonSerializer.Deserialize<RecordingAudioDevice[]>(JsonSerializer.Serialize(samples))!;
        var output = new RecordingAudioPicker.Choices(devices, true, "output-B");
        var input = new RecordingAudioPicker.Choices(devices, false, "mic-1");
        if (output.Selected != "output-B" || input.Selected != "mic-1" ||
            output.Box.Items.Count != 3 || input.Box.Items.Count != 2 ||
            Equals(output.Box.Items[1], output.Box.Items[2])) throw new IOException("Device labels or selected IDs lost");
        var selected = new RecordingAudioSelection(output.Selected, input.Selected);
        if (!selected.Matches(devices) || selected.Matches(devices.Skip(1)) ||
            new RecordingAudioSelection("mic-1", "output-A").Matches(devices))
            throw new IOException("Missing or wrong-direction endpoint accepted");
        var stale = new RecordingAudioPicker.Choices([], false, "mic-1");
        if (stale.CanApply) throw new IOException("Missing microphone fell back silently");
        stale.Box.SelectedIndex = 0;
        if (!stale.CanApply || stale.Selected != null) throw new IOException("Default unavailable with empty device list");
        foreach (var mode in new[] { (false, false), (false, true), (true, false), (true, true) })
        {
            // Build the command only. No device query, capture or environment changes.
            var info = new ProcessStartInfo("unused") { ArgumentList = { directory, "False", "--windows" } };
            info.Environment[RecordingAudioSelection.OutputKey] = "unrelated";
            info.Environment[RecordingAudioSelection.MicKey] = "unrelated";
            selected.ForMode(mode.Item1, mode.Item2).Configure(info);
            info.Environment.TryGetValue(RecordingAudioSelection.OutputKey, out var speaker);
            info.Environment.TryGetValue(RecordingAudioSelection.MicKey, out var mic);
            if (speaker != (mode.Item1 ? "output-B" : null) || mic != (mode.Item2 ? "mic-1" : null) ||
                info.ArgumentList[2] != (mode.Item1 || mode.Item2 ? RecordingAudioSelection.Flag : "--windows"))
                throw new IOException("Unexpected device selection in child environment");
        }
        return "Audio devices, duplicate names, missing microphone, default route and four recording modes";
    }
}
