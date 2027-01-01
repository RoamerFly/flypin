using System.IO.Compression;
using System.Text.Json.Nodes;
using FlyPin.Core;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal Task<string> RunDesktopCase(string directory, CancellationToken stop) => Task.Run(async () =>
    {
        string sample = Environment.GetEnvironmentVariable("FLYPIN_FIXTURE_ZIP")
            ?? throw new IOException("Supply a Windows desktop portable ZIP");
        string root = Path.Combine(directory, "音频依赖 " + Guid.NewGuid().ToString("N"));
        const string catalog = "env/runtime-manifest.json";
        const string core = "env/recorder/NAudio.Core.dll";
        const string wasapi = "env/recorder/NAudio.Wasapi.dll";
        // Only the recorder prerequisites are extracted, no OCR or editor libraries.
        Directory.CreateDirectory(Path.Combine(root, "env", "recorder"));
        Directory.CreateDirectory(Path.Combine(root, "env", "bin"));
        string[] prerequisites = [catalog, core, wasapi, "env/bin/ffmpeg.exe", "env/recorder/FlyPin.Recording.exe",
            "env/recorder/FlyPin.Recording.dll", "env/recorder/FlyPin.Recording.runtimeconfig.json",
            "env/recorder/FlyPin.Recording.deps.json", "env/recorder/hostfxr.dll", "env/recorder/hostpolicy.dll",
            "env/recorder/coreclr.dll", "env/recorder/clrjit.dll", "env/recorder/System.Private.CoreLib.dll",
            "env/recorder/System.Runtime.dll", "env/recorder/System.Diagnostics.Process.dll"];
        using (var zip = ZipFile.OpenRead(sample))
            foreach (string path in prerequisites)
            {
                stop.ThrowIfCancellationRequested();
                var entry = zip.GetEntry(path) ?? throw new IOException("Missing fixture entry " + path);
                entry.ExtractToFile(Path.Combine(root, path));
            }

        var clean = await RecordingAvailability.InspectForRecordingAsync(root, stop);
        if (!clean.CanRecord || clean.Audio != null)
            throw new IOException("Audio check unexpectedly rejected " + clean);
        using (var stream = File.Open(Path.Combine(root, wasapi), FileMode.Open, FileAccess.ReadWrite))
        {
            int value = stream.ReadByte();
            if (value < 0) throw new IOException("Empty WASAPI library");
            stream.Position = 0;
            stream.WriteByte((byte)(value ^ 1));
        }
        var damaged = await RecordingAvailability.InspectForRecordingAsync(root, stop);
        if (damaged.Audio != wasapi || !damaged.CanRecord)
            throw new IOException("Same-size WASAPI corruption must preserve silent recording " + damaged);

        string manifest = Path.Combine(root, catalog);
        var json = JsonNode.Parse(File.ReadAllBytes(manifest))!;
        var files = json["files"]!.AsArray();
        files.Remove(files.Single(item => item!["path"]!.GetValue<string>() == core));
        File.WriteAllText(manifest, json.ToJsonString());
        if (RuntimeRepair.FindDamagedComponents(root, [core, wasapi], stop) != core)
            throw new IOException("Unlisted first dependency was not reported");
        return "Audio prerequisites, same-size WASAPI damage, silent fallback and unlisted NAudio.Core";
    }, stop);
}
