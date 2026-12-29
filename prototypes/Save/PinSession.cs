using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;

namespace FlyPin.Desktop;

internal sealed partial class PinWindow
{
    private static string AutoStore => Path.Combine(Portable.Data, "auto-pins");
    private string CurrentStore => automatic ? AutoStore : Store;
    private bool automatic, sessionEnabled, ephemeral, closingApproved, askingClose, waitingForLive;
    private readonly MenuItem temporary = new() { Header = "仅本次运行", IsVisible = false };
    internal SaveWindow? SessionOwner { get; set; }
    internal bool IsTemporary => ephemeral;
    internal bool HasStoredCopy => persisted;

    internal void SavePendingLayout()
    {
        if (!persisted || exiting || !debounce.IsEnabled) return;
        debounce.Stop();
        SaveLayout();
    }

    internal void CancelReopen()
    {
        // Only a newly created automatic copy belongs to this failed restore.
        if (automatic && persisted && !Forget())
            report("恢复未完成，最近关闭记录仍在。请检查自动副本目录是否可写。");
        ExitSession(false);
    }

    private static void CheckPinFolder(string folder)
    {
        var dir = new DirectoryInfo(folder);
        if (dir.LinkTarget != null || (dir.Exists && (dir.Attributes & FileAttributes.ReparsePoint) != 0))
            throw new IOException("贴图记录目录不能是链接。");
    }

    private static readonly string[] Parts = [".json", ".text", ".png", ".gif", ".files", ".ink"];

    private static void RemoveRecord(string folder, Guid key)
    {
        CheckPinFolder(folder);
        if (!Directory.Exists(folder)) return;
        foreach (string extension in Parts)
            File.Delete(Path.Combine(folder, key.ToString("N") + extension));
    }

    internal static void ClearAutomaticCopies()
    {
        CheckPinFolder(AutoStore);
        if (!Directory.Exists(AutoStore)) return;
        // Ignore unrelated files, subdirectories and temporary files from another writer.
        foreach (var key in Directory.EnumerateFiles(AutoStore).Where(path => Parts.Contains(Path.GetExtension(path)))
            .Select(path => Path.GetFileNameWithoutExtension(path))
            .Where(name => Guid.TryParseExact(name, "N", out _)).Distinct().ToArray())
            RemoveRecord(AutoStore, Guid.ParseExact(key, "N"));
    }

    internal void ConfigureSession(bool enabled)
    {
        sessionEnabled = enabled;
        if (!enabled && automatic) Forget();
        if (enabled && !persisted && !ephemeral && !waitingForLive && !IsLive && !exiting)
            Persist(true);
        UpdateMenu();
    }

    internal void MakeTemporary()
    {
        if (persisted && !Forget()) return;
        ephemeral = true;
        UpdateMenu();
    }

    private void UpdateMenu()
    {
        keep.Header = IsLive ? "定格并在重启后保留" : automatic ? "始终保留这张贴图" :
            persisted ? "不再保留" : "重启后保留";
        temporary.IsVisible = sessionEnabled && persisted && !ephemeral && !IsLive;
    }

    private bool DiscardPermanently()
    {
        if (exiting || locked || !IsVisible) return false;
        if (persisted && !Forget()) return false;
        RememberClosed = null;
        CloseApproved();
        return true;
    }

    internal void CloseApproved()
    {
        closingApproved = true;
        Close();
    }

    private void ConfirmClosing(object? sender, WindowClosingEventArgs args)
    {
        if (exiting || closingApproved || SessionOwner is not { AskOnClose: true } editor ||
            args.CloseReason != WindowCloseReason.WindowClosing) return;
        args.Cancel = true;
        if (askingClose || confirmingDiscard) return;
        askingClose = true;
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                if (exiting || !IsVisible || !IsEnabled || SessionOwner != editor) return;
                var cancel = new Button { Content = "取消", IsDefault = true, IsCancel = true };
                var confirm = new Button { Content = "关闭贴图" };
                var dialog = new Window { Title = "关闭贴图", Width = 335, SizeToContent = SizeToContent.Height,
                    Topmost = Topmost, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                    Content = new StackPanel { Margin = new(20), Spacing = 16, Children = {
                        new TextBlock { Text = IsLive ? "关闭贴图并停止共享？" : "关闭这张贴图？" },
                        new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                            Spacing = 10, Children = { cancel, confirm } }
                    } } };
                cancel.Click += (_,_) => dialog.Close(false);
                confirm.Click += (_,_) => dialog.Close(true);
                dialog.Opened += (_,_) => cancel.Focus();
                if (await editor.ShowSettingsDialog(dialog, this) && !exiting && IsVisible && SessionOwner == editor)
                    CloseApproved();
            }
            catch (Exception error) { report("无法关闭贴图。" + error.Message); }
            finally { askingClose = false; }
        });
    }
}

public partial class SaveWindow
{
    // Detached editors used by the save dialog must never start a second session.
    private PinSessionSettings pinSession = new(false, false);
    internal bool AskOnClose => pinSession.ConfirmPinClose;
    private bool closedQueueProtected, pinSessionStarted, batchingCloses;
    private readonly HashSet<PinWindow.ReopenData> sessionOnly = [];

    internal void EnablePinSession()
    {
        if (pinSessionStarted) return;
        pinSessionStarted = true;
        try { pinSession = PinSessionSettings.Load(Portable.Data); }
        catch (Exception error) { Report("贴图自动恢复已暂停。" + error.Message); }
        if (pinSession.RestoreSession)
        {
            try { closedPins.AddRange(ClosedPinStore.Load(Portable.Data)); }
            catch (Exception error)
            {
                closedQueueProtected = true;
                Report("最近关闭记录读取失败，本次运行保留原文件。" + error.Message);
            }
        }
        RestorePins();
        // The short per-pin debounce handles a normal drag. Continuous
        // movement must not postpone the session checkpoint indefinitely.
        var checkpoint = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        checkpoint.Tick += (_,_) => { foreach (var pin in pins) pin.SavePendingLayout(); };
        Closed += (_,_) => checkpoint.Stop();
        checkpoint.Start();
    }

    private void ApplyPinSessionSettings(PinSessionSettings value)
    {
        bool changed = pinSession.RestoreSession != value.RestoreSession;
        pinSession = value;
        foreach (var pin in pins) pin.ApplyPreferences(value);
        if (!changed) return;
        foreach (var pin in pins.ToArray()) pin.ConfigureSession(value.RestoreSession);
        if (!value.RestoreSession)
        {
            // A later opt-in only covers future closures, not in-memory private pins.
            sessionOnly.UnionWith(closedPins);
            try { PinWindow.ClearAutomaticCopies(); }
            catch (Exception ex) { Report("无法移除部分贴图自动副本。" + ex.Message); }
            try { ClosedPinStore.Clear(Portable.Data); closedQueueProtected = false; }
            catch (Exception ex) { Report("无法移除最近关闭记录。" + ex.Message); }
        }
        refreshGroups?.Invoke();
    }

    private void CommitClosedPins(List<PinWindow.ReopenData> next, HashSet<PinWindow.ReopenData> temporary)
    {
        temporary.IntersectWith(next);
        if (pinSession.RestoreSession)
        {
            var stored = next.Where(pin => !temporary.Contains(pin)).ToArray();
            if (!stored.SequenceEqual(closedPins.Where(pin => !sessionOnly.Contains(pin))))
            {
                if (closedQueueProtected) throw new IOException("最近关闭记录无法读取，原文件已保留。");
                ClosedPinStore.Save(Portable.Data, stored);
            }
        }
        closedPins.Clear();
        closedPins.AddRange(next);
        QueuePinList();
        sessionOnly.Clear();
        sessionOnly.UnionWith(temporary);
    }
}
