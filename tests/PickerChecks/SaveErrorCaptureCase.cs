using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task<string> CheckSaveErrorCapture(string directory, CancellationToken stop)
    {
        var requests = new List<Window>();
        Task<bool> Copy(Window target, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            requests.Add(target);
            return Task.FromResult(requests.Count != 1); // Cancel the first attempt.
        }
        async Task Fail(SaveWindow editor)
        {
            var sample = new SKBitmap(64, 32);
            sample.Erase(SKColors.OrangeRed);
            editor.Format.SelectedIndex = 0;
            editor.SetSource(sample);
            editor.Flip(true);
            editor.Folder.Text = directory;
            editor.Stem.Text = "草稿/无效";
            await editor.SaveImageAsync().WaitAsync(stop);
            if (editor.Message.Text?.Contains("文件名无效") != true || !editor.Save.IsEnabled)
                throw new IOException("Expected an inline filename error");
        }
        static void F1(SaveWindow window)
        {
            // Never let a missing window-level handler fall through to normal desktop capture.
            void Block(object? sender, KeyEventArgs e) => e.Handled = true;
            window.Stem.AddHandler(InputElement.KeyDownEvent, Block, RoutingStrategies.Tunnel);
            try { window.Stem.RaiseEvent(new KeyEventArgs { Key = Key.F1, RoutedEvent = InputElement.KeyDownEvent }); }
            finally { window.Stem.RemoveHandler(InputElement.KeyDownEvent, Block); }
        }
        var original = copyDialog;
        copyDialog = Copy;
        var modal = new SaveWindow { pinExport = true, copyDialog = Copy };
        try
        {
            await Fail(this);
            var output = encoded;
            var problem = Message.Text;
            F1(this);
            F1(this);
            if (requests.Count != 2 || requests.Any(w => w != this) || TryCopySaveFailure() ||
                capturing || pendingSelection != null || !IsVisible || Message.Text != problem ||
                encoded != output || !flipX || Stem.Text != "草稿/无效")
                throw new IOException("Save error capture lost the draft or did not release F1");

            pinEditor = modal;
            var shown = ShowSaveDialog(modal, this);
            await Fail(modal);
            var draft = modal.encoded;
            F1(modal);
            var settings = new Window { Title = "测试设置", Width = 300, Height = 180 };
            var nested = modal.ShowSettingsDialog(settings, modal);
            InvokeShortcut(0);
            settings.Close(false);
            await nested.WaitAsync(stop);
            InvokeShortcut(0);
            if (requests.Count != 5 || requests[2] != modal || requests[3] != settings || requests[4] != modal ||
                !modal.IsVisible || modal.Message.Text != problem || modal.encoded != draft ||
                modal.Stem.Text != "草稿/无效" || !modal.flipX || !modal.Save.IsEnabled)
                throw new IOException("Nested save dialog shortcut reached the wrong window or changed the draft");
            modal.Close();
            await shown.WaitAsync(stop);
            if (CaptureDialog != null) throw new IOException("Stale modal capture callback");
            return "F1 cancelled and retried on save failure, nested settings and modal routing, drafts preserved";
        }
        finally
        {
            if (!modal.closed) modal.Close();
            pinEditor = null;
            copyDialog = original;
        }
    }
}
