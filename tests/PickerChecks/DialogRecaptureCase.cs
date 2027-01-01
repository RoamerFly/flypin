using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using SkiaSharp;

namespace FlyPin.Desktop;

// Run via DesktopCase with a fresh, private profile. The same callback as
// SettingsCapture is used instead of reading the desktop or writing a clipboard.
public partial class SaveWindow
{
    internal async Task<string> RunDesktopCase(string directory, CancellationToken stop)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime app ||
            !Path.GetFullPath(Portable.Data).Equals(Path.GetFullPath(Path.Combine(directory,"env","data")),
                StringComparison.OrdinalIgnoreCase))
            throw new IOException("A private desktop fixture is required");

        static void Require(bool value,string detail)
        {
            if (!value) throw new IOException(detail);
        }
        async Task Wait(Func<bool> condition)
        {
            while (!condition()) await Task.Delay(15,stop);
        }
        async Task<Window> Find(string title)
        {
            Window? View() => app.Windows.SingleOrDefault(w => w.Title == title && w.IsVisible);
            await Wait(() => View() != null);
            await Task.Delay(65,stop);
            return View() ?? throw new IOException("Dialog closed prematurely: "+title);
        }
        static void KeyPress(Control field, Key key)
        {
            field.RaiseEvent(new KeyEventArgs { Key=key, RoutedEvent=InputElement.KeyDownEvent });
        }
        static Button FindButton(Window window,string caption) =>
            window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == caption);
        static void Click(Window window,string caption) =>
            FindButton(window,caption).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        TaskCompletionSource<bool>? selection = null;
        var targets = new List<Window>();
        Task<bool> Copy(Window target, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            targets.Add(target);
            return selection?.Task ?? Task.FromResult(true);
        }
        async Task Exercise(Window expected,Control focus,string text)
        {
            focus.Focus();
            await Task.Delay(20,stop);
            int start = targets.Count;
            selection = new(TaskCreationOptions.RunContinuationsAsynchronously);
            KeyPress(focus,Key.F1);
            Require(targets.Count==start+1 && targets[^1]==expected,"Local F1 routed to the wrong target");
            InvokeShortcut(0);
            KeyPress(focus,Key.Escape);
            Require(targets.Count==start+1 && expected.IsVisible && !IsVisible,"Overlapping snapshot or modal escaped");
            var line = expected.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t =>
                t.IsEffectivelyVisible && t.Text?.Contains(text,StringComparison.Ordinal)==true);
            Require(line != null && line.Bounds.Width > 0 && line.Bounds.Height > 0,
                "Error text was not visible: "+text);
            // Render the actual error label to an offscreen surface. No desktop
            // frame or clipboard component is involved.
            using (var render = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(line!.Bounds.Width),
                (int)Math.Ceiling(line.Bounds.Height))))
            {
                render.Render(line);
                using var png = new MemoryStream();
                render.Save(png,new PngBitmapEncoderOptions());
                png.Position = 0;
                using var bitmap = SKBitmap.Decode(png);
                Require(bitmap != null && bitmap.Pixels.Distinct().Skip(1).Any(),"Error label rendered blank");
            }
            selection.SetResult(false);
            await Task.Delay(50,stop);
            Require(expected.IsVisible && expected.IsEnabled && focus.IsKeyboardFocusWithin,
                "Cancelled recapture did not restore modal focus");
            selection = new(TaskCreationOptions.RunContinuationsAsynchronously);
            InvokeShortcut(0);
            Require(targets.Count == start+2 && targets[^1] == expected,"Global F1 missed active modal");
            selection.SetException(new IOException("Simulated unavailable clipboard"));
            await Wait(()=>expected.Title?.Contains("按 F1 重试")==true);
            selection = null;
            InvokeShortcut(0);
            Require(targets.Count==start+3 && targets[^1]==expected && expected.Title!.Contains("已复制截图") &&
                focus.IsKeyboardFocusWithin && !IsVisible && !capturing,"Retry lost dialog, focus or hidden tray state");
        }

        var original = copyDialog;
        copyDialog = Copy;
        Hide();
        try
        {
            const string message = "截图测试失败，请检查输入后重试。";
            ShowDesktopError(message);
            var alert = await Find("截图");
            Require(alert.Owner != this && !capturing && CaptureDialog != null,"Tray error did not release capture");
            await Exercise(alert,FindButton(alert,"确定"),message);
            Click(alert,"确定");
            await Wait(() => CaptureDialog == null);
            Require(!IsVisible && !alert.IsVisible,"Error dismissal exposed workbench");

            using var pixels = new SKBitmap(64,32,SKColorType.Bgra8888,SKAlphaType.Premul);
            pixels.Erase(SKColors.Aquamarine);
            var export = ShowImageSave(pixels,null);
            var editor = (SaveWindow)await Find("保存图片");
            Require(editor == pinEditor && editor.classicImageSave && !IsVisible,"Unexpected save owner");
            editor.copyDialog = Copy;
            editor.Format.SelectedIndex = 0;
            editor.Flip(true);
            editor.Stem.Text = "二次截图";
            string occupied = Path.Combine(directory,"仅文件");
            await File.WriteAllTextAsync(occupied,"unchanged",stop);
            editor.Folder.Text = occupied;
            await Wait(() => editor.Save.IsEnabled && editor.encoded != null);
            var draft = editor.encoded;
            var saving = editor.SaveImageAsync();
            var create = await Find("创建保存目录");
            await Exercise(create,FindButton(create,"取消"),occupied);
            Click(create,"创建目录");
            await saving.WaitAsync(stop);
            string problem = editor.Message.Text ?? "";
            Require(problem.Contains("仅文件") && editor.Save.IsEnabled && !editor.savingImage,
                "Invalid destination did not retain a retryable error: "+problem);
            await Exercise(editor,editor.Folder,problem);
            Require(editor.Message.Text==problem && editor.encoded==draft && editor.flipX && editor.Stem.Text=="二次截图"
                && editor.Folder.Text==occupied && await File.ReadAllTextAsync(occupied,stop)=="unchanged",
                "Recapture changed the save draft or occupied path");

            editor.Folder.Text = directory;
            var existing = Path.Combine(directory,"二次截图.png");
            await File.WriteAllTextAsync(existing,"preserve",stop);
            saving = editor.SaveImageAsync();
            var conflict = await Find("保存图片 · 同名文件");
            await Exercise(conflict,FindButton(conflict,"取消"),"二次截图.png");
            Click(conflict,"取消");
            await saving.WaitAsync(stop);
            Require(await File.ReadAllTextAsync(existing,stop)=="preserve" && !editor.savingImage &&
                editor.encoded==draft && editor.flipX && editor.IsVisible && !IsVisible,"Conflict changed draft or original");
            InvokeShortcut(0);
            Require(targets[^1]==editor && targets.Count==13,"Conflict handler remained active");
            editor.Stem.Text = "重新保存";
            await editor.SaveImageAsync().WaitAsync(stop);
            await export.WaitAsync(stop);
            using var saved = SKBitmap.Decode(Path.Combine(directory,"重新保存.png"));
            Require(saved is { Width:64, Height:32 } && !IsVisible && CaptureDialog==null && pinEditor==null &&
                !capturing && pendingSelection==null && !app.Windows.Any(w=>w.IsVisible),
                "Corrected save or cleanup failed");
            return "F01-35 F10-23 tray error + folder creation + real failed save + conflict, local and global F1, cancellation, copy retry, rendered error, focus, draft and final save";
        }
        finally
        {
            selection?.TrySetResult(false);
            copyDialog = original;
        }
    }
}
