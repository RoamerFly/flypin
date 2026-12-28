using System.Security.Cryptography;
using System.Text.Json;

namespace FlyPin.Updates;

public static partial class MacBundle
{
    // Only newly staged updates use this contract. Installed apps and rollback
    // snapshots may predate the component inventory and must remain launchable.
    internal static async Task CheckIncomingAsync(string app,string rid,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        string bin=Path.Combine(app,"Contents/MacOS");
        try
        {
            foreach (var name in Programs) RequiredFile(bin,name);
            foreach (var name in new[]{"FlyPin.Core.dll","Avalonia.Base.dll","Avalonia.Native.dll",
                "SkiaSharp.dll","HarfBuzzSharp.dll","libAvaloniaNative.dylib","libSkiaSharp.dylib",
                "libHarfBuzzSharp.dylib","zxing.dll","env/ocr/ocr.cjs","env/ocr/tesseract-core-lstm.js",
                "env/ocr/tesseract-core-lstm.wasm","env/ocr/models/chi_sim.traineddata","env/ocr/models/eng.traineddata"})
                RequiredFile(bin,name);
            CheckRuntime(bin,"FlyPin.Save",rid,cancel);
            CheckRuntime(Path.Combine(bin,"env/recorder"),"FlyPin.Recording",rid,cancel);
            await CheckComponentsAsync(bin,rid,cancel);
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new InvalidDataException("macOS 更新包的运行配置或组件清单无效。",error);
        }
    }

    private static string RequiredFile(string folder,string name)
    {
        var file=new FileInfo(Path.Combine(folder,name));
        if (!file.Exists || file.Length==0)
            throw new InvalidDataException("macOS 更新包缺少运行组件 "+name);
        return file.FullName;
    }

    private static void CheckRuntime(string folder,string entry,string rid,CancellationToken cancel)
    {
        using var config=JsonDocument.Parse(File.ReadAllBytes(RequiredFile(folder,entry+".runtimeconfig.json")));
        var options=config.RootElement.GetProperty("runtimeOptions");
        string? framework=options.GetProperty("tfm").GetString();
        if (framework==null || !framework.StartsWith("net",StringComparison.Ordinal) ||
            !options.GetProperty("includedFrameworks").EnumerateArray().Any(
            item=>item.GetProperty("name").GetString()=="Microsoft.NETCore.App"))
            throw new InvalidDataException("更新包未包含独立运行时 "+entry);

        foreach (string name in new[]{entry+".dll","System.Private.CoreLib.dll","libcoreclr.dylib",
            "libhostfxr.dylib","libhostpolicy.dylib"})
            RequiredFile(folder,name);
        string dump=RequiredFile(folder,"createdump");
        if (!OperatingSystem.IsWindows() && !File.GetUnixFileMode(dump).HasFlag(UnixFileMode.UserExecute))
            throw new InvalidDataException("更新包的运行时组件缺少执行权限 "+entry+"/createdump");
        CheckMachO(dump,rid);

        // Self-contained dotnet publish flattens NuGet runtime/native paths.
        using var deps=JsonDocument.Parse(File.ReadAllBytes(RequiredFile(folder,entry+".deps.json")));
        string? target=deps.RootElement.GetProperty("runtimeTarget").GetProperty("name").GetString();
        if (target==null || target!=".NETCoreApp,Version=v"+framework[3..]+"/"+rid)
            throw new InvalidDataException("更新包的运行时架构不符 "+entry);
        foreach (var component in deps.RootElement.GetProperty("targets").GetProperty(target).EnumerateObject())
        {
            cancel.ThrowIfCancellationRequested();
            foreach (var section in component.Value.EnumerateObject())
            {
                if (section.Name is not ("runtime" or "native")) continue;
                foreach (var asset in section.Value.EnumerateObject())
                {
                    string name=Path.GetFileName(asset.Name);
                    if (name is "" or "." or ".." || name.Contains(':') || name.Contains('\\'))
                        throw new InvalidDataException("更新包的运行时组件名称无效。");
                    RequiredFile(folder,name);
                }
            }
        }
        foreach (string library in Directory.EnumerateFiles(folder,"*.dylib"))
        {
            cancel.ThrowIfCancellationRequested();
            CheckMachO(library,rid,library:true);
        }
    }

    private static async Task CheckComponentsAsync(string bin,string rid,CancellationToken cancel)
    {
        string path=RequiredFile(bin,"env/runtime-manifest.json");
        if (new FileInfo(path).Length>8*1024*1024)
            throw new InvalidDataException("更新包的组件清单过大。");
        using var manifest=JsonDocument.Parse(File.ReadAllBytes(path));
        var root=manifest.RootElement;
        var files=root.GetProperty("files");
        if (root.GetProperty("version").GetInt32()!=1 || root.GetProperty("rid").GetString()!=rid ||
            files.GetArrayLength() is <1 or >8192)
            throw new InvalidDataException("更新包的组件清单版本、架构或数量异常。");

        // Resolve paths from the private extracted tree, never from manifest input.
        var pending=new Dictionary<string,FileInfo>(StringComparer.Ordinal);
        foreach (string folder in new[]{"env/bin","env/ocr","env/recorder"})
            foreach (var file in new DirectoryInfo(Path.Combine(bin,folder)).EnumerateFiles("*",SearchOption.AllDirectories))
                pending.Add(Path.GetRelativePath(bin,file.FullName).Replace('\\','/'),file);
        if (pending.Count!=files.GetArrayLength())
            throw new InvalidDataException("更新包的组件清单与实际文件不一致。");
        foreach (var item in files.EnumerateArray())
        {
            cancel.ThrowIfCancellationRequested();
            string? name=item.GetProperty("path").GetString();
            if (name==null || !pending.Remove(name,out var file) || file.Length==0 ||
                file.Length>2L*1024*1024*1024 || file.Length!=item.GetProperty("bytes").GetInt64())
                throw new InvalidDataException("更新包组件重复、缺失或大小异常。");
            using var input=file.OpenRead();
            var digest=await SHA256.HashDataAsync(input,cancel);
            if (!Convert.ToHexString(digest).Equals(item.GetProperty("sha256").GetString(),StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("更新包组件校验失败 "+name);
        }
    }
}
