using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FlyPin.Updates;
using System.Diagnostics;

if (args is ["--linux-runtime",var linuxFixture,var linuxEditor])
{
    LinuxRuntimeChecks.Run(linuxFixture, linuxEditor);
    return;
}
if (args is ["--mac-package",var zipPath,var packageRid,var packageVersion])
{
    try { await MacArchiveChecks.Run(zipPath,packageRid,packageVersion); }
    catch (Exception error)
    {
        Console.Error.WriteLine("FAIL "+error.Message);
        Environment.ExitCode=1;
    }
    return;
}
if (args is ["--mac-archive",var stagePath,var macRid])
{
    await MacArchiveChecks.Run(stagePath,macRid);
    return;
}
if (args is ["--consent-owner"])
{
    Console.WriteLine("ready");
    Console.ReadLine();
    return;
}
if (args is ["--bundle-checks"])
{
    await BundleChecks.Run();
    return;
}
if (args is ["--bundle-child",var appRoot,var support,var point])
{
    await BundleChecks.Child(appRoot,support,point);
    return;
}
if (args is ["--bundle-stage",var initialStage,var bundleStage])
{
    await BundleChecks.Stage(initialStage,bundleStage);
    return;
}

if (args is ["--switch-full",var volume])
{
    await SwitchChecks.FullVolume(volume);
    return;
}
if (args is ["--switch-components"])
{
    await SwitchChecks.Probe(true);
    return;
}
if (args is ["--switch-probe"])
{
    await SwitchChecks.Probe();
    return;
}
if (args is ["--switch-checks"])
{
    await SwitchChecks.Run();
    return;
}
if (args is ["--switch-child",var sandbox,var step])
{
    await SwitchChecks.Child(sandbox,step);
    return;
}

using var signer = RSA.Create(2048);
using var trusted = RSA.Create();
trusted.ImportParameters(signer.ExportParameters(false));
using var other = RSA.Create(2048);
var old = new Version(0,0,4);
var next = new Version(0,0,9);
var bytes = RandomNumberGenerator.GetBytes(300123);
var digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
var targets = new (string rid, string format, string asset)[]
{
    ("win-x64","nsis","FlyPin-0.0.9-Windows-x64-installer.exe"),
    ("win-x64","zip","FlyPin-0.0.9-Windows-x64-portable.zip"),
    ("osx-arm64","dmg","FlyPin-0.0.9-osx-arm64.dmg"),
    ("osx-arm64","zip","FlyPin-0.0.9-osx-arm64.zip"),
    ("osx-x64","dmg","FlyPin-0.0.9-osx-x64.dmg"),
    ("osx-x64","zip","FlyPin-0.0.9-osx-x64.zip"),
    ("linux-x64","tar.gz","FlyPin-0.0.9-linux-x64.tar.gz"),
    ("linux-x64","AppImage","FlyPin-0.0.9-linux-x64.AppImage"),
    ("linux-x64","deb","flypin_0.0.9-1_amd64.deb"),
    ("linux-x64","rpm","flypin-0.0.9-1.x86_64.rpm")
};
var packages = targets.Select(t => new { t.rid, t.format, t.asset, length = bytes.Length, sha256 = digest, expandedBytes=bytes.Length, treeSha256=digest }).ToArray();
var json = JsonSerializer.Serialize(new { schema=2, product="FlyPin", channel="stable", version="0.0.9",
    minimumVersion="0.0.4", notes="测试完整迁移", packages });
byte[] Sign(string text)
{
    byte[] payload = Encoding.UTF8.GetBytes(text);
    var signature = signer.SignData(payload, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    return JsonSerializer.SerializeToUtf8Bytes(new { payload, signature });
}
static void Check(bool value, string what)
{
    if (!value) throw new Exception("Failed: " + what);
}
int refused = 0;
void Reject(Action check)
{
    try { check(); }
    catch (InvalidDataException) { refused++; return; }
    throw new Exception("Unexpected catalog acceptance #" + refused);
}
var signed = Sign(json);
var catalog = PackageCatalog.Read(signed, trusted);
{
    var desktopJson = json.Replace("FlyPin-0.0.9-Windows-", "FlyPin-Desktop-0.0.9-Windows-");
    var desktopCatalog = PackageCatalog.Read(Sign(desktopJson), trusted);
    foreach (var t in targets.Where(t => t.rid == "win-x64"))
    {
        var pick = desktopCatalog.Select(t.rid, t.format, old, desktop: true);
        Check(pick.Action == UpdateAction.Stage && pick.IsDesktop && pick.Length == bytes.Length &&
            pick.Asset == t.asset.Replace("FlyPin-", "FlyPin-Desktop-"), "Desktop signed target");
        Check(desktopCatalog.Select(t.rid, t.format, next, desktop: true).Action == UpdateAction.Current, "Desktop same");
        Check(desktopCatalog.Select(t.rid, t.format, old, desktop: true, skipped: next).Action == UpdateAction.Skip,
            "Desktop skipped version");
        Check(desktopCatalog.Select(t.rid, t.format, new Version(0,0,3), desktop: true, skipped: next).Action
            == UpdateAction.FullMigration, "Desktop migration before skip");
        Check(!catalog.Select(t.rid, t.format, old).IsDesktop, "original target retained");
        Reject(() => catalog.Select(t.rid, t.format, old, desktop: true));
        Reject(() => desktopCatalog.Select(t.rid, t.format, old));
        Reject(() => desktopCatalog.Select(t.rid, t.format, next, next));
        Reject(() => desktopCatalog.Select(t.rid, t.format, old, desktop: false));
    }
    Check(desktopCatalog.Select("linux-x64","tar.gz",old).Action == UpdateAction.Stage, "Linux target retained");
    Reject(() => desktopCatalog.Select("linux-x64","tar.gz",old,desktop: true));
    Reject(() => desktopCatalog.Select("osx-x64","zip",old,desktop: true));
    Reject(() => PackageCatalog.Read(Sign(desktopJson.Replace("FlyPin-Desktop-0.0.9-Windows-x64-installer.exe",
        "FlyPin-0.0.9-Windows-x64-installer.exe")), trusted));
    Reject(() => PackageCatalog.Read(Sign(desktopJson.Replace("Desktop-0.0.9-", "Desktop-0.0.8-")), trusted));
    var missingTree = JsonNode.Parse(desktopJson)!;
    missingTree["packages"]![1]!.AsObject().Remove("treeSha256");
    Reject(() => PackageCatalog.Read(Sign(missingTree.ToJsonString()), trusted));
    Console.WriteLine("PASS explicit Windows Desktop installer and ZIP selection, wrong-line and mixed catalogs rejected");
}
if (args is ["--desktop-select"]) return;
foreach (var t in targets)
{
    var selected = catalog.Select(t.rid, t.format, old);
    Check(selected.Asset == t.asset && selected.Action == (t.format is "deb" or "rpm"
        ? UpdateAction.PackageManager : UpdateAction.Stage), t.asset);
    Check(catalog.Select(t.rid, t.format, next).Action == UpdateAction.Current, "same");
    Check(catalog.Select(t.rid, t.format, new Version(1,0,0)).Action == UpdateAction.Current, "older");
    Check(catalog.Select(t.rid, t.format, old, next).Action == UpdateAction.Skip, "skip");
    Check(catalog.Select(t.rid, t.format, new Version(0,0,3), next).Action == UpdateAction.FullMigration, "migration");
}
Console.WriteLine("PASS 10 target mappings, current, downgrade prevention, skip, migration, native package manager");
Reject(() => PackageCatalog.Read(signed, other));
Reject(() => PackageCatalog.Read([], trusted));
Reject(() => PackageCatalog.Read(new byte[PackageCatalog.CatalogLimit+1], trusted));
Reject(() => PackageCatalog.Read("{}"u8, trusted));
Reject(() => PackageCatalog.Read("{\"payload\":null,\"signature\":null}"u8, trusted));
var edited = JsonNode.Parse(signed)!;
edited["payload"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(json.Replace("0.0.4","0.0.3")));
Reject(() => PackageCatalog.Read(JsonSerializer.SerializeToUtf8Bytes(edited), trusted));
Reject(() => PackageCatalog.Read(Sign(json.Insert(1,"\"schema\":2,")), trusted));
Reject(() => PackageCatalog.Read(Sign(json.Insert(1,"\"unknown\":true,")), trusted));
Reject(() => catalog.Select("linux-arm64","tar.gz",old));
Reject(() => catalog.Select("linux-x64","zip",old));
Reject(() => catalog.Select("win-x64","zip",new Version(1,0)));
foreach (var change in new Action<JsonNode>[]
{
    n => n["packages"]![1]!.AsObject().Remove("treeSha256"),
    n => n["packages"]![6]!["expandedBytes"]=4294967297L,
    n => n["packages"]![1]!["expandedBytes"]=0,
    n => n["schema"]=1, n => n["channel"]="beta", n => n["product"]="Other",
    n => n["version"]="0.00.9", n => n["minimumVersion"]="0.0.10", n => n["notes"]=" ",
    n => n["packages"]=null, n => n["packages"]=new JsonArray(), n => n["packages"]![0]=null,
    n => n["packages"]![1]=n["packages"]![0]!.DeepClone(),
    n => n["packages"]![0]!["rid"]="osx-x64", n => n["packages"]![0]!["format"]="zip",
    n => n["packages"]![0]!["asset"]="../bad.exe", n => n["packages"]![0]!["sha256"]="bad",
    n => n["packages"]![0]!["length"]=0, n => n["packages"]![0]!["length"]=2147483649L
})
{
    var n = JsonNode.Parse(json)!;
    change(n);
    Reject(() => PackageCatalog.Read(Sign(n.ToJsonString()),trusted));
}
Console.WriteLine($"PASS {refused} invalid catalogs and selections rejected");

if (args is ["--interrupt", var scratch])
{
    using var pending = await PackageTransfer.StageAsync(catalog.Select("win-x64","zip",old),
        new MemoryStream(bytes),scratch,new BlockProgress(),default);
    throw new Exception("Interruption hook did not block");
}

var work = Directory.CreateTempSubdirectory("FlyPin 更新 ");
try
{
    void Clean() => Check(!Directory.EnumerateFileSystemEntries(work.FullName).Any(), "temporary file cleanup");
    var item = catalog.Select("win-x64","zip",old);
    async Task Failure<T>(PackageCatalog.Selection pick, byte[] input, bool during=false) where T : Exception
    {
        using var cts = new CancellationTokenSource();
        if (!during && typeof(T) == typeof(OperationCanceledException)) cts.Cancel();
        using var stream = new MemoryStream(input);
        try
        {
            using var staged = await PackageTransfer.StageAsync(pick, stream, work.FullName,
                during ? new StopProgress(cts) : null, cts.Token);
        }
        catch (T)
        {
            if (during) Check(stream.Position > 0 && stream.Position < input.Length, "partial cancellation");
            Clean();
            return;
        }
        throw new Exception("Unexpected staging success");
    }
    await Failure<OperationCanceledException>(item, bytes);
    await Failure<OperationCanceledException>(item, bytes, true);
    await Failure<InvalidDataException>(item, bytes[..^1]);
    await Failure<InvalidDataException>(item, [..bytes, 0]);
    var changed = bytes.ToArray();
    changed[^1] ^= 1;
    await Failure<InvalidDataException>(item, changed);
    foreach (var pick in new[]{catalog.Select("linux-x64","deb",old), catalog.Select("linux-x64","rpm",old),
        catalog.Select("win-x64","zip",next), catalog.Select("win-x64","zip",old,next),
        catalog.Select("win-x64","zip",new Version(0,0,1))})
        await Failure<InvalidOperationException>(pick,bytes);
    using (var staged = await PackageTransfer.StageAsync(item,new MemoryStream(bytes),work.FullName,null,default))
    {
        using var output = new MemoryStream();
        await staged.CopyToAsync(output,default);
        Check(output.ToArray().SequenceEqual(bytes), "verified bytes");
    }
    Clean();
    Console.WriteLine("PASS exact data, truncation, trailing bytes, changed bytes, policy, cancellation before and during, cleanup");

    using (var interrupted = new Disconnect(bytes))
    {
        try
        {
            using var stage = await PackageTransfer.StageAsync(item,interrupted,work.FullName,null,default);
            throw new Exception("Interrupted source was accepted");
        }
        catch (IOException ex) when (ex.Message == "connection closed") { Clean(); }
    }
    async Task ConcurrentCheck()
    {
        using var input = new MemoryStream(bytes);
        using var stage = await PackageTransfer.StageAsync(item,input,work.FullName,null,default);
        using var copy = new MemoryStream();
        await stage.CopyToAsync(copy,default);
        Check(copy.ToArray().SequenceEqual(bytes),"concurrent staging");
    }
    await Task.WhenAll(Enumerable.Range(0,4).Select(_ => ConcurrentCheck()));
    Clean();
    Console.WriteLine("PASS source disconnect, independent parallel downloads and cleanup");

    var start = new ProcessStartInfo(Environment.ProcessPath!)
    {
        UseShellExecute=false, RedirectStandardOutput=true, CreateNoWindow=true
    };
    if (Path.GetFileNameWithoutExtension(start.FileName) == "dotnet")
        start.ArgumentList.Add(typeof(StopProgress).Assembly.Location);
    start.ArgumentList.Add("--interrupt");
    start.ArgumentList.Add(work.FullName);
    for (int attempt=1; attempt<=5; attempt++)
    using (var child = Process.Start(start)!)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            bool started = false;
            while (await child.StandardOutput.ReadLineAsync(limit.Token) is { } line)
                if (line=="writing") { started = true; break; }
            Check(started && !child.HasExited,"child pending during write");
        }
        finally
        {
            if (!child.HasExited) child.Kill();
            await child.WaitForExitAsync();
        }
        // Process termination can signal before Windows finishes closing the file.
        // Observe cleanup only. Never delete files on behalf of the writer.
        var timer = Stopwatch.StartNew();
        while (Directory.EnumerateFileSystemEntries(work.FullName).Any() && timer.ElapsedMilliseconds < 2000)
            await Task.Delay(10);
        Clean();
        Console.WriteLine($"PASS killed writer {attempt} leaves no partial file after {timer.ElapsedMilliseconds} ms");
    }

    await ArchiveChecks.Run(work.FullName,json,Sign,trusted);
    bool lowSpace = args is [_, "--low-space"];
    if (args.Length > 0)
    {
        Check(args.Length is 2 or 3, "expected package folder and AppImage");
        var files = new (long size,string sha)[]
        {
            (199667338,"3ab7f7a528e30c9272df165d1864bac95f29512402fbd845e82b4e83bc24bf81"),
            (153242104,"570f3cbf9a4dda7452aeee9e89a29ae0aee8f032cee1d46def75c369ca0d7c93"),
            (214441882,"6239a620a902af2484f1ca7048a8e9301d9ba3ce7d0f41483a02f679893c9be5"),
            (196494727,"43ff53509f1bbe28feb50065b6e55ea0c3b470f425aa776f73aa69288753507d")
        };
        var data = JsonNode.Parse(json)!;
        var linux = new JsonArray();
        for (int i=0; i<files.Length; i++)
        {
            var entry = data["packages"]![6+i]!.DeepClone();
            entry["length"]=files[i].size;
            entry["sha256"]=files[i].sha;
            if (i==0)
            {
                entry["expandedBytes"]=501367078;
                entry["treeSha256"]="87de1384e288b004ec4250bda6658103614e06a09bc39ba935b0661d0ec654cc";
            }
            linux.Add(entry);
        }
        data["packages"]=linux;
        var live = PackageCatalog.Read(Sign(data.ToJsonString()),trusted);
        Reject(() => live.Select("win-x64","zip",old));
        foreach (var t in targets[6..])
        {
            var pick = live.Select(t.rid,t.format,old);
            using var file = File.OpenRead(t.format=="AppImage" ? args[1] : Path.Combine(args[0],pick.Asset));
            if (pick.Action == UpdateAction.PackageManager)
                await PackageTransfer.VerifyAsync(pick,file,default);
            else
            {
                using var staged = await PackageTransfer.StageAsync(pick,file,work.FullName,null,default);
                using var hash = SHA256.Create();
                using var sink = new CryptoStream(Stream.Null,hash,CryptoStreamMode.Write);
                await staged.CopyToAsync(sink,default);
                sink.FlushFinalBlock();
                if (t.format=="tar.gz")
                {
                    if (lowSpace)
                    {
                        try
                        {
                            using var unexpected = await staged.ExtractPortableAsync(default);
                            throw new Exception("Expected a limited staging volume");
                        }
                        catch (IOException ex) when (ex.Message.Contains("暂存卷可用空间不足"))
                        {
                            staged.Dispose();
                            Clean();
                            Console.WriteLine("PASS low space detected before extraction, no residue");
                            return;
                        }
                    }
                    await ArchiveChecks.Cancel(staged,work.FullName);
                    using var tree = await staged.ExtractPortableAsync(default);
                    await ArchiveChecks.Tools(tree,true);
                    Check(tree.FileCount==462,"Linux tree");
                    Console.WriteLine("PASS Linux x64 portable tree, OCR and recorder 462 files");
                }
                Check(Convert.ToHexStringLower(hash.Hash!)==files[Array.IndexOf(targets,t)-6].sha,"staged hash");
            }
            Clean();
            Console.WriteLine($"PASS {pick.Action} {t.format} {file.Length} bytes");
        }
    }
    if (args.Length == 3)
    {
        var windows = new[]
        {
            new { rid="win-x64", format="nsis", asset="FlyPin-1.0.1-Windows-x64-installer.exe",
                expandedBytes=0, treeSha256="", length=126984657, sha256="0a8855f11d86544e1d712385d22cf744b949a257aef16ba0a1ec0e88526f8663" },
            new { rid="win-x64", format="zip", asset="FlyPin-1.0.1-Windows-x64-portable.zip",
                expandedBytes=331172102, treeSha256="3ebe9ae488103c2781a3d2ba0ba057a97db72b6555a28fe8f742708b0414c1fa",
                length=168162320, sha256="b85a717af225bd37eca83ad2ecb1edeb12dfa2a2631e8c96beb3595931eb7bd0" }
        };
        var data = JsonNode.Parse(json)!;
        data["version"]="1.0.1";
        data["minimumVersion"]="1.0.0";
        data["packages"]=JsonSerializer.SerializeToNode(windows);
        var live = PackageCatalog.Read(Sign(data.ToJsonString()), trusted);
        foreach (var t in windows)
        {
            var pick = live.Select(t.rid,t.format,new Version(1,0,0));
            using var file = File.OpenRead(Path.Combine(args[2],pick.Asset));
            using (var staged = await PackageTransfer.StageAsync(pick,file,work.FullName,null,default))
            {
                using var hash = SHA256.Create();
                using var sink = new CryptoStream(Stream.Null,hash,CryptoStreamMode.Write);
                await staged.CopyToAsync(sink,default);
                sink.FlushFinalBlock();
                if (t.format=="zip")
                {
                    await ArchiveChecks.Cancel(staged,work.FullName);
                    using var tree = await staged.ExtractPortableAsync(default);
                    await ArchiveChecks.Tools(tree,false);
                    Check(tree.FileCount==14,"Windows tree");
                    Console.WriteLine("PASS Windows x64 portable tree, embedded libraries and OCR 14 files");
                }
                Check(Convert.ToHexStringLower(hash.Hash!)==t.sha256,"Windows staged hash");
            }
            Clean();
            Console.WriteLine($"PASS verified Windows full package {pick.Asset} {file.Length} bytes");
        }
    }
}
finally { work.Delete(); }

sealed class BlockProgress : IProgress<long>
{
    public void Report(long value)
    {
        Console.WriteLine("writing");
        Console.Out.Flush();
        Thread.Sleep(Timeout.Infinite);
    }
}

sealed class StopProgress(CancellationTokenSource cancel) : IProgress<long>
{
    public void Report(long value) => cancel.Cancel();
}

sealed class Disconnect(byte[] bytes) : MemoryStream(bytes)
{
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) =>
        Position == 0 ? base.ReadAsync(buffer,token) : throw new IOException("connection closed");
}
