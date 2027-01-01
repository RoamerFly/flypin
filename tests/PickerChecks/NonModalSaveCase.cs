using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task<string> RunDesktopCase(string directory, CancellationToken stop)
    {
        var targets = new List<Window>();
        Task<bool> Copy(Window window, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            targets.Add(window);
            return Task.FromResult(true);
        }

        async Task Check(SaveWindow editor)
        {
            var image = new SKBitmap(48, 24);
            image.Erase(SKColors.SeaGreen);
            editor.Format.SelectedIndex = 0;
            editor.SetSource(image);
            editor.Folder.Text = directory;
            editor.Stem.Text = "草稿/错误";
            // Recovered text skips the OCR engine, network and clipboard entirely.
            var ocr = new OcrWindow(SKImage.FromBitmap(image), 0, recovered: "留在后台")
                { ShowActivated = false };
            ocr.Show(editor);
            try
            {
                await editor.SaveImageAsync().WaitAsync(stop);
                var draft = editor.encoded;
                var error = editor.Message.Text;
                if (error?.Contains("文件名无效") != true || draft == null || ocr.IsActive ||
                    ocr.IsDialog || !editor.OwnedWindows.Contains(ocr))
                    throw new IOException("Expected save failure with an inactive modeless OCR window");

                // Block any unhandled key before it can reach ordinary desktop capture.
                void StopFallback(object? sender, KeyEventArgs e) => e.Handled = true;
                int before = targets.Count;
                editor.Stem.AddHandler(InputElement.KeyDownEvent, StopFallback, RoutingStrategies.Tunnel);
                try { editor.Stem.RaiseEvent(new KeyEventArgs { Key = Key.F1, RoutedEvent = InputElement.KeyDownEvent }); }
                finally { editor.Stem.RemoveHandler(InputElement.KeyDownEvent, StopFallback); }
                if (targets.Count != before + 1 || targets[^1] != editor || !editor.IsVisible ||
                    !ocr.IsVisible || ocr.Result != "留在后台" || editor.encoded != draft || editor.Message.Text != error)
                    throw new IOException("Background OCR blocked F1 or changed the save error or draft");

                if (editor.pinExport)
                {
                    // A modal over that same OCR window must still block the underlying save callback.
                    var nested = new Window { Title = "前台对话框", Width = 240, Height = 120 };
                    var done = nested.ShowDialog<bool>(ocr);
                    try { (CaptureDialog ?? throw new IOException("Missing save callback"))(); }
                    finally { nested.Close(false); }
                    await done.WaitAsync(stop);
                    if (targets.Count != before + 1) throw new IOException("Captured behind a nested modal");
                }
            }
            finally { ocr.Close(); }
        }

        var original = copyDialog;
        copyDialog = Copy;
        try
        {
            await Check(this);
            var modal = new SaveWindow { pinExport = true, copyDialog = Copy };
            pinEditor = modal;
            var shown = ShowSaveDialog(modal, this);
            try { await Check(modal); }
            finally { if (!modal.closed) modal.Close(); }
            await shown.WaitAsync(stop);
            return "F1 on failed inline and modal saves with background OCR, deeper modal protected";
        }
        finally
        {
            pinEditor = null;
            copyDialog = original;
        }
    }
}
