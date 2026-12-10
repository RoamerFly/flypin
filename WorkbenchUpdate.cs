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
        updateTimer.Tick += (s, e) =>
        {
            if (busy || capturing || customCaptureOpen || checkingUpdate)
                return;
            updateTimer.Stop();
            if (prefs.CheckUpdatesOnStartup)
                StartupUpdateCheck();
        };
        updateTimer.Start();
        try { UpdateInstaller.CleanCompletedStages(); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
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

    void CheckForUpdates(SettingsWindow settings = null, UpdateInfo available = null)
    {
        if (checkingUpdate || capturing || customCaptureOpen || (busy && settings == null))
            return;
        updateTimer.Stop();
        checkingUpdate = true;
        try
        {
            using (var dialog = new UpdateWindow(UpdateClient.Shared, available, version =>
            {
                var changed = prefs.Copy();
                changed.SkippedUpdateVersion = version;
                changed.Write(Preferences.FilePath);
                prefs.SkippedUpdateVersion = version;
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
