using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task<string> CheckSaveParity(string directory, CancellationToken stop)
    {
        SKColor[] Displayed()
        {
            if (Preview.Source is not Bitmap image || image.PixelSize != new PixelSize(40, 60))
                throw new IOException("Unexpected comparison dimensions");
            using var png = new MemoryStream();
            image.Save(png, new PngBitmapEncoderOptions());
            using var pixels = SKBitmap.Decode(png.ToArray()) ?? throw new IOException("Preview decode failed");
            return pixels.Pixels;
        }

        var input = new SKBitmap(120, 80);
        for (int y = 0; y < input.Height; y++)
            for (int x = 0; x < input.Width; x++)
                input.SetPixel(x, y, new SKColor((byte)(2*x), (byte)(3*y), (byte)((x+y)%17*15)));
        Folder.Text = directory;
        Stem.Text = "编码对比";
        Format.SelectedIndex = 0;
        SetSource(input);
        Flip(true);
        Rotate(null, new RoutedEventArgs());
        HalfSize(null, new RoutedEventArgs());
        UpdateLayout();
        ZoomPreview(1);
        var reference = Displayed();
        JpegQuality.Value = 15;
        foreach (var extension in new[] { ".jpg", ".gif" })
        {
            Format.SelectedIndex = Array.IndexOf(Extensions, extension);
            await pendingPreview.WaitAsync(stop);
            var bytes = encoded ?? throw new IOException("No output to compare");
            var compressed = Displayed();
            if (!EncodingViews.IsVisible || AfterEncoding.IsChecked != true || uncompressed != null ||
                compressed.SequenceEqual(reference))
                throw new IOException($"Expected decoded {extension} first");
            BeforeEncoding.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            while (comparing != null) await Task.Delay(10, stop);
            if (BeforeEncoding.IsChecked != true || !Displayed().SequenceEqual(reference) ||
                previewZoom != 1 || !ReferenceEquals(bytes, encoded) || !Save.IsEnabled)
                throw new IOException($"Comparison changed the edited view or export {extension} {Message.Text}");
            var target = WriteImage();
            if (Path.GetExtension(target) != extension || !File.ReadAllBytes(target).SequenceEqual(bytes))
                throw new IOException("Saving from the comparison did not write the encoded output");
            AfterEncoding.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!ReferenceEquals(Preview.Source, preview) || !Displayed().SequenceEqual(compressed) ||
                BeforeEncoding.IsChecked != false || AfterEncoding.IsChecked != true)
                throw new IOException("Cannot switch back to encoded pixels");
        }
        Format.SelectedIndex = 0;
        if (EncodingViews.IsVisible || uncompressed != null || !Displayed().SequenceEqual(reference))
            throw new IOException("Stale comparison after changing to PNG");
        return "JPEG/GIF before and after encoding, edited pixels, 1:1 zoom and byte-identical saves";
    }
}
