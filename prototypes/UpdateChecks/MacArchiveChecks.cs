using static System.Buffers.Binary.BinaryPrimitives;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using FlyPin.Updates;

internal static class MacArchiveChecks
{
    private static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Unexpected acceptance");
    }

    private static void UniversalHeaders(string work,string rid)
    {
        string path=Path.Combine(work,"universal");
        uint cpu=rid=="osx-x64" ? 0x01000007u : 0x0100000cu;
        foreach (bool wide in new[]{false,true})
        {
            byte[] bytes=new byte[96];
            WriteUInt32BigEndian(bytes,wide ? 0xcafebabfu : 0xcafebabeu);
            WriteUInt32BigEndian(bytes.AsSpan(4),1);
            WriteUInt32BigEndian(bytes.AsSpan(8),cpu);
            if (wide)
            {
                WriteUInt64BigEndian(bytes.AsSpan(16),64);
                WriteUInt64BigEndian(bytes.AsSpan(24),32);
            }
            else
            {
                WriteUInt32BigEndian(bytes.AsSpan(16),64);
                WriteUInt32BigEndian(bytes.AsSpan(20),32);
            }
            WriteUInt32LittleEndian(bytes.AsSpan(64),0xfeedfacf);
            WriteUInt32LittleEndian(bytes.AsSpan(68),cpu);
            WriteUInt32LittleEndian(bytes.AsSpan(76),2);
            File.WriteAllBytes(path,bytes);
            MacBundle.CheckMachO(path,rid);
            bytes[68]=0;
            File.WriteAllBytes(path,bytes);
            Reject(()=>MacBundle.CheckMachO(path,rid));
            WriteUInt32LittleEndian(bytes.AsSpan(68),cpu);
            bytes[16]=255;
            File.WriteAllBytes(path,bytes);
            Reject(()=>MacBundle.CheckMachO(path,rid));
        }
        Console.WriteLine("PASS FAT32/FAT64 headers, slice CPU and offset checks");
    }

    internal static async Task Incoming(string stage,string rid)
    {
        // Use the real publish layout and dependency descriptions, but only tiny
        // placeholders for payloads. No complete bundle, signing, or Apple tools.
        string app=Directory.CreateTempSubdirectory("flypin-mac-update-").FullName;
        try
        {
            string source=Path.Combine(stage,"Contents/MacOS"), bin=Path.Combine(app,"Contents/MacOS");
            string recorder=Path.Combine(bin,"env/recorder");
            byte[] header=new byte[32];
            using (var sample=File.OpenRead(Path.Combine(source,"createdump"))) sample.ReadExactly(header);
            byte[] library=header.ToArray();
            WriteUInt32LittleEndian(library.AsSpan(12),6);
            foreach (string file in Directory.EnumerateFiles(source,"*",SearchOption.AllDirectories))
            {
                string relative=Path.GetRelativePath(source,file).Replace('\\','/');
                if (relative.StartsWith("env/") && !relative.StartsWith("env/recorder/") &&
                    !relative.StartsWith("env/ocr/") && !relative.StartsWith("env/bin/")) continue;
                string path=Path.Combine(bin,relative);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (file.EndsWith(".runtimeconfig.json") || file.EndsWith(".deps.json")) File.Copy(file,path);
                else if (file.EndsWith(".dylib")) File.WriteAllBytes(path,library);
                else File.WriteAllBytes(path,header);
                if (!OperatingSystem.IsWindows() && Path.GetFileName(file)=="createdump")
                    File.SetUnixFileMode(path,UnixFileMode.UserRead|UnixFileMode.UserExecute);
            }
            File.WriteAllBytes(Path.Combine(bin,"FlyPin.Core.dll"),header);
            foreach (string helper in new[]{"Capture","Microphone","Camera"})
                File.WriteAllBytes(Path.Combine(recorder,"FlyPin."+helper),header);
            var files=Directory.EnumerateFiles(Path.Combine(bin,"env"),"*",SearchOption.AllDirectories)
                .Select(path=>new {path=Path.GetRelativePath(bin,path).Replace('\\','/'),bytes=new FileInfo(path).Length,
                    sha256=Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))) }).ToArray();
            string manifest=Path.Combine(bin,"env/runtime-manifest.json");
            void Check()=>MacBundle.CheckIncomingAsync(app,rid,default).GetAwaiter().GetResult();
            Reject(Check);
            File.WriteAllBytes(manifest,JsonSerializer.SerializeToUtf8Bytes(new {version=1,rid,files}));
            await MacBundle.CheckIncomingAsync(app,rid,default);
            foreach (string name in new[]{"env/ocr/models/chi_sim.traineddata","env/recorder/libcoreclr.dylib",
                "Avalonia.Controls.dll","env/recorder/FlyPin.Recording.runtimeconfig.json"})
            {
                string path=Path.Combine(bin,name);
                File.Move(path,Path.Combine(app,"omitted"));
                Reject(Check);
                File.Move(Path.Combine(app,"omitted"),path);
            }
            File.WriteAllBytes(Path.Combine(bin,"env/ocr/models/eng.traineddata"),library);
            Reject(Check);
            Console.WriteLine("PASS "+rid+" incoming runtime layout, missing manifest/model/runtime, same-size OCR corruption");
        }
        finally { Directory.Delete(app,true); }
    }

    public static async Task Run(string stage,string rid,string? target=null)
    {
        string version=target ?? MacBundle.Inspect(stage,rid).ToString();
        string work=Directory.CreateTempSubdirectory("flypin-mac-").FullName;
        var updater=new BundleSwitch(Path.Combine(work,"FlyPin.app"),Path.Combine(work,"FlyPin"));
        var staging=updater.BeginStage();
        using var key=RSA.Create(2048);
        async Task<string> Extract(Stream source)
        {
            source.Position=0;
            var package=new {rid,format="zip",asset=$"FlyPin-{version}-{rid}.zip",length=source.Length,
                sha256=Convert.ToHexStringLower(SHA256.HashData(source))};
            var payload=JsonSerializer.SerializeToUtf8Bytes(new {schema=2,product="FlyPin",channel="stable",
                version,minimumVersion="0.0.0",notes="test",packages=new[]{package}});
            var signature=key.SignData(payload,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
            var item=PackageCatalog.Read(JsonSerializer.SerializeToUtf8Bytes(new {payload,signature}),key)
                .Select(rid,"zip",new Version(0,0,0));
            source.Position=0;
            using var transfer=await PackageTransfer.StageAsync(item,source,work,null,default);
            return target==null ? await transfer.UnpackMacAsync(staging,default) :
                await transfer.ExtractMacAsync(staging,default);
        }

        try
        {
            if (target!=null)
            {
                // Structural check only. This ephemeral key is never trusted by the host.
                using var package=File.OpenRead(stage);
                string extracted=await Extract(package);
                if (MacBundle.Inspect(extracted,rid).ToString()!=target) throw new InvalidDataException("Wrong version");
                MacBundle.CheckExecutables(extracted,rid);
                Console.WriteLine($"PASS ZIP structure and native headers {rid} {target}, signing not tested");
                return;
            }
            await Incoming(stage,rid);
            UniversalHeaders(work,rid);
            const string prefix="FlyPin.app/Contents/";
            foreach (string name in new[]{"../a","other/app",prefix+"../a",prefix+"a\\b",prefix+"a",
                prefix+"A",prefix+"e\u0301",prefix+"MacOS/env/data/x",prefix+"MacOS/env/temp/x",prefix+"link"})
            {
                using var bad=new MemoryStream();
                using (var zip=new ZipArchive(bad,ZipArchiveMode.Create,true))
                {
                    zip.CreateEntry(prefix+"a");
                    zip.CreateEntry(prefix+"é");
                    var entry=zip.CreateEntry(name);
                    if (name==prefix+"link") entry.ExternalAttributes=unchecked((int)0xa1ff0000);
                }
                try { await Extract(bad); throw new Exception("Accepted "+name); }
                catch (InvalidDataException) { }
            }
            Console.WriteLine("PASS 10 invalid ZIP cases");
            string[] programs=["FlyPin.Save","env/recorder/FlyPin.Recording","env/bin/node","env/bin/ffmpeg"];
            var digests=new Dictionary<string,string>();
            using var source=File.Create(Path.Combine(work,"sample.zip"));
            using (var zip=new ZipArchive(source,ZipArchiveMode.Create,true))
            foreach (var path in Directory.EnumerateFiles(Path.Combine(stage,"Contents"),"*",SearchOption.AllDirectories))
            {
                string relative=Path.GetRelativePath(stage,path).Replace('\\','/');
                var entry=zip.CreateEntry("FlyPin.app/"+relative,CompressionLevel.NoCompression);
                entry.ExternalAttributes=programs.Any(p=>"Contents/MacOS/"+p==relative)
                    ? unchecked((int)0x81ed0000) : unchecked((int)0x81a40000);
                using var input=File.OpenRead(path);
                digests.Add(relative,Convert.ToHexString(SHA256.HashData(input)));
                input.Position=0;
                using var output=entry.Open();
                input.CopyTo(output);
            }
            string app=await Extract(source);
            foreach (var (name,digest) in digests)
            {
                using var file=File.OpenRead(Path.Combine(app,name));
                if (Convert.ToHexString(SHA256.HashData(file))!=digest) throw new Exception(name);
            }
            if (MacBundle.Inspect(app,rid).ToString()!=version) throw new Exception("version");
            string other=rid=="osx-x64" ? "osx-arm64" : "osx-x64";
            Reject(()=>MacBundle.Inspect(app,other));
            foreach (string name in programs)
            {
                string path=Path.Combine(app,"Contents/MacOS",name);
                MacBundle.CheckMachO(path,rid);
                if (!OperatingSystem.IsWindows() && !File.GetUnixFileMode(path).HasFlag(UnixFileMode.UserExecute))
                    throw new Exception("execute bit");
                if (name=="FlyPin.Save") Reject(()=>MacBundle.CheckMachO(path,other));
            }
            Reject(()=>MacBundle.CheckExecutables(app,rid));
            string plist=Path.Combine(app,"Contents/Info.plist");
            string original=File.ReadAllText(plist);
            File.WriteAllText(plist,original.Replace("app.flypin.desktop","app.other.desktop"));
            Reject(()=>MacBundle.Inspect(app,rid));
            File.WriteAllText(plist,original.Replace(version,version=="99.0.0" ? "98.0.0" : "99.0.0"));
            Reject(()=>MacBundle.Inspect(app,rid));
            Console.WriteLine($"PASS {rid} {digests.Count} file hashes, 4 Mach-O programs, wrong CPU, incomplete app, identifier and version");
        }
        finally
        {
            staging.Dispose();
            bool residue=Directory.Exists(staging.Folder);
            Directory.Delete(work,true);
            if (residue) throw new Exception("ZIP staging residue");
        }
    }
}
