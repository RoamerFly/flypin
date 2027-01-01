using Avalonia.Controls;
using Avalonia.Threading;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // Finder and command-line associations share the same document queue.
    // Only the original owner registers hotkeys and restores the pin session.
    private readonly Queue<(string[] Paths, bool Pin)> pendingDocuments = new();
    private readonly HashSet<SaveWindow> documentWindows = [];
    private bool openingDocuments, closeWithDocuments;
    private SaveWindow? documentHost;

    private bool HasOtherDocuments => documentHost != null || documentWindows.Count != 0 || openingDocuments;

    private bool KeepDocumentHost(WindowClosingEventArgs e)
    {
        if (e.CloseReason != WindowCloseReason.WindowClosing || documentWindows.Count == 0) return false;
        e.Cancel = true;
        closeWithDocuments = true;
        Hide();
        var editor = documentWindows.Last();
        editor.Activate();
        editor.Report("其他图片仍在编辑。关闭最后一个编辑窗口后退出 FlyPin。");
        return true;
    }

    private SaveWindow NewDocumentWindow()
    {
        var editor = new SaveWindow { documentHost = this };
        if (workbench) editor.ConfigureWorkbench();
        documentWindows.Add(editor);
        editor.Closed += (_, _) =>
        {
            documentWindows.Remove(editor);
            if (!closed && closeWithDocuments && documentWindows.Count == 0 && !openingDocuments)
                Dispatcher.UIThread.Post(CloseDocumentHost);
        };
        try { editor.Show(); }
        catch { documentWindows.Remove(editor); throw; }
        return editor;
    }

    private void CloseDocumentHost()
    {
        if (closed || !closeWithDocuments || openingDocuments || documentWindows.Count != 0) return;
        closeWithDocuments = false;
        if (!IsVisible) Close();
    }

    internal void RejectDocuments()
    {
        if (closed) return;
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Report("请选择支持的本地图片、截图记录或视频。每批最多 20 个文件，路径过长时请分批处理。");
    }

    internal async void OpenDocuments(string[] files, bool forcePin = false)
    {
        if (closed || files.Length == 0) return;
        var batch = files.Distinct(FolderComparer).ToArray();
        if (!batch.All(DesktopActivation.LocalDocument) || (forcePin && !batch.All(DesktopActivation.IsImage)) ||
            batch.Length + pendingDocuments.Sum(item => item.Paths.Length) + documentWindows.Count > DesktopActivation.MaxDocuments)
        {
            RejectDocuments();
            return;
        }
        bool pin = forcePin;
        if (!pin && batch.Any(DesktopActivation.IsImage))
        {
            try { pin = OpenAsPins.Read(Portable.Data); }
            catch (Exception error)
            {
                // A damaged preference must not make the file manager unusable.
                Report("无法读取贴图设置，本次使用编辑器打开。" + error.Message);
            }
        }
        if (pin)
        {
            var images = batch.Where(DesktopActivation.IsImage).ToArray();
            if (images.Length > 0) pendingDocuments.Enqueue((images, true));
        }
        foreach (var path in batch)
            if (!pin || !DesktopActivation.IsImage(path)) pendingDocuments.Enqueue(([path], false));
        if (openingDocuments) return;
        openingDocuments = true;
        try
        {
            while (!closed && pendingDocuments.TryDequeue(out var request))
            {
                if (request.Pin)
                {
                    bool desktopPin = (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()) && workbench;
                    try
                    {
                        if (pastingPins || PinInputBusy) throw new IOException("请完成当前操作后再贴图。");
                        pastingPins = true;
                        try { await PinBatch(request.Paths, request.Paths.Length, handoff: desktopPin); }
                        finally { pastingPins = false; }
                    }
                    catch (Exception error)
                    {
                        if (closed) return;
                        if (desktopPin)
                        {
                            await ShowDesktopNotice(error.Message, "FlyPin 图片贴图");
                            continue;
                        }
                        if (!IsVisible) Show();
                        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                        Activate();
                        Report("打开图片贴图失败。" + error.Message);
                    }
                    continue;
                }
                var path = request.Paths[0];
                var editor = this;
                try
                {
                    string extension = Path.GetExtension(path).ToLowerInvariant();
                    bool useMain = (source == null || extension is ".flypin" or ".mp4" or ".webm") &&
                        !loadingImage && !openingReview && !editingVideo &&
                        !capturing && !savingImage && IsEnabled && !OwnedWindows.Any(w => w.IsVisible);
                    if (!useMain) editor = NewDocumentWindow();
                    if (editor == this) closeWithDocuments = false;
                    if (!editor.IsVisible) editor.Show();
                    if (editor.WindowState == WindowState.Minimized) editor.WindowState = WindowState.Normal;
                    editor.Activate();
                    if (!File.Exists(path)) throw new IOException("没有找到所选文件，可能已被移动。");
                    if (extension is ".mp4" or ".webm")
                        await editor.EditVideoAsync(path);
                    else await editor.OpenImageAsync(path);
                }
                catch (Exception error)
                {
                    if (!editor.closed) editor.Report($"无法打开 {Path.GetFileName(path)}。{error.Message}");
                }
            }
        }
        finally
        {
            openingDocuments = false;
            CloseDocumentHost();
        }
    }
}
