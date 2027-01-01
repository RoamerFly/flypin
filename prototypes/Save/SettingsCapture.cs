using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // Settings may open over a failed save. Keep the parent's callback intact
    // so closing the nested window restores the pending save operation.
    private readonly List<(Window Dialog, Action Snapshot)> settingsCaptures = [];
    private Func<Window, CancellationToken, Task<bool>> copyDialog = CopyDialogRegion;

    private Task<bool> ShowSaveDialog(SaveWindow dialog, Window owner, CancellationToken cancel = default) =>
        WithDialogCapture(dialog, () => !dialog.savingImage, cancel, () =>
            (OperatingSystem.IsWindows() || OperatingSystem.IsLinux() && DesktopCapture.UsesPortal) &&
            !owner.IsVisible && dialog.classicImageSave
                ? ShowTraySave(dialog)
                : ShowResultDialog<bool>(dialog, owner));

    // A tray capture has no visible parent. Windows can enlarge Avalonia's
    // 1 DIP modal owner to a second 32 x 39 client. On Wayland that owner
    // can take focus from the newly mapped save page. The save page already
    // reports its result via exportedPath, so wait for its actual close.
    private static async Task<bool> ShowTraySave(SaveWindow dialog)
    {
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Closed(object? sender, EventArgs args) => done.TrySetResult(dialog.exportedPath != null);
        dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        dialog.Closed += Closed;
        try
        {
            dialog.Show();
            return await done.Task;
        }
        finally { dialog.Closed -= Closed; }
    }

    // The main editor reports failed saves inline. Do not hide or replace the
    // draft when the user wants a copy of the still-visible error.
    private sealed record SaveFailure(string Detail, string? Title, bool Copied = false);
    private SaveFailure? failedSave;

    // A visible modeless OCR window may be behind the editor. A modal still
    // owns its parent even when neither has focus, including deeper dialogs.
    private static bool HasCaptureChild(Window owner, bool includeModal = true) =>
        owner.OwnedWindows.Any(child => child.IsVisible && (child.IsActive ||
            (includeModal && child.IsDialog) || HasCaptureChild(child, includeModal)));

    private void ReportSaveFailure(string detail)
    {
        Report(detail);
        if (pinExport) return; // Its modal owner already handles F1.
        failedSave = new(detail, Title);
        Title += " · 按 F1 框选并复制错误信息";
    }

    private bool TryCopySaveFailure()
    {
        if (failedSave is not { Copied: false } error || Message.Text != error.Detail ||
            closed || !IsVisible || !IsEnabled || capturing || savingImage || quickBusy ||
            CaptureDialog != null || HasCaptureChild(this)) return false;
        CopyError();
        return true;

        async void CopyError()
        {
            var focus = FocusManager?.GetFocusedElement();
            using var selection = new CancellationTokenSource();
            pendingSelection = selection;
            capturing = true;
            try
            {
                if (await copyDialog(this, selection.Token) && !closed && failedSave == error)
                {
                    failedSave = error with { Copied = true };
                    Title = error.Title + " · 已复制错误截图";
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception)
            {
                if (!closed && failedSave == error) Title = error.Title + " · 截图失败，按 F1 重试";
            }
            finally
            {
                pendingSelection = null;
                capturing = false;
                if (exitAfterSelection && !closed) Close();
                else if (!closed && IsVisible && IsEnabled && !HasCaptureChild(this)) { Activate(); focus?.Focus(); }
            }
        }
    }

    // A shortcut input is an editor, not a target for the shortcut being assigned.
    private bool EditingShortcut => settingsCaptures.LastOrDefault().Dialog is ClassicPreferences settings &&
        settings.FocusManager?.GetFocusedElement() is TextBox input && input.Classes.Contains("shortcut");

    // Only the primary document owns global shortcuts. A foreground secondary
    // document may own the modal, including a settings window above a save dialog.
    private bool HasActiveDialog => settingsCaptures.Any(item => item.Dialog.IsActive) ||
        HasCaptureChild(this, includeModal: false) || pinEditor?.HasActiveDialog == true;

    private bool TryForegroundSnapshot()
    {
        foreach (var editor in documentWindows)
        {
            if (editor.CaptureDialog is { } snapshot && editor.HasActiveDialog)
            {
                snapshot();
                return true;
            }
            if (editor.IsActive && editor.TryCopySaveFailure()) return true;
        }
        return IsActive && TryCopySaveFailure();
    }

    internal Task<bool> ShowSettingsDialog(Window dialog, Window owner) =>
        ShowCapturableDialog<bool>(dialog, owner);

    internal Task<T> ShowCapturableDialog<T>(Window dialog, Window owner,
        Func<bool>? canCapture = null, CancellationToken cancel = default) =>
        WithDialogCapture(dialog, canCapture, cancel, () => ShowResultDialog<T>(dialog, owner));

    internal bool WaylandTrayDialog => OperatingSystem.IsLinux() && workbench && !IsVisible && HasWaylandWindow;

    // With no visible owner, Mutter can map the 1x1 anchor *after* the
    // dialog and give it the keyboard. These two tray commands supply their
    // own result, so neither needs a second toplevel on native Wayland.
    internal Task<T> ShowWaylandTrayDialog<T>(Window dialog, Func<T> result,
        Func<bool>? canCapture = null, CancellationToken cancel = default) =>
        WithDialogCapture(dialog, canCapture, cancel, async () =>
        {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            dialog.Closed += (_,_) => done.TrySetResult();
            // Let a combo box dismiss its own popup first. If Escape is
            // for the dialog, consume both edges before returning to GTK.
            bool escape = false;
            dialog.KeyDown += (_,e) =>
            {
                if (e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None) return;
                e.Handled = escape = true;
            };
            dialog.Deactivated += (_,_) => escape = false;
            dialog.AddHandler(InputElement.KeyUpEvent, (_,e) =>
            {
                if (!escape || e.Key != Key.Escape) return;
                escape = false;
                e.Handled = true;
                if (dialog.IsVisible && dialog.IsActive) dialog.Close();
            }, RoutingStrategies.Tunnel, true);
            dialog.Show();
            await done.Task;
            return result();
        });

    private async Task<T> WithDialogCapture<T>(Window dialog, Func<bool>? canCapture,
        CancellationToken cancel, Func<Task<T>> show)
    {
        string title = dialog.Title ?? "FlyPin";
        bool selecting = false;
        async void Snapshot()
        {
            if (selecting || closed || EditingShortcut || cancel.IsCancellationRequested || canCapture?.Invoke() == false ||
                !dialog.IsVisible || !dialog.IsEnabled ||
                HasCaptureChild(dialog)) return;
            selecting = true;
            var focus = dialog.FocusManager?.GetFocusedElement();
            try
            {
                if (await copyDialog(dialog, cancel)) dialog.Title = title + " · 已复制截图";
            }
            catch (OperationCanceledException) { }
            catch (Exception) { dialog.Title = title + " · 截图失败，按 F1 重试"; }
            finally
            {
                selecting = false;
                if (dialog.IsVisible && cancel.IsCancellationRequested) dialog.Close();
                else if (dialog.IsVisible && !closed && dialog.IsEnabled && !HasCaptureChild(dialog))
                {
                    dialog.Activate();
                    focus?.Focus();
                }
            }
        }

        dialog.AddHandler(InputElement.KeyDownEvent, (_, e) => {
            if (selecting) e.Handled = true;
            else if (e.Key == Key.F1) { e.Handled = true; if (!EditingShortcut) Snapshot(); }
        }, RoutingStrategies.Tunnel);
        dialog.AddHandler(InputElement.PointerPressedEvent, (_, e) => {
            if (selecting) e.Handled = true;
        }, RoutingStrategies.Tunnel);
        dialog.Closing += (_, e) => { if (selecting) e.Cancel = true; };
        settingsCaptures.Add((dialog, Snapshot));
        try { return await show(); }
        finally { settingsCaptures.RemoveAll(item => item.Dialog == dialog); }
    }

    private static async Task<T> ShowResultDialog<T>(Window dialog, Window owner)
    {
        if (owner.IsVisible) return await dialog.ShowDialog<T>(owner);
        // Avalonia requires a mapped owner for a result-bearing modal. Never expose
        // a document or its draft solely to supply that handle.
        var anchor = new Window
        {
            ShowInTaskbar = false, ShowActivated = false, Opacity = 0,
            Width = 1, Height = 1, CanResize = false, WindowDecorations = WindowDecorations.None,
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        // A forwarded command can replace the duplicate-instance notice
        // with another dialog while the workbench stays hidden. Closing
        // the temporary owner can leave Windows with no foreground window.
        var sourceFocus = WindowsSelectionFocus.Remember();
        sourceFocus?.BeforeShow(dialog);
        try
        {
            anchor.Show();
            return await dialog.ShowDialog<T>(anchor);
        }
        finally
        {
            anchor.Close();
            sourceFocus?.Restore();
        }
    }
}
