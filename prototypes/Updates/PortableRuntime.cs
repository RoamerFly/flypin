using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json;

namespace FlyPin.Updates;

public static class PortableRuntime
{
    // Managed WinForms executables carry their own assembly identity. Native
    // apphosts instead bind a managed entry point in the executable image.
    public static bool IsWindowsDesktop(string exe)
    {
        try
        {
            using var file = File.OpenRead(exe);
            using var pe = new PEReader(file);
            if (pe.PEHeaders.CorHeader != null) return false;
            CheckAppHost(pe, file.Length, "FlyPin.Save.dll");
            return true;
        }
        catch (BadImageFormatException e) { throw new InvalidDataException("无效的 Windows 程序。", e); }
    }

    private static void CheckAppHost(PEReader pe, long length, string entry)
    {
        if (pe.PEHeaders.IsDll || pe.PEHeaders.CoffHeader.Machine != Machine.Amd64 ||
            pe.PEHeaders.CorHeader != null || length > 8 * 1024 * 1024 ||
            pe.GetEntireImage().GetContent().AsSpan().IndexOf(Encoding.UTF8.GetBytes(entry + "\0")) < 0)
            throw new InvalidDataException("桌面程序入口不匹配 " + entry);
    }

    internal static bool CheckCore(string editor, bool required = false)
    {
        // Older packages compile the algorithms into the editor. Check the
        // actual assembly reference so those backups remain restorable.
        using (var file = File.OpenRead(editor))
        using (var pe = new PEReader(file))
        {
            var metadata = pe.GetMetadataReader();
            foreach (var handle in metadata.AssemblyReferences)
            {
                var reference = metadata.GetAssemblyReference(handle);
                if (metadata.GetString(reference.Name) != "FlyPin.Core") continue;
                string path = Path.Combine(Path.GetDirectoryName(editor)!, "FlyPin.Core.dll");
                if (!File.Exists(path)) throw new InvalidDataException("缺少运行组件 FlyPin.Core.dll");
                var core = System.Reflection.AssemblyName.GetAssemblyName(path);
                if (core.Name != "FlyPin.Core" || core.Version != reference.Version)
                    throw new InvalidDataException("截图内核与程序版本不匹配。");
                return true;
            }
            if (required) throw new InvalidDataException("桌面程序缺少截图内核引用。");
            return false;
        }
    }

    private static void WindowsDesktop(Func<string, string> required, Version version)
    {
        var expected = new Version(version.Major, version.Minor, version.Build, 0);
        string release = expected.ToString(3);
        JsonDocument ReadJson(string name)
        {
            using var file = File.OpenRead(required(name));
            if (file.Length > 8 * 1024 * 1024) throw new InvalidDataException("桌面组件清单过大。");
            return JsonDocument.Parse(file, new JsonDocumentOptions { AllowDuplicateProperties = false });
        }
        void Native(string name, string? entry = null)
        {
            using var file = File.OpenRead(required(name));
            using var pe = new PEReader(file);
            if (pe.PEHeaders.CoffHeader.Machine != Machine.Amd64 || pe.PEHeaders.CorHeader != null)
                throw new InvalidDataException("桌面组件不是原生 x64 程序 " + name);
            if (entry != null) CheckAppHost(pe, file.Length, entry);
        }
        void Assembly(string path, string name)
        {
            var assembly = System.Reflection.AssemblyName.GetAssemblyName(required(path));
            if (assembly.Name != name || assembly.Version != expected)
                throw new InvalidDataException("组件版本与清单不符 " + name);
        }
        void Application(string folder, string name, string host)
        {
            Native(folder + host, name + ".dll");
            Assembly(folder + name + ".dll", name);
            foreach (string lib in new[] { "hostfxr.dll", "hostpolicy.dll", "coreclr.dll" })
                Native(folder + lib);
            required(folder + "System.Private.CoreLib.dll");
            using var config = ReadJson(folder + name + ".runtimeconfig.json");
            var options = config.RootElement.GetProperty("runtimeOptions");
            using var deps = ReadJson(folder + name + ".deps.json");
            const string target = ".NETCoreApp,Version=v10.0/win-x64";
            var graph = deps.RootElement.GetProperty("targets").GetProperty(target);
            if (options.GetProperty("tfm").GetString() != "net10.0" ||
                !options.GetProperty("includedFrameworks").EnumerateArray().Any(f =>
                    f.GetProperty("name").GetString() == "Microsoft.NETCore.App" &&
                    Version.TryParse(f.GetProperty("version").GetString(), out var runtime) && runtime.Major == 10 &&
                    graph.TryGetProperty("runtimepack.Microsoft.NETCore.App.Runtime.win-x64/" + runtime, out _)) ||
                deps.RootElement.GetProperty("runtimeTarget").GetProperty("name").GetString() != target ||
                !graph.TryGetProperty(name + "/" + release, out _) ||
                folder == "" && !graph.TryGetProperty("FlyPin.Core/" + release, out _))
                throw new InvalidDataException("桌面运行环境版本或架构不匹配 " + name);
            // Self-contained publish flattens lib/... and runtimes/... into the
            // application directory. Debug symbols are intentionally omitted.
            foreach (var package in graph.EnumerateObject())
            foreach (var group in package.Value.EnumerateObject())
            {
                if (group.Name is not ("runtime" or "native")) continue;
                foreach (var asset in group.Value.EnumerateObject())
                {
                    string file = asset.Name[(asset.Name.LastIndexOf('/') + 1)..];
                    if (file.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)) continue;
                    if (file.IndexOfAny(['\\', ':', '\0']) >= 0 || file is "" or "." or "..")
                        throw new InvalidDataException("桌面组件文件名无效。");
                    required(folder + file);
                }
            }
        }
        try
        {
            Application("", "FlyPin.Save", "FlyPin.exe");
            Assembly("FlyPin.Core.dll", "FlyPin.Core");
            CheckCore(required("FlyPin.Save.dll"), required: true);
            Native("libHarfBuzzSharp.dll");
            Native("libSkiaSharp.dll");
            foreach (string file in new[] { "Avalonia.Base.dll", "Avalonia.Win32.dll", "SkiaSharp.dll", "zxing.dll" })
                required(file);
            Application("env/recorder/", "FlyPin.Recording", "FlyPin.Recording.exe");
            required("env/recorder/NAudio.Core.dll");
            required("env/recorder/NAudio.Wasapi.dll");
            using var repair = ReadJson("env/runtime-manifest.json");
            if (repair.RootElement.GetProperty("version").GetInt32() != 1 ||
                repair.RootElement.GetProperty("rid").GetString() != "win-x64" ||
                repair.RootElement.GetProperty("files").GetArrayLength() == 0)
                throw new InvalidDataException("桌面修复清单与系统不匹配。");
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException
            or FormatException or BadImageFormatException)
        {
            throw new InvalidDataException("桌面组件或运行清单损坏。", error);
        }
    }

    internal static void Validate(string root, string rid, Version version, bool desktop = false)
    {
        string Required(string path)
        {
            var file = new FileInfo(Path.Combine(root,path));
            if (!file.Exists || file.Length == 0) throw new InvalidDataException("缺少运行组件 " + path);
            return file.FullName;
        }

        foreach (string path in new[]{"ocr.cjs","tesseract-core-lstm.js","tesseract-core-lstm.wasm",
            "models/eng.traineddata","models/chi_sim.traineddata"})
            Required("env/ocr/" + path);

        if (rid == "win-x64")
        {
            foreach (string name in new[]{"FlyPin.exe","env/bin/node.exe","env/bin/ffmpeg.exe"})
            {
                using var file = File.OpenRead(Required(name));
                using var pe = new PEReader(file);
                if (pe.PEHeaders.CoffHeader.Machine != Machine.Amd64)
                    throw new InvalidDataException("非 x64 程序 " + name);
                if (name != "FlyPin.exe") continue;
                if (desktop != (pe.PEHeaders.CorHeader == null))
                    throw new InvalidDataException("Windows 更新包与当前程序类型不匹配。");
                if (desktop)
                {
                    WindowsDesktop(Required, version);
                    continue;
                }
                var metadata = pe.GetMetadataReader();
                var assembly = metadata.GetAssemblyDefinition();
                if (metadata.GetString(assembly.Name) != "FlyPin" ||
                    assembly.Version != new Version(version.Major,version.Minor,version.Build,0))
                    throw new InvalidDataException("主程序版本与清单不符。");
                var embedded = metadata.ManifestResources.Select(metadata.GetManifestResource)
                    .Where(r => r.Implementation.IsNil).Select(r => metadata.GetString(r.Name)).ToHashSet();
                // Previously installed builds used a single NAudio assembly. Never
                // accept a partial 2.x pair, even if the old assembly is present.
                bool core = embedded.Contains("FlyPin.NAudio.Core.dll");
                bool wasapi = embedded.Contains("FlyPin.NAudio.Wasapi.dll");
                if (core != wasapi || (!core && !embedded.Contains("FlyPin.NAudio.dll")))
                    throw new InvalidDataException("缺少内嵌音频组件");
                foreach (var resource in new[]{"FlyPin.zxing.dll","FlyPin.Recorder.html"})
                    if (!embedded.Contains(resource)) throw new InvalidDataException("缺少内嵌资源 " + resource);
            }
            return;
        }

        LinuxRuntime.Validate(root, Required, version);
    }
}
