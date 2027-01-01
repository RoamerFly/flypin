using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FlyPin.Core;

internal static class ComponentDownloadChecks
{
    private static readonly Uri Source = new("https://packages.example.invalid/FlyPin/components.zip");
    private const string Old = "\"build-1\"", New = "\"build-2\"";

    // No socket transport, including when an unexpected request is issued.
    private sealed class Server(Func<HttpRequestMessage, int, HttpResponseMessage> reply) : HttpMessageHandler
    {
        internal int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var response = reply(request, ++Calls);
            response.RequestMessage = request;
            return Task.FromResult(response);
        }
    }

    private static HttpResponseMessage Body(byte[] bytes, string etag, int? start = null, int? cut = null)
    {
        int offset = start ?? 0;
        var content = new ByteArrayContent(bytes, offset, (cut ?? bytes.Length) - offset);
        // Simulate the connection closing after a prefix of the advertised body.
        content.Headers.ContentLength = bytes.Length - offset;
        if (start.HasValue)
            content.Headers.ContentRange = new ContentRangeHeaderValue(offset, bytes.Length - 1, bytes.Length);
        var response = new HttpResponseMessage(start.HasValue ? HttpStatusCode.PartialContent : HttpStatusCode.OK)
            { Content = content };
        response.Headers.ETag = new EntityTagHeaderValue(etag);
        return response;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }

    private static string Fetch(string folder, Server server, Uri? source = null) =>
        ComponentDownload.FetchAsync(source ?? Source, folder, server, CancellationToken.None).GetAwaiter().GetResult();

    private static void CheckRequest(HttpRequestMessage request, int? offset)
    {
        Require(request.RequestUri == Source && request.Method == HttpMethod.Get, "Unexpected component request");
        Require(request.Headers.Range?.ToString() == (offset.HasValue ? $"bytes={offset}-" : null) &&
            request.Headers.IfRange?.EntityTag?.ToString() == (offset.HasValue ? Old : null),
            "Incorrect Range or If-Range after interrupted transfer");
    }

    internal static void Run()
    {
        var temp = Directory.CreateTempSubdirectory("FlyPin-组件续传-");
        try
        {
            string app = temp.CreateSubdirectory("app").FullName;
            string cache = temp.CreateSubdirectory("cache").FullName;
            const string resource = "env/ocr/fixture.dat", manifest = "env/runtime-manifest.json";
            string rid = OperatingSystem.IsWindows() ? "win-x64" : OperatingSystem.IsLinux() ? "linux-x64" :
                RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "osx-arm64" : "osx-x64";
            byte[] data = "component-content"u8.ToArray();
            var spec = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, rid,
                files = new[] { new { path = resource, bytes = data.Length,
                    sha256 = Convert.ToHexStringLower(SHA256.HashData(data)) } } });
            Directory.CreateDirectory(Path.Combine(app, "env/data"));
            var user = Path.Combine(app, "env/data/settings.xml");
            File.WriteAllText(user, "keep");
            File.WriteAllBytes(Path.Combine(app, manifest), spec);
            using var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            {
                using (var outFile = zip.CreateEntry(resource, CompressionLevel.NoCompression).Open()) outFile.Write(data);
                using (var meta = zip.CreateEntry(manifest).Open()) meta.Write(spec);
            }
            byte[] package = stream.ToArray();
            int split = package.Length / 2;
            string key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Source.AbsoluteUri)));
            string part = Path.Combine(cache, key + ".part");

            using var offline = new Server((_, _) => throw new InvalidOperationException("Invalid URL reached transport"));
            foreach (var uri in new[] { "http://packages.example.invalid/file.zip", "file:///tmp/archive.zip",
                                       "https://user@packages.example.invalid/file.zip" })
                Reject<ArgumentException>(() => Fetch(cache, offline, new Uri(uri)));
            Require(offline.Calls == 0, "Unexpected network request");
            using var redirect = new Server((_, _) => new HttpResponseMessage(HttpStatusCode.Found) {
                Headers = { Location = new Uri("http://other.example.invalid/moved.zip") }
            });
            Reject<InvalidDataException>(() => Fetch(cache, redirect));
            Require(redirect.Calls == 1, "Downgrade redirect followed");

            void Interrupt()
            {
                using var first = new Server((request, _) => {
                    CheckRequest(request, null);
                    return Body(package, Old, cut: split);
                });
                Reject<IOException>(() => Fetch(cache, first));
                Require(first.Calls == 1 && File.ReadAllBytes(part).AsSpan().SequenceEqual(package.AsSpan(0, split)),
                    "Lost partial download");
            }

            Interrupt();
            using var resume = new Server((request, _) => {
                CheckRequest(request, split);
                return Body(package, Old, split);
            });
            string complete = Fetch(cache, resume);
            Require(resume.Calls == 1 && File.ReadAllBytes(complete).SequenceEqual(package) &&
                !File.Exists(part) && !File.Exists(Path.Combine(cache, key + ".etag")), "Resume failed");

            Interrupt();
            using var changed = new Server((request, attempt) => {
                CheckRequest(request, attempt == 1 ? split : null);
                return attempt == 1 ? Body(package, New, split) : Body(package, New);
            });
            Require(File.ReadAllBytes(Fetch(cache, changed)).SequenceEqual(package) && changed.Calls == 2,
                "New validator did not restart download");

            Interrupt();
            // The server only confirms the suffix. A locally altered prefix
            // must still be rejected against the installed manifest at repair.
            byte[] prefix = File.ReadAllBytes(part);
            int index = prefix.AsSpan().IndexOf(data);
            Require(index >= 0, "Missing resource in synthetic ZIP prefix");
            prefix[index] ^= 1;
            File.WriteAllBytes(part, prefix);
            string damaged = Fetch(cache, resume);
            Reject<InvalidDataException>(() => RuntimeRepair.Repair(app, damaged, default));
            Require(!File.Exists(Path.Combine(app, resource)) && File.ReadAllText(user) == "keep" &&
                File.ReadAllBytes(Path.Combine(app, manifest)).SequenceEqual(spec), "Corrupt cache modified the installation");

            Interrupt();
            using var wrong = new Server((request, _) => {
                CheckRequest(request, split);
                return Body(package, Old, split + 1);
            });
            Reject<InvalidDataException>(() => Fetch(cache, wrong));
            Require(wrong.Calls == 1, "Unexpected retry on bad byte range");
        }
        finally { temp.Delete(true); }
    }
}
