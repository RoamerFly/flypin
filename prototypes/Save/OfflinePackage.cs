using System.Security.Cryptography;
using FlyPin.Updates;

namespace FlyPin.Desktop;

// A signed catalog selects the package. Neither the key nor the current
// product, version or installation type can come from an incoming file.
internal sealed class OfflinePackage
{
    private readonly byte[] signed;
    internal PackageCatalog Catalog { get; }
    internal PackageCatalog.Selection Item { get; }
    internal string Source { get; }

    internal OfflinePackage(string source, byte[] bytes, PackageCatalog catalog, PackageCatalog.Selection item)
    {
        signed = bytes;
        Catalog = catalog;
        Item = item;
        Source = source;
    }

    private static FileStream Open(string path)
    {
        if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new IOException("请选择完整的本地文件，不能使用目录或链接。");
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 131072,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
    }

    private static byte[] ReadBytes(string path)
    {
        using var file = Open(path);
        if (file.Length is 0 or > PackageCatalog.CatalogLimit) throw new InvalidDataException("更新清单大小异常。");
        byte[] bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        return bytes;
    }

    internal static RSA Trust()
    {
        using var data = typeof(OfflinePackage).Assembly.GetManifestResourceStream("FlyPin.UpdateKey.xml")
            ?? throw new IOException("程序缺少更新验证信息，请重新安装。");
        using var reader = new StreamReader(data);
        var key = RSA.Create();
        try { key.FromXmlString(reader.ReadToEnd()); return key; }
        catch { key.Dispose(); throw; }
    }

    internal static OfflinePackage Read(string manifest, string format)
    {
        using var key = Trust();
        var version = typeof(OfflinePackage).Assembly.GetName().Version!;
        return Read(manifest, System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier,
            format, new Version(version.Major, version.Minor, version.Build), key);
    }

    internal static OfflinePackage Read(string manifest, string rid, string format, Version installed, RSA key) =>
        Read(manifest, rid, [format], installed, key);

    internal static OfflinePackage Read(string manifest, string rid, string[] formats, Version installed, RSA key)
    {
        if (!Path.IsPathFullyQualified(manifest)) throw new IOException("请选择本地更新清单。");
        byte[] bytes = ReadBytes(manifest);
        var catalog = PackageCatalog.Read(bytes, key);
        var item = catalog.SelectPreferred(rid, formats, installed);
        return new OfflinePackage(Path.Combine(Path.GetDirectoryName(manifest)!, item.Asset), bytes, catalog, item);
    }

    internal string Instructions => Describe(Item);

    internal static string Describe(PackageCatalog.Selection item) => item.Action switch
    {
        UpdateAction.Current => "清单中的版本不高于当前版本，无需更新。",
        UpdateAction.FullMigration => "当前版本过旧。请先备份资料，使用完整安装包迁移，不要直接覆盖程序目录。",
        UpdateAction.PackageManager => "退出 FlyPin，使用原系统软件包管理器安装此文件，保留用户目录。",
        _ => item.Format switch
        {
            "nsis" => "退出 FlyPin 后运行此安装程序，选择原安装位置。安装程序会保留 env/data。",
            "AppImage" => "退出 FlyPin，用新 AppImage 替换原文件并在文件属性中允许执行。保留原文件以便回退。",
            "dmg" or "zip" when item.Rid.StartsWith("osx-", StringComparison.Ordinal) =>
                "退出 FlyPin 后打开此文件，在系统确认开发者身份后替换完整的 FlyPin.app，保留原应用备份。",
            _ => "解压到新的可写目录。打开新版，在设置中选择“迁移资料”，从原目录导入。确认可用后再清理旧版。"
        }
    };

    internal async Task Verify(string? inbox, IProgress<long>? progress, CancellationToken cancel)
    {
        using var key = Trust();
        await Verify(inbox, progress, cancel, key);
    }

    // Only an opted-in managed installation can receive files here. A regular
    // installation, including deb/rpm, has no writable update destination.
    internal async Task Verify(string? inbox, IProgress<long>? progress, CancellationToken cancel, RSA key, Uri? origin = null)
    {
        cancel.ThrowIfCancellationRequested();
        if (Item.Action == UpdateAction.Current) throw new IOException("无需安装相同或更低版本。");
        using var input = Open(Source);
        if (input.Length != Item.Length) throw new InvalidDataException("文件大小与更新清单不一致。");
        if (inbox == null)
        {
            await PackageTransfer.CopyVerified(Item, input, Stream.Null, progress, cancel);
            return;
        }
        if (Item.Action != UpdateAction.Stage || Item.Format is not ("zip" or "tar.gz"))
            throw new IOException("该安装方式需要通过原安装渠道更新。");
        var folder = new DirectoryInfo(inbox);
        if (folder.Name != "incoming" || !folder.Exists || folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("受管目录中的 incoming 文件夹缺失或是链接，请检查安装。");
        string current = Path.Combine(inbox, "catalog.json");
        string asset = Path.Combine(inbox, Item.Asset);
        string token = Guid.NewGuid().ToString("N");
        string data = Path.Combine(inbox, ".flypin-" + token + ".part");
        string metadata = data + ".catalog";
        bool replace = File.Exists(current);
        bool sameFolder = Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(Source)!).Equals(folder.FullName,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        if (replace)
        {
            var old = ReadBytes(current);
            if (sameFolder && old.AsSpan().SequenceEqual(signed))
            {
                await PackageTransfer.CopyVerified(Item, input, Stream.Null, progress, cancel);
                return;
            }
            var previous = PackageCatalog.Read(old, key);
            if (previous.Version >= Catalog.Version) throw new IOException("目录中已有相同或更新的版本。请直接检查本地更新。");
        }
        // If a previous attempt stopped between the two renames, validate
        // the file already in the inbox without overwriting or deleting it.
        bool reuse = sameFolder || File.Exists(asset);

        bool ownsData = false, ownsMeta = false;
        try
        {
            using var existing = reuse && !sameFolder ? Open(asset) : null;
            using (var output = reuse ? Stream.Null : new FileStream(data, FileMode.CreateNew,
                FileAccess.Write, FileShare.None, 131072, FileOptions.SequentialScan | FileOptions.Asynchronous))
            {
                ownsData = !reuse;
                await PackageTransfer.CopyVerified(Item, existing ?? input, output, progress, cancel);
                if (output is FileStream file) file.Flush(true);
            }
            if (!reuse && origin != null) DownloadOrigin.Mark(data, origin);
            using (var file = new FileStream(metadata, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsMeta = true;
                file.Write(signed);
                file.Flush(true);
            }
            cancel.ThrowIfCancellationRequested();
            // Publish the catalog last. The launcher rechecks both the signature
            // and the actual package before it can switch an installation.
            if (!reuse) { File.Move(data, asset); ownsData = false; }
            if (replace) File.Replace(metadata, current, current + "." + token + ".bak");
            else File.Move(metadata, current);
            ownsMeta = false;
        }
        finally
        {
            try { if (ownsData) File.Delete(data); }
            finally { if (ownsMeta) File.Delete(metadata); }
        }
    }
}
