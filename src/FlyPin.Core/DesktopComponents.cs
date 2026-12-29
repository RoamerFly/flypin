using System.Text.Json;

namespace FlyPin.Core;

public static partial class RuntimeRepair
{
    private const string LibraryInventory = "env/notices/inventory.json";

    // Desktop builds need two self-contained runtimes. The app itself and
    // unlisted files are never eligible for replacement by a component ZIP.
    public sealed record DesktopScan(string[] Damaged, string[] Unlisted, string[] Application)
    {
        public bool RequiresFullPackage => Unlisted.Length > 0 || Application.Length > 0;
    }

    private static IEnumerable<string> RuntimeFiles(string rid)
    {
        yield return "System.Private.CoreLib.dll";
        foreach (string lib in new[] { "coreclr", "hostfxr", "hostpolicy" })
            yield return rid == "win-x64" ? lib + ".dll"
                : "lib" + lib + (rid == "linux-x64" ? ".so" : ".dylib");
    }

    private static IEnumerable<string> DesktopComponents(string rid)
    {
        string suffix = rid == "win-x64" ? ".exe" : "";
        yield return "env/bin/node" + suffix;
        yield return "env/bin/ffmpeg" + suffix;
        yield return "env/recorder/FlyPin.Recording" + suffix;
        yield return "env/recorder/FlyPin.Recording.dll";
        yield return "env/recorder/FlyPin.Recording.deps.json";
        yield return "env/recorder/FlyPin.Recording.runtimeconfig.json";
        foreach (string name in RuntimeFiles(rid)) yield return "env/recorder/" + name;
        yield return "env/ocr/ocr.cjs";
        yield return "env/ocr/tesseract-core-lstm.js";
        yield return "env/ocr/tesseract-core-lstm.wasm";
        yield return "env/ocr/models/eng.traineddata";
        yield return "env/ocr/models/chi_sim.traineddata";
        if (rid == "win-x64")
        {
            yield return "env/recorder/NAudio.Core.dll";
            yield return "env/recorder/NAudio.Wasapi.dll";
        }
        else if (rid == "linux-x64")
        {
            yield return "env/bin/flypin-capture-guard";
            yield return "env/bin/libflypin-portal.so";
            yield return "env/bin/wl-copy";
        }
        else
        {
            yield return "env/recorder/FlyPin.Capture";
            yield return "env/recorder/FlyPin.Microphone";
            yield return "env/recorder/FlyPin.Camera";
        }
    }

    // The updater can decide whether to offer a full Windows package before
    // starting a transfer. Full inventory verification still precedes repair.
    internal static bool WindowsRuntimeMissing(string root)
    {
        foreach (string name in DesktopComponents("win-x64").Prepend("env/runtime-manifest.json"))
        {
            try
            {
                var file = new FileInfo(Path.Combine(root, name));
                if (!file.Exists || file.Length == 0 || file.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
        }
        return false;
    }
    private static void IncludeDependencies(string root, string prefix, string name, string rid,
        HashSet<string> required, CancellationToken token)
    {
        using var input = File.OpenRead(Resolve(root, prefix + name + ".deps.json"));
        if (input.Length is <= 0 or > 8*1024*1024) throw new InvalidDataException("应用依赖清单大小异常。");
        using var spec = JsonDocument.Parse(input, new JsonDocumentOptions { AllowDuplicateProperties = false });
        var json = spec.RootElement;
        string? target = json.GetProperty("runtimeTarget").GetProperty("name").GetString();
        if (target == null || !target.EndsWith("/" + rid, StringComparison.Ordinal))
            throw new InvalidDataException("应用依赖架构与当前系统不符。");
        bool application = false;
        foreach (var package in json.GetProperty("targets").GetProperty(target).EnumerateObject())
        {
            token.ThrowIfCancellationRequested();
            if (package.Name.StartsWith(name + "/", StringComparison.Ordinal)) application = true;
            foreach (var group in package.Value.EnumerateObject())
            {
                if (group.Name is not ("native" or "runtime")) continue;
                foreach (var asset in group.Value.EnumerateObject())
                {
                    string leaf = asset.Name[(asset.Name.LastIndexOf('/') + 1)..];
                    if (leaf.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)) continue;
                    CheckName(leaf, false);
                    required.Add(prefix + leaf);
                }
            }
        }
        if (!application) throw new InvalidDataException("应用依赖清单缺少程序入口。");
    }

    // NuGet DLLs are inventoried before packaging, including lazy dependencies
    // such as zxing.dll. Mac signing changes native dylibs, never these DLLs.
    // Only the app's dependency list decides which local paths can be opened.
    private static Dictionary<string, Item> LibraryHashes(string root, string rid, CancellationToken token)
    {
        using var input = File.OpenRead(Resolve(root, LibraryInventory));
        if (input.Length is <= 0 or > 8 * 1024 * 1024) throw new InvalidDataException();
        using var json = JsonDocument.Parse(input, new JsonDocumentOptions { AllowDuplicateProperties = false });
        var inventory = json.RootElement;
        if (inventory.GetProperty("rid").GetString() != rid) throw new InvalidDataException();
        var hashes = new Dictionary<string, Item>(StringComparer.Ordinal);
        foreach (var package in inventory.GetProperty("packages").EnumerateArray())
        foreach (var entry in package.GetProperty("files").EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            string name = entry.GetProperty("path").GetString() ?? throw new InvalidDataException();
            if (!name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) continue;
            string? digest = entry.GetProperty("sha256").GetString();
            if (!entry.GetProperty("bytes").TryGetInt64(out long length) || length <= 0 ||
                digest is not { Length: 64 } || !digest.All(char.IsAsciiHexDigitLower) ||
                !hashes.TryAdd(name, new Item(name, length, digest)))
                throw new InvalidDataException();
        }
        return hashes;
    }

    public static DesktopScan ScanDesktop(string root, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        root = Path.GetFullPath(root);
        using var stream = File.OpenRead(Resolve(root, ManifestName));
        var manifest = ReadManifest(stream, stream.Length);
        var damaged = Damaged(root, manifest, token);
        var listed = manifest.Files.Select(item => item.Path).ToHashSet(StringComparer.Ordinal);
        var expected = DesktopComponents(manifest.Rid).ToHashSet(StringComparer.Ordinal);
        var app = RuntimeFiles(manifest.Rid).ToHashSet(StringComparer.Ordinal);
        app.UnionWith(["FlyPin.Save.dll", "FlyPin.Core.dll", "FlyPin.Save.deps.json",
            "FlyPin.Save.runtimeconfig.json", "Avalonia.Base.dll", "SkiaSharp.dll", "zxing.dll",
            manifest.Rid == "win-x64" ? "FlyPin.exe" : "FlyPin.Save"]);
        var invalid = new HashSet<string>(StringComparer.Ordinal);
        void Expand(string prefix, string name, HashSet<string> files)
        {
            var deps = prefix + name + ".deps.json";
            // A missing or corrupt recorder dependency graph in the trusted
            // manifest is itself repairable. Do not parse it before repair.
            if (prefix != "" && (!listed.Contains(deps) || damaged.Contains(deps))) return;
            try { IncludeDependencies(root, prefix, name, manifest.Rid, files, token); }
            catch (Exception e) when (e is IOException or InvalidDataException or JsonException or
                KeyNotFoundException or InvalidOperationException or UnauthorizedAccessException)
            {
                invalid.Add(deps);
            }
        }
        Expand("", "FlyPin.Save", app);
        Expand("env/recorder/", "FlyPin.Recording", expected);
        Dictionary<string, Item>? hashes = null;
        try { hashes = LibraryHashes(root, manifest.Rid, token); }
        catch (Exception e) when (e is IOException or InvalidDataException or JsonException or
            KeyNotFoundException or InvalidOperationException or UnauthorizedAccessException)
        {
            invalid.Add(LibraryInventory);
        }
        foreach (var name in app)
        {
            token.ThrowIfCancellationRequested();
            var path = Resolve(root, name);
            if (!File.Exists(path) || new FileInfo(path).Length == 0) { invalid.Add(name); continue; }
            if (hashes == null || name is "FlyPin.Save.dll" or "FlyPin.Core.dll" ||
                !name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) continue;
            if (!hashes.TryGetValue(name, out var item)) { invalid.Add(LibraryInventory); continue; }
            try
            {
                using var file = File.OpenRead(path);
                if (file.Length != item.Bytes || !Matches(file, item, token)) invalid.Add(name);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { invalid.Add(name); }
        }
        return new(damaged.ToArray(), expected.Except(listed, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(),
            invalid.Order(StringComparer.Ordinal).ToArray());
    }
}
