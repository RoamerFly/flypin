using Avalonia.Controls;
using FlyPin.Updates;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
#if CLASSIC_NATIVE
    private Func<string, string, CancellationToken, Task<UpdatePreview?>>? updateSourceFixture;
    private string? ordinaryTestRoot;
    private System.Security.Cryptography.RSAParameters? ordinaryTestKey;
    private HttpMessageHandler? ordinaryTestTransport;
#endif

    // A signed .app and a mounted AppImage must never be treated as writable
    // installations. Their read-only inbox lives in the persistent profile.
    private static string LocalOfferRoot(string root) => OperatingSystem.IsWindows() ? root : Portable.Data;

    private static string[] OfferFormats(string root, string? format)
    {
        var installation = ComponentInstallation.Detect(root);
        if (installation.UpdateFormats.Length == 0) throw new IOException(installation.Recovery);
        if (string.IsNullOrEmpty(format)) return installation.UpdateFormats;
        if (!installation.UpdateFormats.Contains(format))
            throw new IOException("安装方式已变化，请关闭后重新检查。");
        return [format];
    }

    // This is a read-only local candidate, never a managed staging directory.
    private Task<UpdatePreview?> ReadOrdinaryOffer(string? format, CancellationToken token) =>
        Task.Run<UpdatePreview?>(async () =>
        {
            if (PortableLaunch.Managed)
                throw new IOException("当前启动方式不使用普通本地候选包。");
#if CLASSIC_NATIVE
            string root = ordinaryTestRoot ?? throw new IOException("Missing isolated application folder.");
#else
            string root = AppContext.BaseDirectory;
#endif
            string localRoot = LocalOfferRoot(root);
            if (OperatingSystem.IsWindows())
            {
                string? drive = Path.GetPathRoot(localRoot);
                if (drive is not { Length: 3 } || drive[1] != ':' ||
                    new DriveInfo(drive).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram))
                    throw new IOException("只检查本地磁盘中的更新包。");
            }
            static void Local(string path)
            {
                const FileAttributes recall = (FileAttributes)(0x40000 | 0x400000);
                if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Offline | recall)) != 0)
                    throw new IOException("本地更新目录和文件不能是链接或云端占位文件。");
            }
            var parents = new Stack<string>();
            for (DirectoryInfo? dir = new(localRoot); dir != null; dir = dir.Parent) parents.Push(dir.FullName);
            foreach (var path in parents) Local(path);
            string folder = Path.Combine(localRoot, "incoming");
            string catalog = Path.Combine(folder, "catalog.json");
            try { Local(folder); Local(catalog); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
            token.ThrowIfCancellationRequested();
            string[] formats = OfferFormats(root, format);
#if CLASSIC_NATIVE
            using var key = System.Security.Cryptography.RSA.Create();
            key.ImportParameters(ordinaryTestKey ?? throw new IOException("Missing isolated verification fixture."));
#else
            using var key = OfflinePackage.Trust();
#endif
            var version = typeof(OfflinePackage).Assembly.GetName().Version!;
            var local = OfflinePackage.Read(catalog, System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier,
                formats, new Version(version.Major, version.Minor, version.Build), key);
            if (local.Item.Action != UpdateAction.Current)
            {
                try { Local(local.Source); }
                catch (FileNotFoundException) { throw new IOException("未找到 " + local.Item.Asset + "，请提供完整包。"); }
                await local.Verify(null, null, token, key);
            }
            string where = OperatingSystem.IsWindows() ? "程序目录 incoming 文件夹" : folder;
            return new UpdatePreview(local.Catalog.Version.ToString(), local.Catalog.MinimumVersion.ToString(),
                local.Catalog.Notes, where + " 中的本地候选。未检查线上版本。\n" + local.Instructions,
                local.Item.Asset, local.Item.Length, local.Item.Action, null, UpdateOrigin.LocalPackage, local.Item.Format);
        }, token);

    private async Task<UpdatePreview> ReadLinkedOffer(string address, string? format, CancellationToken cancel)
    {
        // Only the catalog check has the classic 18-second deadline. A download
        // is a separate user action and carries its own cancellation token.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(TimeSpan.FromSeconds(18));
        var token = deadline.Token;
#if CLASSIC_NATIVE
        string root = ordinaryTestRoot ?? throw new IOException("Missing isolated application folder.");
#else
        string root = AppContext.BaseDirectory;
#endif
        string[] formats = OfferFormats(root, format);
#if CLASSIC_NATIVE
        using var key = System.Security.Cryptography.RSA.Create();
        key.ImportParameters(ordinaryTestKey ?? throw new IOException("Missing isolated verification fixture."));
        var version = typeof(LinkedPackage).Assembly.GetName().Version!;
        var online = await LinkedPackage.CheckAsync(address,System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier,
            formats,new Version(version.Major,version.Minor,version.Build),key,
            ordinaryTestTransport ?? throw new IOException("No private catalog transport."),token);
#else
        var online = await LinkedPackage.CheckAsync(address,formats,token);
#endif
        token.ThrowIfCancellationRequested();
        return FlyPin.Desktop.UpdatePreview.Create(online.Catalog,online.Item,root,online.DownloadAsync);
    }

    // Only the startup notice can carry a previously verified linked preview.
    private async Task<string?> ShowClassicUpdate(Window owner, UpdatePreview? startupOffer = null)
    {
        if (updateCheck || closed) return null;
        updateCheck = true;
        ++offerGeneration;
        reviewedUpdate = true;
        try
        {
            string history = lastUpdateFailure.Length > 0 ? "上次操作　" + lastUpdateFailure : "";
#if CLASSIC_NATIVE
            // Entry tests exercise the real modal and its owner, without a live source.
            bool ordinary = ordinaryTestRoot != null;
            var installation = ordinary ? ComponentInstallation.Detect(ordinaryTestRoot!) :
                new ComponentInstallation("隔离检查", Portable.Data, "") { UpdateFormats = ["zip"] };
            string? inbox = ordinary ? null : Path.Combine(Portable.Data, "incoming");
            async Task<UpdatePreview?> Read(string address, string format, CancellationToken token)
            {
                if (!ordinary)
                    return await (updateSourceFixture ?? throw new InvalidOperationException("Missing isolated update source."))(address, format, token);
                if (address.Length != 0) return await ReadLinkedOffer(address,format,token);
                return await ReadOrdinaryOffer(format,token);
            }
#else
            bool ordinary = !PortableLaunch.Managed;
            var installation = ComponentInstallation.Detect(AppContext.BaseDirectory);
            if (installation.UpdateFormats.Length == 0) throw new IOException(installation.Recovery);
            string? inbox = null;
            if (PortableLaunch.Managed)
            {
                if (installation.Folder == null) throw new IOException("无法确定托管更新目录，请通过原安装渠道更新。");
                inbox = Path.Combine(installation.Folder, "incoming");
            }
            async Task<UpdatePreview?> Read(string address, string format, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                if (address.Length != 0) return await ReadLinkedOffer(address,format,token);
                if (ordinary) return await ReadOrdinaryOffer(format, token);
                if (inbox == null) throw new IOException("请先填写可信的 HTTPS 清单链接或选择离线更新。");
                string catalog = Path.Combine(inbox, "catalog.json");
                return await Task.Run<UpdatePreview?>(() =>
                {
                    var folder = new DirectoryInfo(inbox);
                    if (folder.LinkTarget != null || folder.Exists && folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
                        throw new IOException("本地更新目录不能是链接。");
                    if (!File.Exists(catalog)) return null;
                    var local = OfflinePackage.Read(catalog, format);
                    token.ThrowIfCancellationRequested();
                    if (local.Item.Action == UpdateAction.Stage && !File.Exists(local.Source))
                        throw new IOException("未找到 " + local.Item.Asset + "，请重新导入完整包。");
                    return FlyPin.Desktop.UpdatePreview.Create(local.Catalog, local.Item, AppContext.BaseDirectory);
                }, token);
            }

#endif
            if (inbox != null || ordinary)
            {
                try
                {
                    string skipped = PortableLaunch.ReadSkipped(Portable.Data, LegacySkipped());
                    if (skipped.Length != 0) history += $"\n已跳过 {skipped} 的启动提醒，仍可手动更新。";
                }
                catch (Exception) { history += "\n读取跳过记录失败。"; }
            }
            var dialog = new ClassicUpdateWindow(installation, inbox, owner != this, history.Trim(), Read,
                SaveSkip, error => lastUpdateFailure = error, ShowOfflinePackage, ordinary, startupOffer);
            bool accepted = await ShowSettingsDialog(dialog, owner);
            if (closed) return null;
            if (dialog.ImportedVersion is { } version && dialog.SkippedVersion != version)
            {
                ShowUpdateNotice("已导入本地更新 ", version, null);
            }
            return accepted ? dialog.AcceptedVersion : null;
        }
        finally { updateCheck = false; }
    }
}
