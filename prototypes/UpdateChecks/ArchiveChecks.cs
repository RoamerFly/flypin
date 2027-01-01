using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using FlyPin.Updates;

internal static class ArchiveChecks
{
    private static byte[] Zip(string name, bool link=false, string? second=null)
    {
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output,ZipArchiveMode.Create,true))
        {
            foreach (var path in new[]{name,second})
            {
                if (path == null) continue;
                var entry = archive.CreateEntry(path);
                if (link) entry.ExternalAttributes = unchecked((int)0xa1ff0000);
                using var content = entry.Open();
                content.Write("abc"u8);
            }
        }
        return output.ToArray();
    }

    private static byte[] Tar(string name,TarEntryType type)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output,CompressionMode.Compress,true))
        using (var tar = new TarWriter(gzip))
        {
            var entry = new PaxTarEntry(type,name);
            if (type == TarEntryType.RegularFile) entry.DataStream = new MemoryStream("abc"u8.ToArray());
            else entry.LinkName = "flypin/plain";
            tar.WriteEntry(entry);
        }
        return output.ToArray();
    }

    internal static async Task Run(string directory,string json,Func<string,byte[]> sign,RSA trusted)
    {
        int rejected = 0;
        static string Hash(byte[] input) => Convert.ToHexStringLower(SHA256.HashData(input));
        async Task Deny(byte[] bytes,string message,bool linux=false,long size=3,string? digest=null)
        {
            var data = JsonNode.Parse(json)!;
            var package = data["packages"]![linux ? 6 : 1]!.DeepClone();
            package["length"]=bytes.Length;
            package["sha256"]=Hash(bytes);
            package["expandedBytes"]=size;
            package["treeSha256"]=digest ?? new string('0',64);
            data["packages"]=new JsonArray(package);
            var catalog=PackageCatalog.Read(sign(data.ToJsonString()),trusted);
            var item=catalog.Select(linux ? "linux-x64":"win-x64",linux ? "tar.gz":"zip",new Version(0,0,4));
            using (var stage=await PackageTransfer.StageAsync(item,new MemoryStream(bytes),directory,null,default))
            {
                try
                {
                    using var tree=await stage.ExtractPortableAsync(default);
                    throw new Exception("Unexpected extraction success for "+message);
                }
                catch (InvalidDataException ex) when (ex.Message.Contains(message,StringComparison.Ordinal))
                {
                    rejected++;
                }
            }
            if (Directory.EnumerateFileSystemEntries(directory).Any())
                throw new Exception("Extraction left an unexpected file");
        }
        foreach (string name in new[]{"../outside","/absolute","input\\file","C:/folder","video:stream","a//b","a/./b","aux.txt","file. "})
            await Deny(Zip(name),"包内路径");
        await Deny(Zip("File",second:"file"),"包内路径",size:6);
        await Deny(Zip("env/DATA/settings.xml"),"用户目录");
        await Deny(Zip("env/temp/staged"),"用户目录");
        await Deny(Zip("file",link:true),"ZIP 链接");
        await Deny(Tar("wrong/file",TarEntryType.RegularFile),"根目录",true);
        await Deny(Tar("flypin/../outside",TarEntryType.RegularFile),"包内路径",true);
        await Deny(Tar("flypin/link",TarEntryType.SymbolicLink),"tar 链接",true);
        await Deny(Tar("flypin/link",TarEntryType.HardLink),"tar 链接",true);
        await Deny(Zip("file"),"超出",size:2);
        await Deny(Zip("file"),"解压后大小",size:4);
        await Deny(Zip("file"),"文件清单摘要");
        var expected = Hash(Encoding.UTF8.GetBytes(Hash("abc"u8.ToArray()) + "  file\n"));
        await Deny(Zip("file"),"缺少运行组件",digest:expected);
        await Deny(Tar("flypin/file",TarEntryType.RegularFile),"缺少运行组件",true,digest:expected);
        Console.WriteLine($"PASS {rejected} signed invalid archives rejected at intended checks, no residue");
    }

    internal static async Task Cancel(PackageTransfer stage,string directory)
    {
        using var cancel = new CancellationTokenSource();
        try
        {
            using var unexpected = await stage.ExtractPortableAsync(cancel.Token,new StopProgress(cancel));
            throw new Exception("Expected cancellation during extraction");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            if (Directory.EnumerateDirectories(directory).Any()) throw new Exception("Partial unpack remained");
            Console.WriteLine("PASS cancellation during extraction, no partial tree");
        }
    }

    internal static Task Tools(PortableTree tree,bool linux) => Tools(tree.Root,linux);
    internal static async Task Tools(string root,bool linux)
    {
        if (!(linux ? OperatingSystem.IsLinux() : OperatingSystem.IsWindows())) return;
        foreach (string tool in new[]{"node","ffmpeg"})
        {
            var start = new System.Diagnostics.ProcessStartInfo(
                Path.Combine(root,"env","bin",tool+(linux ? "" : ".exe")),
                tool=="node" ? "--version" : "-version")
            {
                WorkingDirectory=root, UseShellExecute=false, CreateNoWindow=true,
                RedirectStandardOutput=true, RedirectStandardError=true
            };
            using var child = System.Diagnostics.Process.Start(start)!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            try
            {
                var output = child.StandardOutput.ReadToEndAsync(timeout.Token);
                var errors = child.StandardError.ReadToEndAsync(timeout.Token);
                await child.WaitForExitAsync(timeout.Token);
                string line = (await output).Split('\n')[0].Trim();
                if (child.ExitCode!=0 || !line.StartsWith(tool=="node" ? "v" : "ffmpeg version ",StringComparison.Ordinal))
                    throw new Exception("Tool failed: "+tool+" "+await errors);
                Console.WriteLine("PASS extracted "+tool+" "+line.Split(' ')[tool=="node" ? 0 : 2]);
            }
            finally { if (!child.HasExited) child.Kill(); }
        }
    }
}
