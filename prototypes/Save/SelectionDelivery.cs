using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // Selection state never becomes the current document unless the user chooses
    // "送到工作台". Both the untouched layer base and the visible result live until
    // the destination has acquired its own pixel reference.
    private sealed record SelectionDelivery(RegionAction Action, SKBitmap Image, SKBitmap? Original,
        PinMark[] Marks, PixelRect Bounds, ArchiveTicket? Ticket, ReviewAnchor? Anchor, string? Note = null,
        string? Warning = null, PortalPinOrigin? PinOrigin = null) : IDisposable
    {
        public void Dispose()
        {
            Image.Dispose();
            Original?.Dispose();
        }
    }

    private static Task<SKBitmap?> CaptureFrame(PixelRect area, bool fixture, CancellationToken cancel)
    {
#if CLASSIC_NATIVE
        if (testCaptureSource != null) return testCaptureSource(area, cancel);
#endif
        return DesktopCapture.Grab(area,fixture,cancel);
    }

    private Task PublishSelection(byte[] png)
    {
#if CLASSIC_NATIVE
        if (testCaptureOutput != null) return testCaptureOutput(png);
#endif
        return PinWindow.PublishBitmap(this,png);
    }

    private static SKBitmap RenderSelectedPixels(SKBitmap part, CaptureShape? shape, PinMark[] marks)
    {
        using var masked = shape?.Apply(part);
        if (marks.Length == 0) return (masked ?? part).Copy() ?? throw new IOException("无法复制截图。");
        var output = RegionPicker.RenderSelection(masked ?? part, marks);
        if (shape == null) return output;
        // Annotations must not paint outside an irregular selection.
        using (output) return shape.Apply(output);
    }

    private static PixelRect SelectionBounds(PixelRect display, PixelSize frame, PixelRect region)
    {
        var space = ReviewAnchor.ImageArea(display, frame);
        int X(int x) => space.X + (int)Math.Round((double)x * space.Width / frame.Width);
        int Y(int y) => space.Y + (int)Math.Round((double)y * space.Height / frame.Height);
        return new PixelRect(X(region.X), Y(region.Y),
            Math.Max(1, X(region.Right) - X(region.X)), Math.Max(1, Y(region.Bottom) - Y(region.Y)));
    }

    private void LoadSelection(SKBitmap image, SKBitmap? original, PinMark[] marks, ArchiveTicket? ticket,
        ReviewAnchor? anchor)
    {
        SetSource(HoldPixels(image), anchor: anchor);
        if (original != null)
        {
            uncropped = HoldPixels(original);
            editorMarks = marks;
            if (workbench) RefreshBoardButtons();
            RefreshViewTools();
        }
        currentArchive = ticket;
        Stem.Text = "FlyPin_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
    }

    private async Task DeliverSelection(SelectionDelivery item)
    {
        switch (item.Action)
        {
            case RegionAction.Edit:
                LoadSelection(item.Image, item.Original, item.Marks, item.Ticket, item.Anchor);
                if (workbenchNote != null) workbenchNote.Text = item.Note ?? "";
                item.Ticket?.Save(ArchiveTrigger.Edit, item.Image);
                ActivateEditor(false);
                if (workbench) Report("截图已送到工作台。" + item.Warning);
                break;
            case RegionAction.Pin:
            case RegionAction.Annotate:
                PinSelection(item.Original ?? item.Image, item.Bounds, item.Marks, item.Ticket,
                    item.Action == RegionAction.Annotate, item.PinOrigin);
                if (item.Action == RegionAction.Pin) item.Ticket?.Save(ArchiveTrigger.Pin, item.Image);
                break;
            case RegionAction.Save:
                await ShowImageSave(item.Image, item.Ticket);
                break;
            case RegionAction.Print:
                await PrintDirect(item.Image, this);
                break;
            case RegionAction.Ocr:
                await ReadSelectionText(item.Image, item.Ticket);
                break;
            case RegionAction.Translate:
                await TranslateSelection(item.Image, item.Ticket, item.Bounds);
                break;
            case RegionAction.Ask:
                if (questions == null) ShowQuestions(item.Image);
                else
                {
                    questions.AttachSelection(item.Image);
                    AskImage(null, new RoutedEventArgs());
                }
                break;
            default:
                throw new InvalidOperationException("无效的截图操作。");
        }
    }

    private void ShowQuestions(SKBitmap? selection = null)
    {
        var dialog = new QuestionWindow(this, selection);
        dialog.Closed += (_, _) => { if (questions == dialog) questions = null; };
        questions = dialog;
        dialog.ShowWithFocusPolicy();
    }

    private async Task ShowImageSave(SKBitmap image, ArchiveTicket? ticket)
    {
        if (pinEditor != null) { pinEditor.Activate(); return; }
        // Keep a visible workbench's edit target when returning from the modal.
        // A tray capture has no document window to restore.
        var previousFocus = IsVisible ? FocusManager?.GetFocusedElement() as Control : null;
        var editor = new SaveWindow { pinExport = true, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        pinEditor = editor;
        try
        {
            // 1.0.1 archives the visible screenshot when choosing Save, even
            // if the user subsequently cancels the separate export dialog.
            ticket?.Save(ArchiveTrigger.Save, image);
            editor.ConfigureImageSave();
            // Reset/crop must never reveal pixels hidden by annotations on entry.
            editor.LoadSelection(image, null, [], ticket, null);
            await ShowSaveDialog(editor, this);
            if (closed) return;
            history = ImageSaveHistory.Load();
            RefreshPlaces();
            UpdateFavorite();
            if (editor.exportedPath is string path) Report("已保存   " + Path.GetFileName(path));
        }
        catch
        {
            if (!editor.closed) editor.Close();
            throw;
        }
        finally
        {
            pinEditor = null;
            if (!closed && IsVisible && IsEnabled && previousFocus != null &&
                TopLevel.GetTopLevel(previousFocus) == this && !HasCaptureChild(this))
                previousFocus.Focus();
        }
    }
}
