using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using System.Security.Cryptography;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private enum SaveChoice { Cancel, Copy, Replace }
    private sealed record ExistingImage(long Size, DateTime Modified, string? Identity, string? Digest);

    private static ExistingImage? InspectExisting(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.ReadOnly | FileAttributes.Device)) == 0)
            {
                using var input = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                return Describe(input);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        // An unavailable or read-only original can still be kept alongside a copy.
        return new ExistingImage(0, default, null, null);
    }

    private static ExistingImage Describe(FileStream file) =>
        new(file.Length, File.GetLastWriteTimeUtc(file.SafeFileHandle), PartialIdentity(file),
            Convert.ToHexString(SHA256.HashData(file)));

    private static void ReplaceConfirmed(string temp, string path, ExistingImage confirmed)
    {
        const string changed = "同名文件已变更或不可写，请检查后重新保存。";
        if (confirmed.Digest == null || !File.Exists(path) ||
            (File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.ReadOnly | FileAttributes.Device)) != 0)
            throw new IOException(changed);
        // Competing FlyPin saves must not both approve the same prior contents.
        // Windows requires delete sharing while the destination handle is open.
        using var current = File.Open(path, FileMode.Open, FileAccess.Read,
            OperatingSystem.IsWindows() ? FileShare.Delete : FileShare.None);
        if (Describe(current) != confirmed) throw new IOException(changed);
        File.Replace(temp, path, null);
    }

    // The native picker already requested overwrite confirmation. Recheck the destination
    // after the workbook has been encoded, sharing the image export conflict rules.
    internal static void WriteConfirmedWorkbook(string path, Action<string> write, bool mayReplace = true)
    {
        // If the picker returned a different suffix, only a new file is allowed.
        // File.Move below rejects races even when the destination appears during encoding.
        var existing = mayReplace ? InspectExisting(path) : null;
        string temp = Path.Combine(Path.GetDirectoryName(path)!, $".flypin-{Guid.NewGuid():N}.xlsx");
        try
        {
            write(temp);
            if (existing == null) File.Move(temp, path);
            else ReplaceConfirmed(temp, path, existing);
        }
        finally { File.Delete(temp); }
    }

    private static ImageExport CopyDestination(ImageExport export)
    {
        string name = Path.GetFileNameWithoutExtension(export.Path);
        for (int n = 2; n <= 10000; n++)
        {
            string path = Path.Combine(export.Folder, $"{name} ({n}){export.Extension}");
            if (!Path.Exists(path)) return export with { Path = path };
        }
        throw new IOException("同名副本过多，请修改文件名。");
    }

    internal static async Task<bool> CopyDialogRegion(Window dialog, CancellationToken cancel = default)
    {
        var screen = dialog.Screens.ScreenFromWindow(dialog) ?? dialog.Screens.Primary
            ?? throw new IOException("找不到弹窗所在屏幕。");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(90));
        PixelRect? desktop = screen.Bounds;
        async Task<SkiaSharp.SKBitmap?> ReadFrame()
        {
            try
            {
                return await DesktopCapture.Grab(screen.Bounds,
                    OperatingSystem.IsMacOS() && !screen.IsPrimary, limit.Token);
            }
            catch (IOException) when (OperatingSystem.IsWindows() && dialog.IsVisible)
            {
                // A private Windows desktop can have a monitor but no readable GDI
                // surface. Offer only our own dialog, without any desktop snap targets.
                limit.Token.ThrowIfCancellationRequested();
                desktop = null;
                return RenderDialog(dialog, screen.Scaling);
            }
        }
        using var frame = await ReadFrame();
        if (frame == null || !dialog.IsVisible) return false;
        return await SelectDialogRegion(dialog, frame, screen.Bounds, desktop, cancel, PinWindow.PublishBitmap);
    }

    private static SkiaSharp.SKBitmap RenderDialog(Window dialog, double scale)
    {
        // A save error can change the layout just before F1 is pressed.
        dialog.UpdateLayout();
        var pixels = new PixelSize((int)Math.Ceiling(dialog.Bounds.Width * scale),
            (int)Math.Ceiling(dialog.Bounds.Height * scale));
        DesktopCapture.CheckImageSize(pixels.Width, pixels.Height);
        using var view = new RenderTargetBitmap(pixels, new Vector(96 * scale, 96 * scale));
        view.Render(dialog);
        using var output = new MemoryStream();
        view.Save(output, new PngBitmapEncoderOptions());
        output.Position = 0;
        return SkiaSharp.SKBitmap.Decode(output) ?? throw new IOException("无法读取弹窗内容。");
    }

    private static async Task<bool> SelectDialogRegion(Window dialog, SkiaSharp.SKBitmap frame,
        PixelRect display, PixelRect? desktop, CancellationToken cancel, Func<Window, byte[], Task> publish)
    {
        CaptureShape? shape = null;
        var region = await RegionPicker.Select(frame, display, revoked: cancel,
            picked: value => shape = value, desktop: desktop);
        cancel.ThrowIfCancellationRequested();
        if (region is not PixelRect r || !dialog.IsVisible) return false;
        using var part = new SkiaSharp.SKBitmap();
        if (!frame.ExtractSubset(part, new SkiaSharp.SKRectI(r.X, r.Y, r.Right, r.Bottom)))
            throw new IOException("截图选区不可用。");
        using var masked = shape?.Apply(part);
        using var png = (masked ?? part).Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        await publish(dialog, png.ToArray());
        return true;
    }

    private async Task<SaveChoice> ConfirmSave(string path, ExistingImage existing)
    {
        var cancel = new Button { Content = "取消", IsCancel = true };
        var copy = new Button { Content = "保留两份", Background = Brush.Parse("#007563"), Foreground = Brushes.White };
        var replace = new Button { Content = "覆盖", Foreground = Brush.Parse("#AD3728"), IsEnabled = existing.Digest != null };
        var dialog = new Window
        {
            Title = "保存图片 · 同名文件", Width = 460, SizeToContent = SizeToContent.Height,
            CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel { Margin = new Thickness(22), Spacing = 14, Children = {
                new TextBlock { Text = "此位置已有同名文件", FontSize = 18, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = Path.GetFileName(path), TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = Path.GetDirectoryName(path), TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brush.Parse("#455C58"),
                    Text = replace.IsEnabled ? "覆盖会替换原文件。选择“保留两份”可为新图片自动编号。"
                        : "无法安全替换原文件。选择“保留两份”可为新图片自动编号。" },
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 10, Children = { cancel, replace, copy } }
            } }
        };
        cancel.Click += (_, _) => dialog.Close(SaveChoice.Cancel);
        copy.Click += (_, _) => dialog.Close(SaveChoice.Copy);
        replace.Click += (_, _) => dialog.Close(SaveChoice.Replace);
        dialog.Opened += (_, _) => cancel.Focus();
        dialog.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; dialog.Close(SaveChoice.Cancel); }
        };
        // Route both the local F1 tunnel and global F1 to the deepest modal.
        // A conflict may open from a screenshot save dialog over the hidden tray owner.
        return await ShowCapturableDialog<SaveChoice>(dialog, this);
    }
}
