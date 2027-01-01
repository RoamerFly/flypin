using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using FlyPin.Updates;

// Reuse the SwitchChecks tar and a Linux self-contained editor compiled with FlyPin.Core.
// No binary from the fixture is executed. All mutations are confined to a private copy.
internal static class LinuxRuntimeChecks
{
    internal static void Run(string archive, string editor)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        using var source = File.OpenRead(archive);
        if (Convert.ToHexStringLower(SHA256.HashData(source)) !=
            "3ab7f7a528e30c9272df165d1864bac95f29512402fbd845e82b4e83bc24bf81")
            throw new InvalidDataException("Expected the historical Linux SwitchChecks fixture");
        source.Position = 0;
        var temp = Directory.CreateTempSubdirectory("flypin-runtime-");
        try
        {
            using (var gzip = new GZipStream(source, CompressionMode.Decompress))
                TarFile.ExtractToDirectory(gzip, temp.FullName, false);
            string root = Path.Combine(temp.FullName, "flypin");
            string PathOf(string path) => Path.Combine(root, path);
            var target = new Version(0, 0, 9);
            void Check() => PortableRuntime.Validate(root, "linux-x64", target);
            void Reject(string name)
            {
                try { Check(); }
                catch (InvalidDataException) { Console.WriteLine("PASS reject " + name); return; }
                throw new Exception("Accepted " + name);
            }
            void Missing(string file)
            {
                string path = PathOf(file);
                File.Move(path, path + ".bak");
                Reject(file);
                File.Move(path + ".bak", path);
            }
            void Mutate(string path, Action<JsonNode> change)
            {
                string file = PathOf(path), text = File.ReadAllText(file);
                var data = JsonNode.Parse(text)!;
                change(data);
                File.WriteAllText(file, data.ToJsonString());
                Reject(path);
                File.WriteAllText(file, text);
            }
            Check();
            Console.WriteLine("PASS historical monolithic Linux package without clipboard");
            Missing("Avalonia.FreeDesktop.dll");
            Missing("env/recorder/System.Text.Json.dll");
            Mutate("FlyPin.Save.deps.json", doc =>
                doc["targets"]![doc["runtimeTarget"]!["name"]!.GetValue<string>()]!["FlyPin.Save/1.0.0"]!["dependencies"]!["ZXing.Net"] = "0.0.1");
            Mutate("env/recorder/FlyPin.Recording.runtimeconfig.json", doc =>
                doc["runtimeOptions"]!["includedFrameworks"]![0]!["version"] = "10.0.99");

            foreach (string name in new[] { "FlyPin.Save", "FlyPin.Save.dll", "FlyPin.Core.dll",
                "FlyPin.Save.deps.json", "FlyPin.Save.runtimeconfig.json" })
                File.Copy(Path.Combine(editor, name), PathOf(name), true);
            File.SetUnixFileMode(PathOf("FlyPin.Save"), UnixFileMode.UserRead | UnixFileMode.UserExecute);
            const string helper = "env/bin/wl-copy";
            const string manifest = "env/runtime-manifest.json";
            void Inventory()
            {
                var files = new[] { "bin", "ocr", "recorder" }
                    .SelectMany(folder => Directory.EnumerateFiles(PathOf("env/" + folder), "*", SearchOption.AllDirectories))
                    .Select(file =>
                    {
                        using var stream = File.OpenRead(file);
                        return new { path = Path.GetRelativePath(root, file), bytes = stream.Length,
                            sha256 = Convert.ToHexStringLower(SHA256.HashData(stream)) };
                    });
                File.WriteAllText(PathOf(manifest), JsonSerializer.Serialize(new { version = 1, rid = "linux-x64", files }));
            }
            // A small, inert copy of another ELF models the helper's archive metadata.
            File.Copy(PathOf("env/bin/flypin-capture-guard"), PathOf(helper));
            Inventory();
            Reject("modern package version mismatch");
            target = new Version(1, 0, 0);
            Check();
            Console.WriteLine("PASS split Linux runtime with declared clipboard");
            Missing(manifest);
            Missing("FlyPin.Core.dll");
            Missing(helper);
            File.SetUnixFileMode(PathOf(helper), UnixFileMode.UserRead | UnixFileMode.UserWrite);
            Reject("clipboard execution mode");
            File.SetUnixFileMode(PathOf(helper), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.AppendAllText(PathOf(helper), "x");
            Reject("clipboard length");
            using (var file = File.OpenWrite(PathOf(helper))) { file.Position = 18; file.WriteByte(183); }
            Inventory();
            Reject("clipboard arch");
        }
        finally { temp.Delete(true); }
    }
}
