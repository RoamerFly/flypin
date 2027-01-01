using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Forms;

internal partial class Workbench
{
    bool checkingUpdate;
    readonly System.Windows.Forms.Timer updateTimer = new System.Windows.Forms.Timer { Interval = 5000 };

    void StartUpdateChecks()
    {
        if (PortableLaunch.Managed)
        {
            string notice = PortableLaunch.FailureNotice();
            if (notice.Length != 0) { JadeDialog.Show(notice, "FlyPin 更新"); return; }
        }
        updateTimer.Tick += (s, e) =>
        {
            if (busy || capturing || customCaptureOpen || checkingUpdate)
                return;
            updateTimer.Stop();
            if (prefs.CheckUpdatesOnStartup)
            {
                if (PortableLaunch.Managed) StartupPortableOffer();
                else StartupUpdateCheck();
            }
        };
        updateTimer.Start();
        if (PortableLaunch.Managed) return;
        try { UpdateInstaller.CleanCompletedStages(); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    async void StartupPortableOffer()
    {
        if (PortableBusy() || checkingUpdate || exit) return;
        var version = await PortableLaunch.OfferAsync(Portable.Data, prefs.SkippedUpdateVersion);
        if (IsDisposed || Disposing || exit || version.Length == 0 || PortableBusy() ||
            checkingUpdate || !prefs.CheckUpdatesOnStartup || (Form.ActiveForm != null && Form.ActiveForm != this)) return;
        var result = JadeDialog.PortableOffer("发现本地更新 " + version + "。是否查看并验证更新包？", true);
        if (result == DialogResult.Ignore) SkipPortableVersion(version);
        else if (result == DialogResult.Yes) CheckPortableUpdate();
    }

    void SkipPortableVersion(string version)
    {
        try { prefs.SkipUpdate(Portable.Data, version, true); }
        catch (Exception) { JadeDialog.Show("无法保存跳过设置，请检查资料目录的写入权限。", "FlyPin 更新"); }
    }

    async void StartupUpdateCheck()
    {
        checkingUpdate = true;
        UpdateInfo found = null;
        try { found = await UpdateClient.Shared.Check(CancellationToken.None); }
        catch (Exception) { }
        finally { checkingUpdate = false; }
        if (IsDisposed || Disposing || !prefs.CheckUpdatesOnStartup || found == null ||
            found.Version <= FlyPinInfo.Version || found.Version.ToString() == prefs.SkippedUpdateVersion)
            return;
        if (busy || capturing || customCaptureOpen)
        {
            updateTimer.Interval = 15000;
            updateTimer.Start();
            return;
        }
        CheckForUpdates(null, found);
    }

    bool PortableBusy()
    {
        return capturing || busy || customCaptureOpen || pins.Count > 0 || (chat != null && chat.Visible);
    }

    async void CheckPortableUpdate(bool rollback = false)
    {
        if (checkingUpdate) return;
        updateTimer.Stop();
        if (PortableBusy())
        {
            JadeDialog.Show("请先结束截图、录制或编辑，关闭贴图和问答窗口后再更新。", "FlyPin 更新");
            return;
        }
        checkingUpdate = true;
        try
        {
            using (var pending = await PortableLaunch.PrepareAsync(rollback))
            {
                if (IsDisposed || Disposing) return;
                if (PortableBusy()) throw new InvalidOperationException("当前有正在进行的操作，更新已取消。");
                if (rollback)
                {
                    if (!JadeDialog.ConfirmRollback(pending.RollbackPrompt)) return;
                }
                else
                {
                    var answer = JadeDialog.PortableOffer("版本 " + pending.VersionText + " 已通过验证。确认退出并重启 FlyPin？", false);
                    if (answer == DialogResult.Ignore) SkipPortableVersion(pending.VersionText);
                    if (answer != DialogResult.Yes) return;
                }
                if (PortableBusy()) throw new InvalidOperationException("当前有正在进行的操作，更新已取消。");
                pending.Accept();
                exit = true;
                Close();
                if (!IsDisposed) exit = false;
            }
        }
        catch (Exception error) { if (!IsDisposed) JadeDialog.Show(error.Message, "FlyPin 更新"); }
        finally { checkingUpdate = false; }
    }

    void CheckForUpdates(SettingsWindow settings = null, UpdateInfo available = null, bool rollback = false)
    {
        if (checkingUpdate || capturing || customCaptureOpen || (busy && settings == null))
            return;
        if (PortableLaunch.Managed)
        {
            if (settings == null) CheckPortableUpdate(rollback);
            else if (JadeDialog.Show(settings, rollback ? "保存设置后检查旧版备份？" : "保存设置后检查便携更新？", "FlyPin 更新", MessageBoxButtons.YesNo) == DialogResult.Yes)
            {
                try { settings.Draft.Validate(); }
                catch (Exception error) { JadeDialog.Show(settings, error.Message); return; }
                settings.RollbackAfterSave = rollback;
                settings.CheckPortableAfterSave = true;
                settings.DialogResult = DialogResult.OK;
            }
            return;
        }
        updateTimer.Stop();
        checkingUpdate = true;
        try
        {
            using (var dialog = new UpdateWindow(UpdateClient.Shared, available, version =>
            {
                prefs.SkipUpdate(Portable.Data, version, false);
                if (settings != null && !settings.IsDisposed) settings.Draft.SkippedUpdateVersion = version;
            }, settings != null))
            {
                var result = settings != null ? dialog.ShowDialog(settings) : Visible ? dialog.ShowDialog(this) : dialog.ShowDialog();
                if (result != DialogResult.OK || IsDisposed || Disposing)
                    return;
                if (capturing || customCaptureOpen)
                    throw new InvalidOperationException("请先结束当前截图或录制，再安装更新。");
                if (settings != null)
                    settings.Draft.Validate();
                var stage = dialog.TakeDownload();
                if (settings != null)
                {
                    settings.PendingUpdate = stage;
                    settings.DialogResult = DialogResult.OK;
                }
                else
                    InstallUpdate(stage);
            }
        }
        catch (Exception ex) { JadeDialog.Show("暂时无法更新。\n" + ex.Message, "FlyPin 更新"); }
        finally { checkingUpdate = false; }
    }

    void InstallUpdate(StagedUpdate stage)
    {
        bool handedOff = false;
        Process helper = null;
        try
        {
            if (stage == null)
                return;
            if (capturing || customCaptureOpen || busy)
                throw new InvalidOperationException("请先结束正在进行的操作，再安装更新。");
            helper = UpdateInstaller.Start(stage);
            exit = true;
            Close();
            handedOff = IsDisposed;
        }
        catch (Exception ex) { JadeDialog.Show("无法安装更新。\n" + ex.Message, "FlyPin 更新"); }
        finally
        {
            if (!handedOff)
            {
                exit = false;
                if (helper != null && !helper.HasExited)
                    try { helper.Kill(); helper.WaitForExit(3000); }
                    catch (InvalidOperationException) { }
                    catch (System.ComponentModel.Win32Exception) { }
                if (stage != null) stage.Cleanup();
            }
            if (helper != null) helper.Dispose();
        }
    }
}
