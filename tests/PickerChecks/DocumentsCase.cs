using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task<string> CheckDocuments(string directory, CancellationToken stop)
    {
        string Image(string name, int size)
        {
            string path = Path.Combine(directory, name);
            using var bitmap = new SKBitmap(size, 42);
            bitmap.Erase(SKColors.SkyBlue);
            using var data = ChatImage.EncodePng(bitmap, size, 42);
            File.WriteAllBytes(path, data.ToArray());
            return path;
        }
        string current = Image("编辑原图.png", 94);
        string first = Image("课程 01.png", 55);
        string second = Image("屏幕 (2).PNG", 72);
        if (DesktopActivation.LocalArguments(["--capture", current]) != null ||
            DesktopActivation.LocalArguments([Path.ChangeExtension(first, ".txt")]) != null ||
            DesktopActivation.LocalArguments(Enumerable.Repeat(first, 21).ToArray()) != null)
            throw new IOException("Unexpected command accepted as document");
        var scope = "test-" + Guid.NewGuid().ToString("N");
        using var host = new DesktopActivation(scope);
        if (!host.IsOwner) throw new IOException("An isolated installation is required");
        var editor = new SaveWindow();
        editor.Show();
        editor.ListenForActivation(host);
        editor.LoadImage(current);
        editor.rotation = 1;
        var original = editor.source;
        try
        {
            // Use an independent sender on another thread because the single
            // instance mutex is re-entrant on the thread owning the editor.
            var paths = DesktopActivation.LocalArguments([first, second, first])!;
            if (paths.Length != 2) throw new IOException("Did not remove duplicate file");
            int result = await Task.Run(() =>
            {
                using var client = new DesktopActivation(scope);
                if (client.IsOwner) throw new IOException("Unexpected second owner");
                return client.ForwardDocuments(paths).GetAwaiter().GetResult();
            }, stop);
            if (result != 0) throw new IOException("File command failed");
            while (editor.openingDocuments || editor.documentWindows.Count < 2) await Task.Delay(15, stop);
            if (editor.source != original || editor.rotation != 1 || editor.CanRestart() ||
                !editor.documentWindows.Select(w => w.source?.Width ?? 0).Order().SequenceEqual(new[] { 55, 72 }) ||
                editor.documentWindows.Any(w => w.canReactivate || w.tray != null || w.CanRestart()))
                throw new IOException("File activation replaced edits, created a tray or allowed an update");
            foreach (var extra in editor.documentWindows.ToArray()) extra.Close();
            if (editor.HasOtherDocuments || !editor.CanRestart())
                throw new IOException("Busy flag not cleared on close");
            return "same-user pipe, two images, duplicate filtered, edits retained, restart held until closed";
        }
        finally
        {
            foreach (var extra in editor.documentWindows.ToArray()) extra.Close();
            editor.Close();
        }
    }
}
