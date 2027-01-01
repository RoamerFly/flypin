using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FlyPin.Core;

internal static class RepairChecks
{
    internal static void Run()
    {
        var folder = Directory.CreateTempSubdirectory("FlyPin-离线组件-");
        try
        {
            string root = folder.CreateSubdirectory("app").FullName;
            var zip = Path.Combine(folder.FullName, "offline.zip");
            var token = CancellationToken.None;
            var rid = OperatingSystem.IsWindows() ? "win-x64" : OperatingSystem.IsLinux() ? "linux-x64" :
                RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "osx-arm64" : "osx-x64";
            var node = OperatingSystem.IsWindows() ? "env/bin/node.exe" : "env/bin/node";
            const string manifest = "env/runtime-manifest.json";
            const string language = "env/ocr/models/eng.traineddata";
            const string recorder = "env/recorder/FlyPin.Recording.dll";
            const string user = "env/data/settings.xml";
            var content = new Dictionary<string, string> { [node] = "node", [language] = "language", [recorder] = "recorder" };
            string[] tools = OperatingSystem.IsLinux() ? [
                "env/bin/ffmpeg", "env/bin/wl-copy", "env/bin/flypin-capture-guard", "env/recorder/FlyPin.Recording", "env/recorder/createdump"
            ] : [];
            foreach (var tool in tools) content.Add(tool, "helper");
            string Local(string relative) => Path.Combine(root, relative);
            void Write(string name, string text)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Local(name))!);
                File.WriteAllText(Local(name), text);
            }
            var files = content.Select(kv => new {
                path = kv.Key, bytes = kv.Value.Length,
                sha256 = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(kv.Value)))
            }).ToArray();
            var spec = JsonSerializer.Serialize(new { version = 1, rid, files });
            void Package(bool corrupt = false, string? extra = null, bool link = false)
            {
                using var output = File.Create(zip);
                using var archive = new ZipArchive(output, ZipArchiveMode.Create);
                void Add(string name, string text, bool symbolic = false)
                {
                    var entry = archive.CreateEntry(name);
                    if (symbolic) entry.ExternalAttributes = unchecked((int)0xa1ff0000);
                    using var stream = entry.Open();
                    stream.Write(Encoding.UTF8.GetBytes(text));
                }
                Add(manifest, spec);
                foreach (var (path, value) in content)
                    Add(path, corrupt && path == language ? "mismatch" : value, link && path == language);
                if (extra != null) Add(extra, "ignored");
            }
            static void Reject(Action action)
            {
                try { action(); }
                catch (InvalidDataException) { return; }
                throw new IOException("Unsafe runtime repair accepted");
            }
            Write(manifest, spec.Replace(rid, "other-rid"));
            Reject(() => RuntimeRepair.Scan(root, token));
            Write(manifest, spec.Replace(language, user));
            Reject(() => RuntimeRepair.Scan(root, token));
            Write(manifest, spec);
            Write(user, "keep");
            Write(node, "bad!");
            Write(recorder, content[recorder]);
            if (OperatingSystem.IsLinux())
            {
                // Valid bytes without execute permission. Other Linux helpers
                // are missing entirely and the ZIP sets no execute bits.
                Write(tools[0], content[tools[0]]);
                File.SetUnixFileMode(Local(tools[0]), UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            var damaged = RuntimeRepair.Scan(root, token);
            if (damaged.Length != 2 + tools.Length || !damaged.Contains(node) || !damaged.Contains(language) ||
                tools.Any(tool => !damaged.Contains(tool)))
                throw new IOException("Incorrect damaged component list");
            foreach (var extra in new[] { user, "../outside", node.ToUpperInvariant() })
            {
                Package(extra: extra);
                Reject(() => RuntimeRepair.Repair(root, zip, token));
            }
            Package(link: true);
            Reject(() => RuntimeRepair.Repair(root, zip, token));
            Package(corrupt: true);
            Reject(() => RuntimeRepair.Repair(root, zip, token));
            if (File.ReadAllText(Local(node)) != "bad!" || File.Exists(Local(language)))
                throw new IOException("Unverified package altered live files");
            Package();
            try { RuntimeRepair.Repair(root, zip, new CancellationToken(true)); throw new IOException("Cancellation ignored"); }
            catch (OperationCanceledException) { }
            if (RuntimeRepair.Repair(root, zip, token) != 2 + tools.Length ||
                content.Any(kv => File.ReadAllText(Local(kv.Key)) != kv.Value) ||
                File.ReadAllText(Local(user)) != "keep" || File.ReadAllText(Local(manifest)) != spec ||
                Directory.EnumerateDirectories(Local("env"), ".repair-*").Any() ||
                !OperatingSystem.IsWindows() && !File.GetUnixFileMode(Local(node)).HasFlag(UnixFileMode.UserExecute))
                throw new IOException("Offline repair or profile preservation failed");
            if (OperatingSystem.IsLinux())
            {
                foreach (var tool in tools)
                    if (!File.GetUnixFileMode(Local(tool)).HasFlag(UnixFileMode.UserExecute))
                        throw new IOException("Repaired helper lacks execute permission");
                if (File.GetUnixFileMode(Local(language)).HasFlag(UnixFileMode.UserExecute))
                    throw new IOException("Repair made an OCR model executable");
            }
        }
        finally { folder.Delete(true); }
    }
}
