using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private sealed class InlineReport(Action<long> callback) : IProgress<long>
    {
        public void Report(long amount) => callback(amount);
    }

    private sealed class Source(byte[] manifest, string asset, byte[] body) : HttpMessageHandler
    {
        internal int Checks, Downloads;
        internal bool Resumed, Damage;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var uri = request.RequestUri!.AbsoluteUri;
            if (uri == "https://example.invalid/test/catalog.json")
            {
                Checks++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(manifest) });
            }
            if (uri != "https://example.invalid/test/" + asset) throw new IOException("Unexpected request");
            Downloads++;
            long start = request.Headers.Range?.Ranges.Single().From ?? 0L;
            if (start != 0)
            {
                if (request.Headers.IfRange?.EntityTag?.Tag != "\"one\"" || start != 262144)
                    throw new IOException("Wrong validator or range");
                Resumed = true;
            }
            byte[] payload = body[(int)start..];
            if (Damage) payload[^1] ^= 1;
            var reply = new HttpResponseMessage(start == 0 ? HttpStatusCode.OK : HttpStatusCode.PartialContent)
                { Content = new ByteArrayContent(payload) };
            reply.Headers.ETag = new EntityTagHeaderValue("\"one\"");
            if (start != 0) reply.Content.Headers.ContentRange = new ContentRangeHeaderValue(start, body.Length - 1, body.Length);
            return Task.FromResult(reply);
        }
    }

    internal async Task<string> RunDesktopCase(string directory, CancellationToken stop)
    {
        const string address = "https://example.invalid/test/catalog.json";
        const string asset = "FlyPin-Desktop-1.0.1-Windows-x64-portable.zip";
        string root = Directory.CreateDirectory(Path.Combine(directory, "用户下载")).FullName;
        string inbox = Directory.CreateDirectory(Path.Combine(directory, "incoming")).FullName;
        byte[] body = new byte[420000];
        string digest = Convert.ToHexStringLower(SHA256.HashData(body));
        using var signer = RSA.Create(2048);
        using var trust = RSA.Create();
        trust.ImportParameters(signer.ExportParameters(false));
        var item = new { rid = "win-x64", format = "zip", asset, length = body.Length, sha256 = digest,
            expandedBytes = body.Length, treeSha256 = digest };
        var payload = JsonSerializer.SerializeToUtf8Bytes(new {
            schema = 2, product = "FlyPin", channel = "stable", version = "1.0.1", minimumVersion = "1.0.0",
            notes = "测试更新", packages = new[] { item }
        });
        var signature = signer.SignData(payload, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        byte[] manifest = JsonSerializer.SerializeToUtf8Bytes(new { payload, signature });
        using var source = new Source(manifest, asset, body);
        Task<LinkedPackage> Check(string url, RSA key) =>
            LinkedPackage.CheckAsync(url, "win-x64", "zip", new Version(1,0,0), key, source, stop);
        static void Require(bool ok, string error)
        {
            if (!ok) throw new InvalidOperationException(error);
        }
        try { await Check(address + "?secret=bad", trust); throw new InvalidOperationException("Accepted query"); }
        catch (IOException) { }
        Require(source.Checks == 0, "Unexpected connection");
        using var other = RSA.Create(2048);
        try { await Check(address, other); throw new InvalidOperationException("Wrong key accepted"); }
        catch (InvalidDataException) { }
        var review = await Check(address, trust);
        Require(source.Checks == 2 && source.Downloads == 0, "Downloaded without approval");
        using var pause = CancellationTokenSource.CreateLinkedTokenSource(stop);
        try
        {
            await review.DownloadAsync(root, null, new InlineReport(n => { if (n >= 262144) pause.Cancel(); }), pause.Token);
            throw new InvalidOperationException("Cancel ignored");
        }
        catch (OperationCanceledException) when (pause.IsCancellationRequested) { }
        long reported = 0;
        var report = new InlineReport(n => reported = n);
        string result = await review.DownloadAsync(root, null, report, stop);
        Require(source.Resumed && reported == body.Length, "Resume failed");
        void VerifyResult(string folder)
        {
            string path = Path.Combine(folder, asset);
            Require(Directory.GetFileSystemEntries(folder).Length == 2 &&
                File.ReadAllBytes(Path.Combine(folder, "catalog.json")).SequenceEqual(manifest) &&
                File.ReadAllBytes(path).SequenceEqual(body), "Unexpected output");
            if (OperatingSystem.IsWindows())
            {
                string zone = File.ReadAllText(path + ":Zone.Identifier");
                Require(zone.Contains("ZoneId=3") && zone.Contains("https://example.invalid/") && !zone.Contains("/test/"),
                    "Origin not preserved");
            }
        }
        VerifyResult(result);
        try { await review.DownloadAsync(root, null, report, stop); throw new InvalidOperationException("Overwrite"); }
        catch (IOException) { }
        Require(source.Downloads == 2, "Re-downloaded existing package");
        source.Damage = true;
        try { await review.DownloadAsync(null, inbox, report, stop); throw new InvalidOperationException("Bad digest"); }
        catch (InvalidDataException) { }
        Require(!Directory.EnumerateFileSystemEntries(inbox).Any(), "Damaged package left behind");
        source.Damage = false;
        Require(await review.DownloadAsync(null, inbox, report, stop) == inbox, "Wrong import directory");
        VerifyResult(inbox);
        Require(source.Checks == 2 && source.Downloads == 4, "Unexpected request count");
        return "signed link review, cancel and range resume, no overwrite, managed digest rejection, import, download origin";
    }
}
