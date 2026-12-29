using System.Runtime.InteropServices;
using System.Security.Cryptography;
using FlyPin.Core;
using FlyPin.Updates;

namespace FlyPin.Desktop;

// The review and the download are two user actions. Pin the reviewed bytes,
// product and package. Never fetch a second catalog or run a downloaded file.
internal sealed class LinkedPackage
{
    private readonly byte[] signed;
    private readonly Uri source;
    private readonly RSAParameters trusted;
    private readonly HttpMessageHandler? transport;
    internal PackageCatalog Catalog { get; }
    internal PackageCatalog.Selection Item { get; }
    internal string Instructions => OfflinePackage.Describe(Item);

    private LinkedPackage(Uri manifest, byte[] bytes, PackageCatalog catalog, PackageCatalog.Selection item,
        RSA key, HttpMessageHandler? handler)
    {
        signed = bytes;
        Catalog = catalog;
        Item = item;
        source = new Uri(manifest, item.Asset);
        trusted = key.ExportParameters(false);
        transport = handler;
    }

    internal static Task<LinkedPackage> CheckAsync(string address, string format, CancellationToken cancel) =>
        CheckAsync(address, [format], cancel);

    internal static async Task<LinkedPackage> CheckAsync(string address, string[] formats, CancellationToken cancel)
    {
        using var key = OfflinePackage.Trust();
        var version = typeof(LinkedPackage).Assembly.GetName().Version!;
        return await CheckAsync(address, RuntimeInformation.RuntimeIdentifier, formats,
            new Version(version.Major, version.Minor, version.Build), key, null, cancel).ConfigureAwait(false);
    }

    internal static Task<LinkedPackage> CheckAsync(string address, string rid, string format, Version installed,
        RSA key, HttpMessageHandler? handler, CancellationToken cancel) =>
        CheckAsync(address, rid, [format], installed, key, handler, cancel);

    internal static async Task<LinkedPackage> CheckAsync(string address, string rid, string[] formats, Version installed,
        RSA key, HttpMessageHandler? handler, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (address.Length > 8192 || !address.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            address.IndexOfAny(['?', '#', '\\']) >= 0 || address.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) ||
            !Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.Host.Length == 0 || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            !uri.AbsolutePath.EndsWith("/catalog.json", StringComparison.Ordinal))
            throw new IOException("请填写以 /catalog.json 结尾的 HTTPS 地址，去掉账号、查询参数和片段。");
        var bytes = handler == null
            ? await ComponentDownload.FetchCatalogAsync(uri, PackageCatalog.CatalogLimit, cancel).ConfigureAwait(false)
            : await ComponentDownload.FetchCatalogAsync(uri, PackageCatalog.CatalogLimit, handler, cancel).ConfigureAwait(false);
        cancel.ThrowIfCancellationRequested();
        var catalog = PackageCatalog.Read(bytes, key);
        var item = catalog.SelectPreferred(rid, formats, installed);
        return new LinkedPackage(uri, bytes, catalog, item, key, handler);
    }

    internal async Task<string> DownloadAsync(string? destination, string? inbox, IProgress<long> progress,
        CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (Item.Action is UpdateAction.Current or UpdateAction.Skip) throw new IOException("无需下载该版本。");
        if ((destination == null) == (inbox == null) || !Path.IsPathFullyQualified(destination ?? inbox!))
            throw new IOException("请选择本地保存目录。");
        var parent = new DirectoryInfo(destination ?? inbox!);
        if (!parent.Exists || parent.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("请选择已有的本地目录，不能使用链接。");
        if (inbox != null && (parent.Name != "incoming" || Item.Action != UpdateAction.Stage ||
            Item.Format is not ("zip" or "tar.gz")))
            throw new IOException("此更新包不能导入受管目录。");
        string result = inbox ?? Path.Combine(parent.FullName, $"FlyPin-{Catalog.Version}-{Item.Rid}-{Item.Format}");
        if (inbox == null && Path.Exists(result)) throw new IOException("此版本的下载目录已存在，请选择其他位置。");
        string cache = Path.Combine(parent.FullName, ".flypin-downloads");
        string file = transport == null
            ? await ComponentDownload.FetchPackageAsync(source, cache, Item.Length, cancel, progress).ConfigureAwait(false)
            : await ComponentDownload.FetchPackageAsync(source, cache, Item.Length, transport, cancel, progress).ConfigureAwait(false);

        // Take ownership before checking the digest. A later request for the
        // same URL cannot replace the file being verified or delivered.
        string stage = Directory.CreateDirectory(Path.Combine(cache, Guid.NewGuid().ToString("N"))).FullName;
        string part = Path.Combine(stage, "package.part");
        string asset = Path.Combine(stage, Item.Asset);
        string manifest = Path.Combine(stage, "catalog.json");
        bool published = false;
        try
        {
            File.Move(file, part);
            using var key = RSA.Create();
            key.ImportParameters(trusted);
            var package = new OfflinePackage(part, signed, Catalog, Item);
            await package.Verify(inbox, null, cancel, key, source).ConfigureAwait(false);
            if (inbox != null) return result;
            cancel.ThrowIfCancellationRequested();
            DownloadOrigin.Mark(part, source);
            File.Move(part, asset);
            using (var output = new FileStream(manifest, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(signed);
                output.Flush(true);
            }
            cancel.ThrowIfCancellationRequested();
            Directory.Move(stage, result);
            published = true;
            return result;
        }
        finally
        {
            if (!published)
            {
                Cleanup(() => File.Delete(part));
                Cleanup(() => File.Delete(asset));
                Cleanup(() => File.Delete(manifest));
                Cleanup(() => Directory.Delete(stage));
            }
            Cleanup(() => Directory.Delete(cache)); // Only if empty. Keep other resumable transfers.
        }
    }

    private static void Cleanup(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
