using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FlyPin.Updates;

public enum UpdateAction { Current, Skip, FullMigration, PackageManager, Stage }

public sealed class PackageCatalog
{
    // The source and target are supplied by the client, never inferred from a downloaded filename.
    public const int CatalogLimit = 256 * 1024;
    private const long PackageLimit = 2L * 1024 * 1024 * 1024;
    private sealed record Envelope(byte[] Payload, byte[] Signature);
    private sealed record Manifest(int Schema, string Product, string Channel, string Version,
        string MinimumVersion, string Notes, Entry[] Packages);
    private sealed record Entry(string Rid, string Format, string Asset, long Length, string Sha256,
        long ExpandedBytes = 0, string? TreeSha256 = null);
    private static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        MaxDepth = 6
    };

    public Version Version { get; }
    public Version MinimumVersion { get; }
    public string Notes { get; }
    private readonly Dictionary<(string Rid, string Format), Entry> entries = new();
    private readonly bool? windowsDesktop;

    private static Version Parse(string value)
    {
        if (!Version.TryParse(value, out var v) || v.Major >= 65535 || v.Minor >= 65535 ||
            v.Build is < 0 or >= 65535 || v.Revision != -1 || v.ToString(3) != value)
            throw new InvalidDataException("无效的更新版本。");
        return v;
    }

    private static string ExpectedName(Entry item, string version, string product = "FlyPin") => (item.Rid, item.Format) switch
    {
        ("win-x64", "nsis") => $"{product}-{version}-Windows-x64-installer.exe",
        ("win-x64", "zip") => $"{product}-{version}-Windows-x64-portable.zip",
        ("osx-arm64" or "osx-x64", "dmg" or "zip") => $"FlyPin-{version}-{item.Rid}.{item.Format}",
        ("linux-x64", "deb") => $"flypin_{version}-1_amd64.deb",
        ("linux-x64", "rpm") => $"flypin-{version}-1.x86_64.rpm",
        ("linux-x64", "AppImage" or "tar.gz") => $"FlyPin-{version}-linux-x64.{item.Format}",
        _ => throw new InvalidDataException("不支持的系统或安装类型。")
    };

    private PackageCatalog(Manifest data)
    {
        if (data.Schema != 2 || data.Product != "FlyPin" || data.Channel != "stable" ||
            string.IsNullOrWhiteSpace(data.Notes) || data.Notes.Length > 22000 ||
            data.Packages.Length is 0 or > 10)
            throw new InvalidDataException("不支持的更新清单。");
        Version = Parse(data.Version);
        MinimumVersion = Parse(data.MinimumVersion);
        Notes = data.Notes;
        if (MinimumVersion > Version) throw new InvalidDataException("最低版本高于目标版本。");
        foreach (var item in data.Packages)
        {
            if (item is null) throw new InvalidDataException("更新包为空。");
            if ((item.Rid, item.Format) is ("win-x64", "zip") or ("linux-x64", "tar.gz"))
            {
                if (item.ExpandedBytes is <= 0 or > 4294967296L || item.TreeSha256 is not { Length: 64 } ||
                    !item.TreeSha256.All(char.IsAsciiHexDigitLower))
                    throw new InvalidDataException("缺少便携包文件清单摘要或解压尺寸无效。");
            }
            // A signed catalog can publish either Windows product line. Its
            // installer and ZIP must agree, and the client chooses independently.
            bool desktop = item.Rid == "win-x64" && item.Asset == ExpectedName(item, data.Version, "FlyPin-Desktop");
            if (item.Rid == "win-x64")
            {
                if (windowsDesktop.HasValue && windowsDesktop.Value != desktop)
                    throw new InvalidDataException("更新清单混用了不同的 Windows 产品。");
                windowsDesktop = desktop;
            }
            if ((!desktop && item.Asset != ExpectedName(item, data.Version)) ||
                item.Length is <= 0 or > PackageLimit || item.Sha256.Length != 64 ||
                !item.Sha256.All(char.IsAsciiHexDigitLower) || !entries.TryAdd((item.Rid, item.Format), item))
                throw new InvalidDataException("更新文件信息无效或重复。");
        }
    }

    // trustedKey comes from the application, not the catalog or the package directory.
    public static PackageCatalog Read(ReadOnlySpan<byte> catalog, RSA trustedKey)
    {
        if (catalog.Length is 0 or > CatalogLimit) throw new InvalidDataException("更新清单大小异常。");
        try
        {
            var envelope = JsonSerializer.Deserialize<Envelope>(catalog, Strict);
            if (envelope is null || envelope.Payload.Length == 0 || trustedKey.KeySize < 2048 ||
                envelope.Signature.Length != trustedKey.KeySize / 8 ||
                !trustedKey.VerifyData(envelope.Payload, envelope.Signature, HashAlgorithmName.SHA256,
                    RSASignaturePadding.Pkcs1))
                throw new InvalidDataException("更新签名校验失败。");
            var data = JsonSerializer.Deserialize<Manifest>(envelope.Payload, Strict);
            return new PackageCatalog(data ?? throw new InvalidDataException("空更新清单。"));
        }
        catch (JsonException ex) { throw new InvalidDataException("更新清单格式无效。", ex); }
        catch (CryptographicException ex) { throw new InvalidDataException("更新签名无效。", ex); }
    }

    public sealed class Selection
    {
        public UpdateAction Action { get; }
        public string Asset { get; }
        public long Length { get; }
        public bool IsDesktop { get; }
        internal string Digest { get; }
        internal string Rid { get; }
        internal string Format { get; }
        internal long ExpandedBytes { get; }
        internal string? TreeSha256 { get; }
        internal Version Version { get; }
        internal Selection(UpdateAction action, string asset, long length, string digest,
            string rid, string format, long expandedBytes, string? treeSha256, Version version, bool desktop)
        {
            (Action, Asset, Length, Digest) = (action, asset, length, digest);
            IsDesktop = desktop;
            (Rid, Format, ExpandedBytes, TreeSha256, Version) = (rid, format, expandedBytes, treeSha256, version);
        }
    }

    // Preserve the existing signature and keep every old caller on its original line.
    public Selection Select(string rid, string format, Version installed, Version? skipped = null) =>
        Select(rid, format, installed, desktop: false, skipped: skipped);

    // A startup check can accept several formats for the same installation.
    // Keep the installation's order and still use the normal product checks.
    internal Selection SelectPreferred(string rid, IReadOnlyList<string> formats, Version installed)
    {
        foreach (var format in formats)
            if (entries.ContainsKey((rid, format)))
                return Select(rid, format, installed, desktop: rid == "win-x64");
        throw new InvalidDataException("没有匹配当前架构和安装方式的更新包。");
    }

    public Selection Select(string rid, string format, Version installed, bool desktop, Version? skipped = null)
    {
        if (!entries.TryGetValue((rid, format), out var item))
            throw new InvalidDataException("没有匹配当前架构和安装方式的更新包。");
        if (desktop != (rid == "win-x64" && windowsDesktop == true))
            throw new InvalidDataException("更新包与当前 FlyPin 产品不匹配。");
        var current = Parse(installed.ToString());
        var action = current >= Version ? UpdateAction.Current :
            current < MinimumVersion ? UpdateAction.FullMigration :
            skipped == Version ? UpdateAction.Skip :
            format is "deb" or "rpm" ? UpdateAction.PackageManager : UpdateAction.Stage;
        return new Selection(action, item.Asset, item.Length, item.Sha256,
            rid, format, item.ExpandedBytes, item.TreeSha256, Version, desktop);
    }
}
