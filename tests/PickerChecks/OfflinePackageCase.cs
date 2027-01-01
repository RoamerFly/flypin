using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task<string> CheckOfflinePackage(string directory, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        string root = Directory.CreateDirectory(Path.Combine(directory, "离线包 " + Guid.NewGuid().ToString("N"))).FullName;
        string inbox = Path.Combine(root, "incoming");
        using var signer = RSA.Create(2048);
        using var trust = RSA.Create();
        trust.ImportParameters(signer.ExportParameters(false));
        byte[] sample = Encoding.UTF8.GetBytes("FlyPin 离线检查");
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        using (var entry = zip.CreateEntry("sample.txt").Open()) entry.Write(sample);
        byte[] archive = buffer.ToArray();
        static string Digest(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

        string Catalog(string version, string product = "FlyPin-Desktop")
        {
            string asset = $"{product}-{version}-Windows-x64-portable.zip";
            var item = new {
                rid = "win-x64", format = "zip", asset, length = archive.Length, sha256 = Digest(archive),
                expandedBytes = sample.Length, treeSha256 = Digest(Encoding.UTF8.GetBytes(Digest(sample) + "  sample.txt\n"))
            };
            var payload = JsonSerializer.SerializeToUtf8Bytes(new {
                schema = 2, product = "FlyPin", channel = "stable", version, minimumVersion = "1.0.0",
                notes = "临时测试", packages = new[] { item }
            });
            var signature = signer.SignData(payload, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            string path = Path.Combine(root, version + ".json");
            File.WriteAllBytes(Path.Combine(root, asset), archive);
            File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(new { payload, signature }));
            return path;
        }

        OfflinePackage Read(string path) => OfflinePackage.Read(path, "win-x64", "zip", new Version(1, 0, 0), trust);
        string catalog = Catalog("1.0.1");
        byte[] expected = File.ReadAllBytes(catalog);
        var package = Read(catalog);
        await package.Verify(null, null, stop, trust);
        if (Directory.GetFileSystemEntries(root).Length != 2 || !File.ReadAllBytes(catalog).SequenceEqual(expected) ||
            !File.ReadAllBytes(package.Source).SequenceEqual(archive))
            throw new IOException("Verification modified the ordinary installation");

        Directory.CreateDirectory(inbox);
        void CheckInbox()
        {
            if (Directory.GetFileSystemEntries(inbox).Length != 2 ||
                !File.ReadAllBytes(Path.Combine(inbox, "catalog.json")).SequenceEqual(expected) ||
                !File.ReadAllBytes(Path.Combine(inbox, package.Item.Asset)).SequenceEqual(archive))
                throw new IOException("Incoming catalog or package changed, or temporary files remain");
        }
        await package.Verify(inbox, null, stop, trust);
        CheckInbox();
        string legacy = Catalog("1.0.2", "FlyPin");
        try { Read(legacy); throw new IOException("Accepted a Windows legacy product for the desktop client"); }
        catch (InvalidDataException ex) when (ex.Message.Contains("产品")) { }
        CheckInbox();
        var damaged = Read(Catalog("1.0.3"));
        byte[] changed = (byte[])archive.Clone();
        changed[changed.Length / 2] ^= 1;
        File.WriteAllBytes(damaged.Source, changed);
        try { await damaged.Verify(inbox, null, stop, trust); throw new IOException("Accepted damaged ZIP"); }
        catch (InvalidDataException) { }
        CheckInbox();
        return "PASS offline verification, managed ZIP, wrong product and damaged payload preserve incoming";
    }
}
