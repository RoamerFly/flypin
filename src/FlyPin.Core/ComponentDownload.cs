using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace FlyPin.Core;

// Transport only. Callers must authenticate catalogs, check package digests,
// or match repair files to the installed component manifest before use.
public static class ComponentDownload
{
    private const long Maximum = 1L << 30;
    private const long PackageMaximum = 2L << 30;
    private const int CatalogMaximum = 256 * 1024;
    private static readonly TimeSpan Idle = TimeSpan.FromMinutes(2);
    private sealed record Resume(long Offset, long Total, EntityTagHeaderValue ETag, string Endpoint);

    private static SocketsHttpHandler Handler() => new() {
        AllowAutoRedirect = false, UseCookies = false,
        Credentials = null, DefaultProxyCredentials = null, AutomaticDecompression = DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(30)
    };

    // null uses the system proxy. An empty string explicitly bypasses it.
    public static async Task<string> FetchAsync(Uri source, string cacheDirectory, string? proxy,
        CancellationToken token, IProgress<long>? progress = null)
    {
        using var handler = Handler();
        handler.UseProxy = proxy != "";
        if (proxy is { Length: > 0 })
        {
            if (!Uri.TryCreate(proxy, UriKind.Absolute, out var address) ||
                address.Scheme is not ("http" or "https") || address.Host.Length == 0 || address.UserInfo.Length != 0 ||
                address.AbsolutePath != "/" || address.Query.Length != 0 || address.Fragment.Length != 0)
                throw new ArgumentException("请选择不含账号和密码的 HTTP 或 HTTPS 代理地址。");
            handler.Proxy = new WebProxy(address);
        }
        return await FetchAsync(source, cacheDirectory, handler, token, progress).ConfigureAwait(false);
    }

    public static async Task<string> FetchPackageAsync(Uri source, string cacheDirectory, long expectedLength,
        CancellationToken token, IProgress<long>? progress = null)
    {
        using var handler = Handler();
        return await FetchPackageAsync(source, cacheDirectory, expectedLength, handler, token, progress).ConfigureAwait(false);
    }

    public static async Task<byte[]> FetchCatalogAsync(Uri source, int limit, CancellationToken token)
    {
        using var handler = Handler();
        return await FetchCatalogAsync(source, limit, handler, token).ConfigureAwait(false);
    }

    private static bool Allowed(Uri uri) => uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps &&
        uri.Host.Length > 0 && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0;

    private static Uri? Redirect(HttpResponseMessage response, Uri uri, ref int redirects)
    {
        if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308)) return null;
        if (++redirects > 5 || response.Headers.Location is not { } location ||
            !Uri.TryCreate(uri, location, out var next) || !Allowed(next))
            throw new InvalidDataException("下载地址跳转无效，请使用完整的 HTTPS 下载地址。");
        return next;
    }

    private static bool Encoded(HttpContentHeaders headers) =>
        headers.ContentEncoding.Any(c => !c.Equals("identity", StringComparison.OrdinalIgnoreCase));

    internal static async Task<byte[]> FetchCatalogAsync(Uri source, int limit, HttpMessageHandler handler,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (limit is < 1 or > CatalogMaximum) throw new ArgumentOutOfRangeException(nameof(limit));
        if (!Allowed(source)) throw new ArgumentException("请使用不含账号和密码的 HTTPS 更新清单地址。");
        using var client = new HttpClient(handler, disposeHandler: false) { Timeout = Idle };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(Idle); // One deadline, including redirects and a chunked body.
        int redirects = 0;
        try
        {
            while (true)
            {
                timeout.Token.ThrowIfCancellationRequested();
                using var request = new HttpRequestMessage(HttpMethod.Get, source);
                request.Headers.AcceptEncoding.ParseAdd("identity");
                request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                    .ConfigureAwait(false);
                if (Redirect(response, source, ref redirects) is { } next)
                {
                    source = next;
                    continue;
                }
                if (response.StatusCode != HttpStatusCode.OK)
                    throw new IOException($"获取更新清单失败，服务器状态码 {(int)response.StatusCode}。");
                var headers = response.Content.Headers;
                long? length = headers.ContentLength;
                if (Encoded(headers) || headers.Contains("Content-Range") ||
                    (length.HasValue ? length.Value <= 0 || length.Value > limit : headers.Contains("Content-Length")))
                    throw new InvalidDataException("更新清单大小或编码异常。");
                // One extra byte distinguishes a complete body at the exact limit from overflow.
                var bytes = new byte[(int)(length ?? limit) + 1];
                await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                int used = 0;
                while (used < bytes.Length)
                {
                    int n = await stream.ReadAsync(bytes.AsMemory(used), timeout.Token).ConfigureAwait(false);
                    timeout.Token.ThrowIfCancellationRequested();
                    if (n == 0) break;
                    used += n;
                }
                if (used == 0 || used == bytes.Length || length.HasValue && used != length.Value)
                    throw new InvalidDataException("更新清单为空、过大或未完整传输。");
                return bytes[..used];
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new IOException("获取更新清单超时，请检查网络后重试。");
        }
        catch (HttpRequestException)
        {
            throw new IOException("获取更新清单失败，请检查地址和网络后重试。");
        }
    }

    private static string Key(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static void RejectLink(FileSystemInfo entry)
    {
        entry.Refresh();
        if (entry.LinkTarget != null || entry.Exists && (entry.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("组件缓存不能使用链接目录或文件。");
    }

    private static void EnsureDirectory(DirectoryInfo directory)
    {
        if (directory.Parent is { } parent) EnsureDirectory(parent);
        RejectLink(directory);
        if (!directory.Exists)
        {
            if (OperatingSystem.IsWindows()) directory.Create();
            else Directory.CreateDirectory(directory.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            RejectLink(directory);
        }
    }

    private static bool Strong(EntityTagHeaderValue? value) =>
        value is { IsWeak: false, Tag.Length: >= 3 and <= 512 } && value.Tag != "*" &&
        !value.Tag.Any(char.IsControl) && value.Tag.IndexOfAny([':', '?', '@', '\\']) < 0;

    private static Resume? ReadResume(string part, string metadata, long? expectedLength)
    {
        var file = new FileInfo(part);
        var state = new FileInfo(metadata);
        long maximum = expectedLength ?? Maximum;
        if (!file.Exists || !state.Exists || file.Length <= 0 || file.Length >= maximum || state.Length > 4096) return null;
        var fields = File.ReadAllLines(metadata);
        if (fields.Length != 3 || !EntityTagHeaderValue.TryParse(fields[0], out var etag) || !Strong(etag) ||
            !long.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var total) ||
            total > maximum || expectedLength.HasValue && total != expectedLength.Value ||
            total <= file.Length || fields[2].Length != 64) return null;
        return new(file.Length, total, etag, fields[2]);
    }

    internal static Task<string> FetchAsync(Uri source, string cacheDirectory, HttpMessageHandler handler,
        CancellationToken token, IProgress<long>? progress = null) =>
        FetchFileAsync(source, cacheDirectory, null, handler, token, progress);

    internal static Task<string> FetchPackageAsync(Uri source, string cacheDirectory, long expectedLength,
        HttpMessageHandler handler, CancellationToken token, IProgress<long>? progress = null) =>
        FetchFileAsync(source, cacheDirectory, expectedLength, handler, token, progress);

    private static async Task<string> FetchFileAsync(Uri source, string cacheDirectory, long? expectedLength,
        HttpMessageHandler handler, CancellationToken token, IProgress<long>? progress)
    {
        token.ThrowIfCancellationRequested();
        if (expectedLength is < 1 or > PackageMaximum) throw new ArgumentOutOfRangeException(nameof(expectedLength));
        if (!Allowed(source)) throw new ArgumentException("请使用不含账号和密码的 HTTPS 安装包地址。");
        if (!Path.IsPathFullyQualified(cacheDirectory)) throw new ArgumentException("缓存目录必须使用绝对路径。");
        var directory = new DirectoryInfo(cacheDirectory);
        EnsureDirectory(directory);
        // Keep component keys stable. A newly signed package with the same URL
        // and a different length cannot reuse an earlier package's prefix.
        string key = expectedLength is long length
            ? Key("package\n" + length.ToString(CultureInfo.InvariantCulture) + "\n" + source.AbsoluteUri)
            : Key(source.AbsoluteUri);
        string prefix = Path.Combine(directory.FullName, key);
        string part = prefix + ".part", metadata = prefix + ".etag";
        string complete = prefix + (expectedLength.HasValue ? ".download" : ".zip");
        foreach (string file in new[] { part, metadata, complete, prefix + ".lock" }) RejectLink(new FileInfo(file));
        using var gate = new FileStream(prefix + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite,
            FileShare.None, 1, FileOptions.DeleteOnClose);
        using var client = new HttpClient(handler, disposeHandler: false) { Timeout = Idle };
        var saved = ReadResume(part, metadata, expectedLength);
        var uri = source;
        int redirects = 0;
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                // Signed query strings may rotate. Never send one endpoint's
                // validator to another host or path in a redirect chain.
                string endpoint = Key(uri.GetLeftPart(UriPartial.Path));
                bool ranged = saved != null && endpoint == saved.Endpoint;
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.AcceptEncoding.ParseAdd("identity");
                if (ranged)
                {
                    request.Headers.Range = new RangeHeaderValue(saved!.Offset, null);
                    request.Headers.IfRange = new RangeConditionHeaderValue(saved.ETag);
                }
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                    .ConfigureAwait(false);
                if (Redirect(response, uri, ref redirects) is { } next)
                {
                    uri = next;
                    continue;
                }
                bool append = response.StatusCode == HttpStatusCode.PartialContent;
                var tag = response.Headers.ETag;
                var headers = response.Content.Headers;
                // Even if the server also changed its validator, a partial
                // update describing a different package must not be retried.
                if (append && ranged && expectedLength is long expected &&
                    (headers.ContentRange?.Length != expected || headers.ContentLength != expected - saved!.Offset))
                    throw new InvalidDataException("更新包片段长度与签名清单不一致。");
                if (ranged && (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable ||
                    append && !saved!.ETag.Equals(tag)))
                {
                    // At most one restart, without Range. Never join two versions.
                    saved = null;
                    File.Delete(metadata);
                    File.Delete(part);
                    continue;
                }
                if (append && !ranged) throw new InvalidDataException("服务器返回了未请求的文件片段。");
                if (!append && response.StatusCode != HttpStatusCode.OK)
                    throw new IOException($"下载失败，服务器状态码 {(int)response.StatusCode}。");
                if (headers.ContentLength is not long size || size <= 0 || size > (expectedLength ?? Maximum) ||
                    Encoded(headers))
                    throw new InvalidDataException(expectedLength.HasValue
                        ? "更新包大小或编码异常，请核对更新清单。" : "安装包大小或编码异常，最大支持 1 GiB。");
                long offset = append ? saved!.Offset : 0;
                long total = append ? saved!.Total : size;
                if (expectedLength.HasValue && total != expectedLength.Value)
                    throw new InvalidDataException("更新包长度与签名清单不一致。");
                if (append)
                {
                    var span = headers.ContentRange;
                    if (span == null || !span.Unit.Equals("bytes", StringComparison.OrdinalIgnoreCase) ||
                        span.From != offset || span.To != total - 1 || span.Length != total || size != total - offset)
                        throw new InvalidDataException("服务器返回的文件片段范围不正确。");
                }
                else
                {
                    if (headers.Contains("Content-Range")) throw new InvalidDataException("完整安装包响应格式错误。");
                    File.Delete(metadata);
                    File.Delete(part);
                    if (Strong(tag))
                    {
                        // No original URL, query, redirect location or proxy goes to disk.
                        using var state = File.Open(metadata, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                        state.Write(Encoding.UTF8.GetBytes(tag!.Tag + "\n" + total.ToString(CultureInfo.InvariantCulture) + "\n" + endpoint));
                    }
                }
                bool resumable = Strong(tag);
                try
                {
                    await Receive(response.Content, part, offset, total, token, progress).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    RejectLink(new FileInfo(complete));
                    File.Move(part, complete, overwrite: true);
                    File.Delete(metadata);
                    return complete;
                }
                finally
                {
                    if (!resumable) File.Delete(part);
                }
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new IOException("下载超时，请检查网络后重试。");
        }
        catch (HttpRequestException)
        {
            throw new IOException("下载连接失败，请检查地址和代理后重试。");
        }
    }

    private static async Task Receive(HttpContent content, string part, long offset, long total,
        CancellationToken token, IProgress<long>? progress)
    {
        RejectLink(new FileInfo(part));
        await using var file = new FileStream(part, offset > 0 ? FileMode.Open : FileMode.CreateNew,
            FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (file.Length != offset) throw new IOException("下载片段已变化，请重试。");
        file.Position = offset;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(Idle);
        await using var stream = await content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        var buffer = new byte[131072];
        long reported = offset;
        progress?.Report(offset);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            timeout.CancelAfter(Idle);
            int n = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, total - offset + 1)),
                timeout.Token).ConfigureAwait(false);
            if (n == 0) break;
            if (n > total - offset) throw new InvalidDataException("下载内容超出声明的文件长度。");
            await file.WriteAsync(buffer.AsMemory(0, n), token).ConfigureAwait(false);
            offset += n;
            if (offset - reported >= 256 * 1024)
            {
                progress?.Report(offset);
                reported = offset;
            }
        }
        if (offset != total) throw new IOException("下载中断，请使用同一地址重试。");
        await file.FlushAsync(token).ConfigureAwait(false);
        progress?.Report(total);
    }
}
