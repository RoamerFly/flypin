#if CLASSIC_NATIVE
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckPinTextCompare(IClassicDesktopStyleApplicationLifetime app)
    {
        if (app.MainWindow != this || IsVisible || canReactivate || tray != null || registered.Count != 0 ||
            source != null || pins.Count != 0 || OcrWindow.pinReadFixture != null || OcrWindow.previewTransferFixture != null ||
            Portable.Data != Path.Combine(Path.GetFullPath(Root),"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any() ||
            Environment.GetEnvironmentVariable("FLYPIN_PIN_TEXT_COMPARE") is not (null or "compare"))
            throw new IOException("Requires an isolated empty workbench and packaged OCR");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(28));
        Task Wait(Func<bool> ready,string state) => InkUndoCase.Until(ready,state,deadline.Token);
        var fixtures = Environment.GetEnvironmentVariable("FLYPIN_TEXT_FIXTURES") ??
            Environment.GetEnvironmentVariable("FLYPIN_TABLE_FIXTURES") ?? Path.Combine("tests","fixtures","ocr");
        using var sample = SKBitmap.Decode(Path.Combine(fixtures,"baseline.png")) ?? throw new IOException("Missing baseline.png");
        pinSession = new PinSessionSettings(false,false);
        var pin = new PinWindow(CopyPreview(sample),Report);
        AddPin(pin);
        try
        {
            await Wait(() => pin.IsVisible && pin.ClientSize.Width > 100,"pin layout");
            var card = (Control)pin.Content!;
            var menu = card.ContextMenu!;
            var group = menu.Items.OfType<MenuItem>().Single(m => m.Header as string == "识别");
            var command = PinRecognition(pin,"文字");
            menu.Open(card);
            try
            {
                await Wait(() => menu.IsOpen && group.Bounds.Width > 0,"pin recognition menu");
                group.IsSubMenuOpen = true;
                await Wait(() => group.IsSubMenuOpen && command.IsEffectivelyEnabled &&
                    command.IsEffectivelyVisible && command.Bounds.Width > 0,"pin text recognition command");
                command.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            }
            finally { if (menu.IsOpen) menu.Close(); }
            await Wait(() => pin.OwnedWindows.OfType<OcrWindow>().Any(w => w.IsVisible),"pin text review");
            var dialog = pin.OwnedWindows.OfType<OcrWindow>().Single(w => w.IsVisible);
            try
            {
                await Wait(() => dialog.GetVisualDescendants().OfType<Image>().Any(i =>
                    i.Name == "ocrSource" && i.Bounds.Width > 0),"source picture layout");
                await dialog.Reading.WaitAsync(deadline.Token);
                dialog.UpdateLayout();
                var sourceView = dialog.GetVisualDescendants().OfType<Image>().Single(i => i.Name == "ocrSource");
                var text = dialog.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "ocrText");
                var body = (Grid)text.Parent!;
                var columns = body.ColumnDefinitions;
                Check(dialog.Name == "ocrResult" && dialog.Owner == pin && Math.Abs(dialog.ClientSize.Width-790)*dialog.RenderScaling<=1.001 &&
                    Math.Abs(dialog.ClientSize.Height-471)*dialog.RenderScaling<=1.001 &&
                    sourceView.Parent == body && Grid.GetColumn(sourceView) == 0 && Grid.GetColumn(text) == 1 &&
                    columns.Count == 2 && columns[0].Width.IsStar && columns[1].Width.IsStar &&
                    columns[0].Width.Value == 42 && columns[1].Width.Value == 58 &&
                    Math.Abs(columns[0].ActualWidth-body.Bounds.Width*.42) < 1.1 &&
                    Math.Abs(columns[1].ActualWidth-body.Bounds.Width*.58) < 1.1 &&
                    sourceView.Bounds.Right <= text.Bounds.Left+1 && sourceView.Bounds.Height > 0 && text.Bounds.Height > 0,
                    $"F07-10 pin menu opens 790x471 source and editor columns 42/58: {sourceView.Bounds} / {text.Bounds}");
                var picture = (Bitmap)sourceView.Source!;
                bool Visible() => sourceView.IsEffectivelyVisible && sourceView.Source == picture &&
                    sourceView.Stretch == Stretch.Uniform && text.IsEffectivelyVisible && text.IsEffectivelyEnabled &&
                    !text.IsReadOnly && dialog.IsVisible && pin.IsVisible && !IsVisible;
                Check(Visible() && text.Text == "FLYPIN 6789",
                    "F07-10 bundled OCR reads the shown baseline with the editor available: "+dialog.Result+" / "+dialog.Notice);
                text.Focus();
                text.CaretIndex = dialog.Result.Length;
                text.SelectionStart = text.SelectionEnd = text.CaretIndex;
                text.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent,Text = " 已核对" });
                await Snap(dialog,"pin-text-compare");
                using var stream = new MemoryStream();
                picture.Save(stream,new PngBitmapEncoderOptions());
                using var shown = SKBitmap.Decode(stream.ToArray());
                Check(Visible() && text.Text == "FLYPIN 6789 已核对" && shown.Width == sample.Width &&
                    shown.Height == sample.Height && shown.Pixels.SequenceEqual(sample.Pixels),
                    "F07-10 routed edit leaves the exact original image visible in the left pane");
            }
            finally { if (dialog.IsVisible) dialog.Close(); }
        }
        finally { pin.ExitSession(false); }
    }
}
#endif
