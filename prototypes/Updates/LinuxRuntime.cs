using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FlyPin.Updates;

// Called on the private, link-free tree after PortableTree has verified its signed digest.
internal sealed class LinuxRuntime(string root, Func<string, string> required)
{
    private const string Target = ".NETCoreApp,Version=v10.0/linux-x64";
    private const string Pack = "runtimepack.Microsoft.NETCore.App.Runtime.linux-x64";
    private const string Manifest = "env/runtime-manifest.json";
    private const string Notices = "env/notices/inventory.json";
    private const string Clipboard = "env/bin/wl-copy";

    internal static void Validate(string root, Func<string, string> required, Version version)
    {
        try { new LinuxRuntime(root, required).Check(version); }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException
            or FormatException or BadImageFormatException or EndOfStreamException)
        {
            throw new InvalidDataException("Linux 组件或运行清单损坏。", error);
        }
    }

    private bool Exists(string path) => File.Exists(Path.Combine(root, path));

    private JsonDocument Read(string name)
    {
        using var file = File.OpenRead(required(name));
        if (file.Length > 8 * 1024 * 1024) throw new InvalidDataException("Linux 组件清单过大。");
        return JsonDocument.Parse(file, new JsonDocumentOptions { AllowDuplicateProperties = false });
    }

    private void Native(string name, string? entry = null)
    {
        string path = required(name);
        using var file = File.OpenRead(path);
        Span<byte> header = stackalloc byte[64];
        file.ReadExactly(header);
        if (!header[..7].SequenceEqual("\u007fELF\u0002\u0001\u0001"u8) ||
            header[16] is not (2 or 3) || header[17] != 0 || header[18] != 62 || header[19] != 0)
            throw new InvalidDataException("无效的 Linux x64 组件 " + name);
        if (!OperatingSystem.IsWindows() && !name.EndsWith(".so", StringComparison.Ordinal) &&
            !File.GetUnixFileMode(path).HasFlag(UnixFileMode.UserExecute))
            throw new InvalidDataException("缺少执行权限 " + name);
        if (entry != null && (file.Length > 8 * 1024 * 1024 ||
            File.ReadAllBytes(path).AsSpan().IndexOf(Encoding.UTF8.GetBytes(entry + "\0")) < 0))
            throw new InvalidDataException("Linux 程序入口不匹配 " + entry);
    }

    private void Check(Version version)
    {
        string editor = required("FlyPin.Save.dll");
        bool split = PortableRuntime.CheckCore(editor);
        if (split != Exists(Manifest) || split != Exists("FlyPin.Core.dll"))
            throw new InvalidDataException("Linux 编辑器与内核或修复清单不匹配。");

        // Before the core split, the package and assembly versions were independent.
        // Both entry points must still agree with one another and their own deps files.
        Version expected = split ? new Version(version.Major, version.Minor, version.Build, 0)
            : AssemblyName.GetAssemblyName(editor).Version!;
        string runtime = Application("", "FlyPin.Save", expected, split);
        if (Application("env/recorder/", "FlyPin.Recording", expected, false) != runtime)
            throw new InvalidDataException("Linux 编辑器与录屏器的运行环境版本不一致。");
        foreach (string file in new[] { "ffmpeg", "node", "flypin-capture-guard", "libflypin-portal.so" })
            Native("env/bin/" + file);
        CheckComponents(split);
    }

    private string Application(string folder, string name, Version expected, bool split)
    {
        Native(folder + name, name + ".dll");
        using var config = Read(folder + name + ".runtimeconfig.json");
        var options = config.RootElement.GetProperty("runtimeOptions");
        var frameworks = options.GetProperty("includedFrameworks");
        if (options.GetProperty("tfm").GetString() != "net10.0" ||
            options.TryGetProperty("framework", out _) || options.TryGetProperty("frameworks", out _) ||
            frameworks.GetArrayLength() != 1 || frameworks[0].GetProperty("name").GetString() != "Microsoft.NETCore.App" ||
            !Version.TryParse(frameworks[0].GetProperty("version").GetString(), out var runtime) ||
            runtime.Major != 10 || runtime.Minor != 0 || runtime.Build < 0 || runtime.Revision >= 0)
            throw new InvalidDataException("缺少自带的 Linux .NET 10 运行环境 " + name);

        using var deps = Read(folder + name + ".deps.json");
        var graph = deps.RootElement.GetProperty("targets").GetProperty(Target);
        var libraries = deps.RootElement.GetProperty("libraries");
        string release = expected.ToString(3);
        var entry = graph.GetProperty(name + "/" + release);
        var dependencies = entry.GetProperty("dependencies");
        if (deps.RootElement.GetProperty("runtimeTarget").GetProperty("name").GetString() != Target ||
            dependencies.GetProperty(Pack).GetString() != runtime.ToString() ||
            !entry.GetProperty("runtime").TryGetProperty(name + ".dll", out _) ||
            dependencies.TryGetProperty("FlyPin.Core", out var core) != split ||
            split && (core.GetString() != release ||
                !graph.GetProperty("FlyPin.Core/" + release).GetProperty("runtime").TryGetProperty("FlyPin.Core.dll", out _)))
            throw new InvalidDataException("Linux 程序版本或架构不匹配 " + name);

        var assets = new HashSet<string>(StringComparer.Ordinal);
        foreach (var package in graph.EnumerateObject())
        {
            if (!libraries.TryGetProperty(package.Name, out _) || package.Value.TryGetProperty("runtimeTargets", out _))
                throw new InvalidDataException("Linux 依赖清单不完整 " + package.Name);
            if (package.Value.TryGetProperty("dependencies", out var refs))
                foreach (var reference in refs.EnumerateObject())
                    if (!graph.TryGetProperty(reference.Name + "/" + reference.Value.GetString(), out _))
                        throw new InvalidDataException("Linux 依赖版本不匹配 " + reference.Name);
            foreach (var group in package.Value.EnumerateObject())
            {
                if (group.Name is not ("runtime" or "native" or "resources")) continue;
                foreach (var asset in group.Value.EnumerateObject())
                {
                    // dotnet publish flattens package paths, except satellite resources.
                    string file = asset.Name[(asset.Name.LastIndexOf('/') + 1)..];
                    if (file.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!Segment(file)) throw new InvalidDataException("Linux 组件路径无效。");
                    if (group.Name == "resources")
                    {
                        string? locale = asset.Value.GetProperty("locale").GetString();
                        if (!Segment(locale)) throw new InvalidDataException("Linux 资源目录无效。");
                        file = locale + "/" + file;
                    }
                    if (!assets.Add(file)) throw new InvalidDataException("Linux 组件重复 " + file);
                    if (group.Name == "native") Native(folder + file);
                    else
                    {
                        var managed = AssemblyName.GetAssemblyName(required(folder + file));
                        if (managed.Name != Path.GetFileNameWithoutExtension(file) ||
                            asset.Value.TryGetProperty("assemblyVersion", out var v) && v.GetString() != managed.Version?.ToString() ||
                            (file == name + ".dll" || file == "FlyPin.Core.dll") && managed.Version != expected)
                            throw new InvalidDataException("Linux 程序集与依赖清单不匹配 " + file);
                    }
                }
            }
        }
        if (libraries.EnumerateObject().Any(p => !graph.TryGetProperty(p.Name, out _)) ||
            assets.Contains("FlyPin.Core.dll") != split ||
            !assets.IsSupersetOf(["System.Private.CoreLib.dll", "libhostfxr.so", "libhostpolicy.so", "libcoreclr.so", "libclrjit.so"]) ||
            folder == "" && !assets.IsSupersetOf(["Avalonia.Base.dll", "Avalonia.X11.dll", "Avalonia.Wayland.dll",
                "SkiaSharp.dll", "zxing.dll", "libHarfBuzzSharp.so", "libSkiaSharp.so"]))
            throw new InvalidDataException("Linux 桌面依赖缺失 " + name);
        return runtime.ToString();
    }

    private static bool Segment(string? part) => part is not (null or "" or "." or "..") &&
        part.IndexOfAny(['/', '\\', ':', '\0']) < 0;

    private void CheckComponents(bool split)
    {
        bool declared = false;
        if (split)
        {
            using var manifest = Read(Manifest);
            var data = manifest.RootElement;
            if (data.GetProperty("version").GetInt32() != 1 || data.GetProperty("rid").GetString() != "linux-x64")
                throw new InvalidDataException("Linux 修复清单版本或架构不匹配。");
            var entries = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in data.GetProperty("files").EnumerateArray())
            {
                string path = entry.GetProperty("path").GetString() ?? "";
                string[] parts = path.Split('/');
                if (parts is not ["env", "bin" or "ocr" or "recorder", ..] || parts.Length < 3 ||
                    !parts.All(Segment) || !entries.Add(path) || entries.Count > 8192 ||
                    new FileInfo(required(path)).Length != entry.GetProperty("bytes").GetInt64())
                    throw new InvalidDataException("Linux 修复清单文件无效 " + path);
                if (path == Clipboard) { declared = true; CheckClipboard(entry); }
            }
            foreach (string folder in new[] { "bin", "ocr", "recorder" })
                foreach (string file in Directory.EnumerateFiles(Path.Combine(root, "env", folder), "*", SearchOption.AllDirectories))
                    if (!entries.Contains(Path.GetRelativePath(root, file).Replace('\\', '/')))
                        throw new InvalidDataException("Linux 修复清单缺少组件 " + Path.GetFileName(file));
        }
        if (Exists(Notices))
        {
            using var notices = Read(Notices);
            if (notices.RootElement.TryGetProperty("clipboard", out var clipboard))
            {
                var file = clipboard.GetProperty("files").EnumerateArray()
                    .Single(item => item.GetProperty("path").GetString() == Clipboard);
                CheckClipboard(file);
                declared = true;
            }
        }
        if (declared || Exists(Clipboard)) Native(Clipboard);
    }

    private void CheckClipboard(JsonElement entry)
    {
        using var file = File.OpenRead(required(Clipboard));
        if (file.Length > 8 * 1024 * 1024 || file.Length != entry.GetProperty("bytes").GetInt64() ||
            entry.GetProperty("sha256").GetString() != Convert.ToHexStringLower(SHA256.HashData(file)))
            throw new InvalidDataException("Linux 剪贴板组件与清单不符。");
    }
}
