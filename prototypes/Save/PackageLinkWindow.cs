using Avalonia.Controls;
using FlyPin.Updates;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
#if CLASSIC_NATIVE
    private Func<string, string, CancellationToken, Task<UpdatePreview?>>? updateSourceFixture;
#endif

    // Never infer a network update source. A manual check reads only the
    // selected managed inbox or the signed HTTPS catalog typed in this dialog.
    private async Task<string?> ShowClassicUpdate(Window owner)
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
            var installation = new ComponentInstallation("隔离检查", Portable.Data, "") { UpdateFormats = ["zip"] };
            var inbox = Path.Combine(Portable.Data, "incoming");
            var Read = updateSourceFixture ?? throw new InvalidOperationException("Missing isolated update source.");
#else
            var installation = ComponentInstallation.Detect(AppContext.BaseDirectory);
            if (installation.UpdateFormats.Length == 0) throw new IOException(installation.Recovery);
            string? inbox = null;
            if (PortableLaunch.Managed)
            {
                if (installation.Folder == null) throw new IOException("无法确定托管更新目录，请通过原安装渠道更新。");
                inbox = Path.Combine(installation.Folder, "incoming");
                try
                {
                    string skipped = PortableLaunch.ReadSkipped(Portable.Data, LegacySkipped());
                    if (skipped.Length != 0) history += $"\n已跳过 {skipped} 的启动提醒，仍可手动更新。";
                }
                catch (Exception) { history += "\n读取跳过记录失败。"; }
            }
            async Task<UpdatePreview?> Read(string address, string format, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                if (address.Length != 0)
                {
                    var online = await LinkedPackage.CheckAsync(address, format, token);
                    return new(online.Catalog.Version.ToString(), online.Catalog.MinimumVersion.ToString(),
                        online.Catalog.Notes, online.Instructions, online.Item.Asset, online.Item.Length,
                        online.Item.Action, online.DownloadAsync);
                }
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
                    string message = local.Item.Action == UpdateAction.Stage
                        ? "已核对本地签名清单。继续后会核对完整包并再次确认重启。" : local.Instructions;
                    if (local.Item.Action == UpdateAction.Stage && !File.Exists(local.Source))
                        throw new IOException("未找到 " + local.Item.Asset + "，请重新导入完整包。");
                    return new UpdatePreview(local.Catalog.Version.ToString(), local.Catalog.MinimumVersion.ToString(),
                        local.Catalog.Notes, message, local.Item.Asset, local.Item.Length, local.Item.Action, null);
                }, token);
            }

#endif
            var dialog = new ClassicUpdateWindow(installation, inbox, owner != this, history.Trim(), Read,
                SaveSkip, error => lastUpdateFailure = error, ShowOfflinePackage);
            bool accepted = await ShowSettingsDialog(dialog, owner);
            if (closed) return null;
            if (dialog.ImportedVersion is { } version && dialog.SkippedVersion != version)
            {
                offeredVersion = version;
                UpdateLabel.Text = "已导入本地更新 " + version;
                UpdateNotice.IsVisible = true;
            }
            return accepted ? dialog.AcceptedVersion : null;
        }
        finally { updateCheck = false; }
    }
}
