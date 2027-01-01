using System.IO.Compression;
using System.Text.Json.Nodes;
using FlyPin.Core;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal Task<string> RunDesktopCase(string directory, CancellationToken stop) => Task.Run(() =>
    {
        string sample = Environment.GetEnvironmentVariable("FLYPIN_FIXTURE_ZIP")
            ?? throw new InvalidOperationException("Supply a Windows desktop portable ZIP");
        string payload = Path.Combine(directory, "payload");
        ZipFile.ExtractToDirectory(sample, payload);
        var full = RuntimeRepair.ScanDesktop(payload, stop);
        var ready = RecordingAvailability.Inspect(payload);
        if (full.Damaged.Length != 0 || full.RequiresFullPackage || !ready.CanRecord || ready.Audio != null)
            throw new Exception($"Unexpected gaps in complete fixture {ready} " +
                string.Join(", ", full.Damaged.Concat(full.Unlisted).Concat(full.Application)));

        const string audio = "env/recorder/NAudio.Wasapi.dll";
        const string backend = "env/recorder/FlyPin.Recording.runtimeconfig.json";
        const string wasm = "env/ocr/tesseract-core-lstm.wasm";
        void Hide(string name)
        {
            string path = Path.Combine(payload, name);
            File.Move(path, path + ".removed");
        }
        Hide(audio);
        var silent = RecordingAvailability.Inspect(payload);
        if (!silent.CanRecord || silent.Audio != audio) throw new Exception("Lost silent recording");
        Hide(backend);
        var unavailable = RecordingAvailability.Inspect(payload);
        if (!unavailable.Included || unavailable.CanRecord || unavailable.Recovery != backend)
            throw new Exception($"Missing recording repair route {unavailable}");

        Hide("zxing.dll");
        string path = Path.Combine(payload, "env/runtime-manifest.json");
        var manifest = JsonNode.Parse(File.ReadAllBytes(path))!;
        var files = manifest["files"]!.AsArray();
        files.Remove(files.Single(item => item!["path"]!.GetValue<string>() == wasm));
        File.WriteAllText(path, manifest.ToJsonString());
        var gaps = RuntimeRepair.ScanDesktop(payload, stop);
        if (!gaps.RequiresFullPackage || !gaps.Unlisted.SequenceEqual([wasm]) ||
            !gaps.Application.SequenceEqual(["zxing.dll"]) ||
            !gaps.Damaged.ToHashSet().SetEquals([audio, backend]))
            throw new Exception("Incorrect repair scope " +
                string.Join(", ", gaps.Damaged.Concat(gaps.Unlisted).Concat(gaps.Application)));
        return "complete ZIP, silent audio fallback, recording repair route, missing runtime, unlisted OCR and application dependency";
    }, stop);
}
