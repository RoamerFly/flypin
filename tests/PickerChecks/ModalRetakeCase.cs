using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    internal void DragRetake(PixelRect crop)
    {
        var root = this.GetPresentationSource()?.RootVisual ?? throw new IOException("No picker root");
        var area = ContentRect();
        Point At(int x, int y) => this.TranslatePoint(new Point(area.X+x*area.Width/selectionSize.Width,
            area.Y+y*area.Height/selectionSize.Height),root)!.Value;
        var from = At(crop.X,crop.Y);
        var to = At(crop.Right,crop.Bottom);
        using var pointer = new Pointer(584,PointerType.Mouse,true);
        RaiseEvent(new PointerPressedEventArgs(this,pointer,root,from,1,
            new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),0,1));
        RaiseEvent(new PointerEventArgs(PointerMovedEvent,this,pointer,root,to,2,
            new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.Other),0));
        RaiseEvent(new PointerReleasedEventArgs(this,pointer,root,to,3,
            new(0,PointerUpdateKind.LeftButtonReleased),0,MouseButton.Left));
    }
}

public partial class SaveWindow
{
    // F01-35: render the live modal only. The selector and encoder are the real
    // ones, but neither the desktop frame source nor the OS clipboard is used.
    internal async Task CheckModalRetake(string output)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime app ||
            Path.GetFullPath(Portable.Data) != Path.GetFullPath(Path.Combine(output,"env","data")) || IsVisible)
            throw new IOException("A hidden host and isolated profile are required");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(22));
        var stop = limit.Token;
        async Task Wait(Func<bool> ready)
        {
            while (!ready()) await Task.Delay(15,stop);
        }
        async Task<Window> Find(string title)
        {
            Window? Match() => app.Windows.SingleOrDefault(w => w.IsVisible && w.Title == title);
            await Wait(() => Match() != null);
            await Task.Delay(120,stop);
            var window = Match() ?? throw new IOException("Lost " + title);
            window.UpdateLayout();
            return window;
        }
        static Button ButtonOf(Window window, string label) =>
            window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == label);
        static void Click(Window window, string label) =>
            ButtonOf(window,label).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        async Task Retake(SaveWindow editor, Window dialog, Control focus, TextBlock text, string name)
        {
            dialog.UpdateLayout();
            focus.Focus();
            await Wait(() => focus.IsKeyboardFocusWithin);
            var pos = text.TranslatePoint(default,dialog) ?? throw new IOException("Detached error text");
            int left = Math.Max(2,(int)Math.Floor(pos.X)-4);
            int top = Math.Max(2,(int)Math.Floor(pos.Y)-4);
            int right = Math.Min((int)dialog.Bounds.Width-2,(int)Math.Ceiling(pos.X+text.Bounds.Width)+4);
            int bottom = Math.Min((int)dialog.Bounds.Height-2,(int)Math.Ceiling(pos.Y+text.Bounds.Height)+4);
            var crop = new PixelRect(left,top,right-left,bottom-top);
            Check(text.IsEffectivelyVisible && crop.Width > 20 && crop.Height > 10,
                $"F01-35 {name} visible text target {crop}");
            using var frame = RenderDialog(dialog,1);
            byte[]? copied = null;
            Window? source = null;
            Window? recipient = null;
            int deliveries = 0;
            Task<bool> Capture(Window sender,CancellationToken cancel)
            {
                source = sender;
                var bounds = sender.Screens.ScreenFromWindow(sender)?.Bounds ??
                    sender.Screens.Primary?.Bounds ?? throw new IOException("No fixture display");
                return SelectDialogRegion(sender,frame,bounds,null,stop,(target,bytes) =>
                {
                    deliveries++;
                    recipient = target;
                    copied = bytes;
                    return Task.CompletedTask;
                });
            }
            copyDialog = editor.copyDialog = Capture;
            var key = new KeyEventArgs { Key = Key.F1, RoutedEvent = InputElement.KeyDownEvent };
            focus.RaiseEvent(key);
            Check(key.Handled && source == dialog,"F01-35 "+name+" local F1 on focused field reaches top modal");
            var selector = await Find("选择截图区域");
            var picker = selector.GetVisualDescendants().OfType<RegionPicker>().Single();
            picker.DragRetake(crop);
            await Wait(() => !selector.IsVisible && dialog.Title?.Contains("已复制截图") == true &&
                focus.IsKeyboardFocusWithin);
            Check(deliveries == 1 && recipient == dialog && copied != null && dialog.IsVisible &&
                editor.IsVisible && !IsVisible,"F01-35 "+name+" returns to original modal and field without exposing host");
            using var actual = SKBitmap.Decode(copied!);
            Check(actual != null && actual.Width == crop.Width && actual.Height == crop.Height,
                "F01-35 "+name+" cropped PNG dimensions");
            int opaque = 0, different = 0;
            SKColor? first = null;
            bool varied = false;
            for (int y=0;y<crop.Height;y++)
            for (int x=0;x<crop.Width;x++)
            {
                var expected = frame.GetPixel(left+x,top+y);
                if (expected.Alpha != 255) continue;
                opaque++;
                first ??= expected;
                varied |= expected != first.Value;
                if (actual!.GetPixel(x,y) != expected) different++;
            }
            Check(opaque > 100 && varied && different == 0,
                $"F01-35 {name} matches rendered text ({opaque} opaque pixels, {different} mismatches)");
            await File.WriteAllBytesAsync(Path.Combine(output,name+"-crop.png"),copied!,stop);
        }

        var original = copyDialog;
        try
        {
            copyDialog = (_,_) => Task.FromResult(false);
            using var image = new SKBitmap(72,36,SKColorType.Bgra8888,SKAlphaType.Premul);
            image.Erase(SKColors.SeaGreen);
            var export = ShowImageSave(image,null);
            var editor = (SaveWindow)await Find("保存图片");
            editor.copyDialog = copyDialog;
            editor.Format.SelectedIndex = 0;
            editor.Flip(true);
            editor.Stem.Text = "modal-retake";
            string occupied = Path.Combine(output,"occupied");
            await File.WriteAllTextAsync(occupied,"original",stop);
            editor.Folder.Text = occupied;
            await Wait(() => editor.Save.IsEnabled && editor.encoded != null);
            var draft = editor.encoded;
            var saving = editor.SaveImageAsync();
            Click(await Find("创建保存目录"),"创建目录");
            await saving.WaitAsync(stop);
            var error = editor.Message.Text;
            Check(error?.Contains("occupied") == true,"F01-35 failed save reports the occupied path");
            await Retake(editor,editor,editor.Folder,editor.Message,"save-error");
            Check(editor.Message.Text == error && editor.Folder.Text == occupied &&
                editor.encoded == draft && editor.flipX && editor.Save.IsEnabled &&
                await File.ReadAllTextAsync(occupied,stop) == "original","F01-35 retained error and editable draft");

            editor.Folder.Text = output;
            const string file = "modal-retake.png";
            var path = Path.Combine(output,file);
            await File.WriteAllTextAsync(path,"keep",stop);
            saving = editor.SaveImageAsync();
            var conflict = await Find("保存图片 · 同名文件");
            var filename = conflict.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == file);
            await Retake(editor,conflict,ButtonOf(conflict,"取消"),filename,"save-conflict");
            Check(!saving.IsCompleted && editor.encoded == draft && editor.flipX && editor.Stem.Text == "modal-retake" &&
                await File.ReadAllTextAsync(path,stop) == "keep","F01-35 retake did not answer conflict or change draft");
            Click(conflict,"取消");
            await saving.WaitAsync(stop);
            editor.Close();
            await export.WaitAsync(stop);
            Check(pinEditor == null && CaptureDialog == null && !IsVisible,"F01-35 hidden owner restored");
        }
        finally { copyDialog = original; }
    }
}
