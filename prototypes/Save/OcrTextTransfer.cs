using Avalonia.Controls;
using Avalonia.Input.Platform;
using System.Runtime.InteropServices;

namespace FlyPin.Desktop;

// A successful write is not proof that the user can paste the same text.
// Once accepted, retry only reads so another application's copy is never overwritten.
internal sealed class OcrTextTransfer(Func<string, Task> write, Func<Task<string?>> read)
{
    internal static OcrTextTransfer For(Window owner) => new(
        value => (owner.Clipboard ?? throw new IOException("剪贴板不可用。")).SetTextAsync(value),
        () => (owner.Clipboard ?? throw new IOException("剪贴板不可用。")).TryGetTextAsync());

    internal async Task Copy(string text, CancellationToken cancel)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new IOException("没有可复制的文字。");
        bool written = false;
        for (int attempt = 0; attempt < 20; attempt++)
        {
            cancel.ThrowIfCancellationRequested();
            string? result;
            try
            {
                if (!written)
                {
                    await write(text);
                    written = true;
                    await Task.Delay(80, cancel);
                }
                cancel.ThrowIfCancellationRequested();
                result = await read();
                cancel.ThrowIfCancellationRequested();
            }
            catch (Exception ex) when (ex is COMException or IOException or InvalidOperationException)
            {
                if (attempt == 19) throw new IOException("剪贴板正忙，可点复制重试。", ex);
                await Task.Delay(80, cancel);
                continue;
            }
            if (result?.ReplaceLineEndings() != text.ReplaceLineEndings())
                throw new IOException("剪贴板内容已变化，可点复制重试。");
            return;
        }
    }
}
