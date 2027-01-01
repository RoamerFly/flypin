using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal static class FlyPinInfo
{
    internal const string Repository = "https://github.com/RoamerFly/flypin";
    internal const string Developer = "https://github.com/RoamerFly";
    internal static readonly Version Version = new Version(typeof(FlyPinInfo).Assembly.GetName().Version.ToString(3));
}

internal sealed class UpdateInfo
{
    internal const int CatalogLimit = 256 * 1024;
    internal const long ProgramLimit = 64 * 1024 * 1024;
    static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

    public sealed class Envelope { public string payload { get; set; } public string signature { get; set; } }
    public sealed class Payload
    {
        public int schema { get; set; }
        public string channel { get; set; }
        public string version { get; set; }
        public string minimumVersion { get; set; }
        public string[] componentHashes { get; set; }
        public string asset { get; set; }
        public long length { get; set; }
        public string sha256 { get; set; }
        public string notes { get; set; }
    }

    internal readonly Version Version, MinimumVersion;
    internal readonly string Asset, Digest, Notes;
    readonly string[] components;
    internal bool RequiresPackage { get; private set; }
    internal readonly long Length;
    internal readonly byte[] Catalog;

    UpdateInfo(Payload payload, Version version, Version minimum, byte[] catalog)
    {
        Version = version;
        MinimumVersion = minimum;
        components = payload.componentHashes;
        RequiresPackage = true;
        Asset = payload.asset;
        Digest = payload.sha256;
        Notes = payload.notes;
        Length = payload.length;
        Catalog = catalog;
    }

    internal bool CheckRuntime(string root)
    {
        // Older catalogs contain no component contract. Keep the full-package route.
        RequiresPackage = MinimumVersion > FlyPinInfo.Version || !ComponentRepair.MatchesRuntime(root, components);
        return !RequiresPackage;
    }

    internal static UpdateInfo Read(byte[] catalog)
    {
        if (catalog.Length == 0 || catalog.Length > CatalogLimit)
            throw new InvalidDataException("更新清单大小异常。");
        var json = new JavaScriptSerializer { MaxJsonLength = CatalogLimit, RecursionLimit = 8 };
        try
        {
            var envelope = json.Deserialize<Envelope>(Utf8.GetString(catalog));
            if (envelope == null)
                throw new InvalidDataException("更新清单为空。");
            var data = Convert.FromBase64String(envelope.payload ?? "");
            var signature = Convert.FromBase64String(envelope.signature ?? "");
            using (var key = typeof(UpdateInfo).Assembly.GetManifestResourceStream("FlyPin.UpdatePublicKey.xml"))
            using (var reader = new StreamReader(key))
            using (var rsa = new RSACng())
            {
                rsa.FromXmlString(reader.ReadToEnd());
                if (!rsa.VerifyData(data, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                    throw new InvalidDataException("更新签名校验失败。");
            }
            var payload = json.Deserialize<Payload>(Utf8.GetString(data));
            Version version, minimum;
            if (payload == null || payload.schema != 1 || payload.channel != "windows-x64-portable" ||
                !ReadVersion(payload.version, out version) || !ReadVersion(payload.minimumVersion, out minimum) ||
                minimum > version ||
                payload.asset != "FlyPin-" + version + "-Windows-x64-update.exe" ||
                payload.length <= 0 || payload.length > ProgramLimit ||
                !Regex.IsMatch(payload.sha256 ?? "", @"\A[0-9a-f]{64}\z") ||
                String.IsNullOrWhiteSpace(payload.notes) || payload.notes.Length > 22000)
                throw new InvalidDataException("更新清单与 Windows x64 便携版不匹配。");
            return new UpdateInfo(payload, version, minimum, catalog);
        }
        catch (ArgumentException ex) { throw new InvalidDataException("更新清单格式无效。", ex); }
        catch (FormatException ex) { throw new InvalidDataException("更新签名格式无效。", ex); }
        catch (InvalidOperationException ex) { throw new InvalidDataException("更新清单格式无效。", ex); }
    }

    static bool ReadVersion(string text, out Version version)
    {
        return Version.TryParse(text, out version) && version.Major < 65535 && version.Minor < 65535 &&
               version.Build >= 0 && version.Build < 65535 && version.ToString(3) == text;
    }

    internal void VerifyProgram(string path)
    {
        using (var stream = File.OpenRead(path))
        using (var hash = SHA256.Create())
        {
            if (stream.Length != Length ||
                BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "").ToLowerInvariant() != Digest)
                throw new InvalidDataException("下载文件校验失败，请重新下载。");
        }
        var assembly = AssemblyName.GetAssemblyName(path);
        if (assembly.Name != "FlyPin" || assembly.Version != new Version(Version.ToString(3) + ".0") ||
            assembly.ProcessorArchitecture != ProcessorArchitecture.Amd64)
            throw new InvalidDataException("下载文件的程序版本或架构与清单不符。");
    }
}

internal sealed class UpdateClient
{
    internal static readonly UpdateClient Shared = new UpdateClient(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        SslProtocols = SslProtocols.Tls12
    });
    readonly HttpClient http;

    internal UpdateClient(HttpMessageHandler handler)
    {
        http = new HttpClient(handler);
        http.DefaultRequestHeaders.UserAgent.ParseAdd("FlyPin/" + FlyPinInfo.Version);
        http.Timeout = Timeout.InfiniteTimeSpan;
    }

    internal async Task<UpdateInfo> Check(CancellationToken cancel)
    {
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(18));
            using (var response = await Get(new Uri(FlyPinInfo.Repository + "/releases/latest/download/latest.json"), timeout.Token))
            {
                if (response.StatusCode == HttpStatusCode.NotFound)
                    return null;
                response.EnsureSuccessStatusCode();
                using (var stream = new MemoryStream())
                {
                    await Copy(response, stream, UpdateInfo.CatalogLimit, null, timeout.Token);
                    var update = UpdateInfo.Read(stream.ToArray());
                    if (update.Version > FlyPinInfo.Version)
                        await Task.Run(() => update.CheckRuntime(AppDomain.CurrentDomain.BaseDirectory), timeout.Token);
                    return update;
                }
            }
        }
    }

    internal async Task<StagedUpdate> Download(UpdateInfo update, IProgress<int> progress, CancellationToken cancel)
    {
        if (update.Version <= FlyPinInfo.Version ||
            !await Task.Run(() => update.CheckRuntime(AppDomain.CurrentDomain.BaseDirectory), cancel))
            throw new InvalidDataException("运行组件不匹配，请下载完整安装包或便携 ZIP。");
        var stage = StagedUpdate.Create();
        try
        {
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel))
            {
                timeout.CancelAfter(TimeSpan.FromMinutes(5));
                var uri = new Uri(FlyPinInfo.Repository + "/releases/download/v" + update.Version + "/" + update.Asset);
                await ReceiveProgram(uri, update, stage.Incoming, progress, timeout.Token);
                await Task.Run(() => update.VerifyProgram(stage.Incoming), timeout.Token);
                timeout.Token.ThrowIfCancellationRequested();
                File.WriteAllBytes(stage.Catalog, update.Catalog);
                if (progress != null)
                    progress.Report(100);
                return stage;
            }
        }
        catch
        {
            stage.Cleanup();
            throw;
        }
    }

    async Task ReceiveProgram(Uri uri, UpdateInfo update, string incoming, IProgress<int> progress, CancellationToken cancel)
    {
        // Only a signed catalog can select the prefix. Never append to a pre-existing file.
        string cache = Path.Combine(Portable.Temp, "resume-" + update.Digest + ".part");
        long offset = 0;
        if (File.Exists(cache))
        {
            StagedUpdate.CheckLocal(cache);
            offset = new FileInfo(cache).Length;
            if (offset <= 0 || offset >= update.Length)
            {
                File.Delete(cache);
                offset = 0;
            }
        }
        var reply = await Get(uri, cancel, offset);
        if (offset > 0 && reply.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            reply.Dispose();
            offset = 0;
            reply = await Get(uri, cancel);
        }
        using (var response = reply)
        {
            response.EnsureSuccessStatusCode();
            if (response.StatusCode == HttpStatusCode.OK)
                offset = 0; // Servers may ignore Range and return the complete asset.
            else
            {
                var range = response.Content.Headers.ContentRange;
                if (response.StatusCode != HttpStatusCode.PartialContent || offset == 0 || range == null ||
                    !String.Equals(range.Unit, "bytes", StringComparison.OrdinalIgnoreCase) ||
                    range.From != offset || range.To != update.Length - 1 || range.Length != update.Length)
                {
                    File.Delete(cache);
                    throw new InvalidDataException("更新文件续传范围与清单不符。");
                }
            }
            long remaining = update.Length - offset;
            var length = response.Content.Headers.ContentLength;
            if (length.HasValue && length.Value != remaining)
                throw new InvalidDataException("更新文件大小与清单不符。");

            bool receiving = false;
            try
            {
                using (var destination = new FileStream(incoming, FileMode.CreateNew, FileAccess.Write,
                                                        FileShare.None, 65536, true))
                {
                    if (offset > 0)
                    {
                        StagedUpdate.CheckLocal(cache);
                        using (var prefix = File.OpenRead(cache))
                        {
                            if (prefix.Length != offset)
                                throw new InvalidDataException("更新缓存已变化，请重试。");
                            await prefix.CopyToAsync(destination, 65536, cancel);
                        }
                    }
                    File.Delete(cache);
                    receiving = true;
                    await Copy(response, destination, remaining,
                        progress == null ? (Action<long>)null : bytes => progress.Report((int)((offset + bytes) * 99 / update.Length)),
                        cancel);
                    if (destination.Length != update.Length)
                        throw new EndOfStreamException("更新下载中断。");
                }
            }
            catch
            {
                if (receiving)
                {
                    try
                    {
                        long saved = new FileInfo(incoming).Length;
                        if (saved > 0 && saved < update.Length)
                            File.Move(incoming, cache);
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                throw;
            }
        }
    }

    static async Task Copy(HttpResponseMessage response, Stream destination, long limit,
                           Action<long> progress, CancellationToken cancel)
    {
        if (response.Content.Headers.ContentLength > limit)
            throw new InvalidDataException("更新文件超过大小限制。");
        using (cancel.Register(response.Dispose))
        using (var source = await response.Content.ReadAsStreamAsync())
        {
            var buffer = new byte[65536];
            long total = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, 0, buffer.Length, cancel)) != 0)
            {
                total += read;
                if (total > limit)
                    throw new InvalidDataException("更新文件超过大小限制。");
                await destination.WriteAsync(buffer, 0, read, cancel);
                if (progress != null)
                    progress(total);
            }
        }
    }

    async Task<HttpResponseMessage> Get(Uri uri, CancellationToken cancel, long offset = 0)
    {
        for (int redirect = 0; redirect < 5; redirect++)
        {
            if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
                (uri.Host != "github.com" && uri.Host != "release-assets.githubusercontent.com" &&
                 uri.Host != "objects.githubusercontent.com"))
                throw new InvalidDataException("更新下载地址不受信任。");
            HttpResponseMessage response;
            using (var request = new HttpRequestMessage(HttpMethod.Get, uri))
            {
                if (offset > 0)
                    request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(offset, null);
                response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
            }
            int status = (int)response.StatusCode;
            if (status != 301 && status != 302 && status != 303 && status != 307 && status != 308)
                return response;
            using (response)
            {
                if (response.Headers.Location == null)
                    throw new InvalidDataException("更新下载地址无效。");
                uri = new Uri(uri, response.Headers.Location);
            }
        }
        throw new InvalidDataException("更新下载重定向次数过多。");
    }
}
