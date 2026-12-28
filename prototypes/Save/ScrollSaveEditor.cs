using Avalonia.Controls;
using Avalonia.Threading;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task<bool> EditScrollCopy(Window owner, SKBitmap pixels, bool horizontal,
        CancellationToken cancel, ArchiveTicket? archive)
    {
        if (cancel.IsCancellationRequested || closed || !owner.IsVisible) return false;
        if (pinEditor != null) { pinEditor.Activate(); return false; }
        if (preparingPin || savingImage) throw new IOException("请先完成当前保存操作。");

        preparingPin = true;
        SKBitmap? copy = null;
        SaveWindow? child = null;
        try
        {
            // The caller keeps the immutable stitch alive until this task returns.
            // Do not let a cancellation race the native copy or allow edits to share it.
            copy = await Task.Run(() => pixels.Copy(), cancel)
                ?? throw new IOException("无法复制长截图，请释放一些内存后重试。");
            if (cancel.IsCancellationRequested || closed || !owner.IsVisible) return false;

            var editor = new SaveWindow
            {
                pinExport = true, Topmost = owner.Topmost,
                Title = "FlyPin · 长截图另存为", WindowStartupLocation = WindowStartupLocation.CenterScreen
            };
            pinEditor = child = editor;
            editor.EditorHeading.Text = "长截图另存为";
            editor.SourceActions.IsVisible = editor.DesktopActions.IsVisible = false;
            editor.CopyCommand.IsVisible = editor.WindowSharing.IsVisible = false;
            editor.GlobalF1.IsVisible = editor.PauseFullscreen.IsVisible = false;
            editor.CancelExport.IsVisible = true;
            editor.Save.ContextMenu = null;
            ToolTip.SetTip(editor.Save, "Ctrl+S 保存，Esc 取消");
            editor.SetSource(copy, horizontal);
            copy = null; // Owned by editor, including after crop or rotation.
            editor.ConfigureImageSave();
            editor.Title = "FlyPin · 长截图另存为";
            editor.currentArchive = archive;

            void CancelEditor()
            {
                if (editor.closed || !cancel.IsCancellationRequested) return;
                editor.folderPicker?.Cancel();
                foreach (var dialog in editor.OwnedWindows.ToArray()) dialog.Close();
                // An explicit save already writing to disk must finish atomically.
                if (!editor.savingImage && !editor.closed) editor.Close();
            }
            editor.Deactivated += (_, _) =>
            {
                // A conflict dialog may open after cancellation during a folder check.
                if (cancel.IsCancellationRequested) Dispatcher.UIThread.Post(CancelEditor);
            };
            editor.Save.PropertyChanged += (_, change) =>
            {
                // SaveImageAsync resets the caption on both success and failure.
                if (cancel.IsCancellationRequested && change.Property == ContentControl.ContentProperty)
                    Dispatcher.UIThread.Post(CancelEditor);
            };
            using var registration = cancel.Register(() => Dispatcher.UIThread.Post(CancelEditor));
            if (cancel.IsCancellationRequested || !owner.IsVisible) return false;
            await ShowSaveDialog(editor, owner, cancel);
            if (!closed)
            {
                // Favorites can be changed independently of saving. Only adopt a
                // destination and format if the actual export was committed.
                history = editor.history;
                if (editor.exportedPath is string path)
                {
                    placeVersion++;
                    ClearMissingPlace();
                    Folder.Text = Path.GetDirectoryName(path);
                    int index = Array.IndexOf(Extensions, NormalizeExtension(Path.GetExtension(path)));
                    if (index >= 0) Format.SelectedIndex = index;
                    ForgetRelink();
                    Report("已保存   " + Path.GetFileName(path));
                }
                RefreshPlaces();
            }
            return editor.exportedPath != null;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return false; }
        finally
        {
            if (!ReferenceEquals(copy, child?.source)) copy?.Dispose();
            if (ReferenceEquals(pinEditor, child)) pinEditor = null;
            preparingPin = false;
            if (child is { closed: false }) child.Close();
        }
    }
}
