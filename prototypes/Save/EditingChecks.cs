using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task VerifyEditing(string output)
    {
        Folder.Text = output;
        Stem.Text = "native";
        Format.SelectedIndex = 0;
        if (OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("FLYPIN_TEST_NATIVE_EDIT") == "1")
        {
            int started = 0;
            bool half = true;
            CropLayer.PropertyChanged += (_, change) =>
            {
                if (change.Property != IsVisibleProperty || !CropLayer.IsVisible) return;
                started++;
                half &= percent && PixelsWide.Value == 50 && PixelsHigh.Value == 50 &&
                    preview?.PixelSize == new PixelSize(160,80);
            };
            UpdateLayout();
            string Center(Control control, double fraction = .5)
            {
                var point = control.PointToScreen(new Point(control.Bounds.Width * fraction, control.Bounds.Height / 2));
                return $"{point.X} {point.Y}";
            }
            var origin = Preview.PointToScreen(new Point(0, 0));
            var end = Preview.PointToScreen(new Point(Preview.Bounds.Width, Preview.Bounds.Height));
            File.WriteAllLines(Path.Combine(output, "points.tmp"), [
                Center(Units), Center(PixelsWide, .18), Center(Crop), Center(Save),
                $"{origin.X} {origin.Y} {end.X} {end.Y}",
                Center(FlipX), Center(FlipY), Center(ViewOriginal), Center(ViewCurrent)
            ]);
            File.Move(Path.Combine(output, "points.tmp"), Path.Combine(output, "points"));
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(35));
            while (!File.Exists(Path.Combine(output, "native.png")) || savingImage)
                await Task.Delay(50, limit.Token);
            if (started != 2 || !half || !percent || uncropped == null || CropLayer.IsVisible)
                throw new IOException("Native crop or percent switch failed");
            return;
        }

        var input = source!;
        void ExpectSize(int w, int h)
        {
            if (!Save.IsEnabled || preview?.PixelSize != new PixelSize(w,h))
                throw new IOException($"Expected {w}x{h}, got {preview?.PixelSize}, {Message.Text}");
        }
        var action = new RoutedEventArgs();
        PixelsHigh.Value = 17000;
        Format.SelectedIndex = 1;
        if (Save.IsEnabled || encoded != null) throw new IOException("Format change bypassed aspect limit");
        ShowOriginal(null,action);
        ExpectSize(320,160);
        ShowCurrent(null,action);
        if (Save.IsEnabled || encoded != null || !invalidAspect) throw new IOException("View change lost invalid aspect");
        Format.SelectedIndex = 0;
        ResetSize(null, action);
        Units.SelectedIndex = 1;
        PixelsWide.Value = 25;
        ExpectSize(80,40);
        Locked.IsChecked = false;
        PixelsHigh.Value = 75;
        ExpectSize(80,120);
        Rotate(null, action);
        ExpectSize(120,80);
        Units.SelectedIndex = 0;
        PixelsWide.Value = 113;
        for (int i = 0; i < 6; i++) Units.SelectedIndex = 1 - Units.SelectedIndex;
        ExpectSize(113,80);
        Locked.IsChecked = true;
        ExpectSize(113,226);
        Units.SelectedIndex = 1;
        PixelsWide.Value = 50000;
        if (Save.IsEnabled || encoded != null) throw new IOException("Oversized output retained");
        ResetSize(null, action);
        ExpectSize(320,160);
        for (int turn = 0; turn < 4; turn++)
        {
            for (int i = 0; i < turn; i++) Rotate(null, action);
            HalfSize(null, action);
            var before = encoded;
            ToggleCrop(null, action);
            if (Save.IsEnabled || !CropLayer.IsVisible) throw new IOException("Crop did not begin");
            ToggleCrop(null, action);
            if (!Save.IsEnabled || before != encoded || source != input) throw new IOException("Cancel changed source");
            ToggleCrop(null, action);
            ApplyCrop(new PixelRect(13,21,119,105));
            ExpectSize(119,105);
            ToggleCrop(null, action);
            ApplyCrop(new PixelRect(5,3,79,83));
            ExpectSize(79,83);
            Stem.Text = "crop-" + turn;
            WriteImage();
            using var current = CurrentPixels();
            if (current?.Width != 79 || current.Height != 83)
                throw new IOException("Attachment source retained unselected pixels");
            ResetSize(null, action);
            if (source != input) throw new IOException("Reset did not restore original");
            ExpectSize(320,160);
        }
        for (int turn = 0; turn < 4; turn++)
        {
            for (int i = 0; i < turn; i++) Rotate(null,action);
            FlipHorizontal(null,action);
            ToggleCrop(null,action);
            ApplyCrop(new PixelRect(13,21,118,104));
            Rotate(null,action);
            FlipHorizontal(null,action);
            ToggleCrop(null,action);
            ApplyCrop(new PixelRect(5,3,78,84));
            Stem.Text = $"view-{turn}";
            WriteImage();
            using var current = CurrentPixels();
            using var raw = current!.Encode(SkiaSharp.SKEncodedImageFormat.Png,100);
            File.WriteAllBytes(Path.Combine(output,$"chat-{turn}.png"),raw.ToArray());
            FlipVertical(null,action);
            HalfSize(null,action);
            ExpectSize(39,42);
            var edited = encoded!;
            ShowOriginal(null,action);
            ExpectSize(320,160);
            if (FlipTools.IsEnabled || SizeFields.IsEnabled || EditTools.IsEnabled || source != input)
                throw new IOException("Original view allowed editing");
            Stem.Text = $"original-{turn}";
            WriteImage();
            ShowCurrent(null,action);
            ExpectSize(39,42);
            if (!encoded!.SequenceEqual(edited) || !EditTools.IsEnabled || PixelsWide.Value != 50 ||
                PixelsHigh.Value != 50 || Locked.IsChecked != true) throw new IOException("Lost edited state");
            Stem.Text = $"half-{turn}";
            WriteImage();
            new QuickOptions(output,$"quick-{turn}.png",false,false).Store();
            QuickEditor(this,action);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (savingImage) await Task.Delay(20,timeout.Token);
            if (!File.ReadAllBytes(Path.Combine(output,$"quick-{turn}.png")).SequenceEqual(edited))
                throw new IOException("Quick save differed from current view");
            ResetSize(null,action);
        }
        FlipVertical(null,action);
        Format.SelectedIndex = 3;
        Stem.Text = "vertical";
        WriteImage();
        Format.SelectedIndex = 0;
        ResetSize(null,action);
        Stem.Text = "reset";
        WriteImage();
        await VerifyPinOutput(output);
        ToggleCrop(null,action);
        ApplyCrop(new PixelRect(8,6,100,90));
        ShowOriginal(null,action);
        SetSource(input.Copy());
        if (suspended != null || !EditTools.IsEnabled || uncropped != null || flipX || flipY)
            throw new IOException("Old view leaked into new document");
    }
}
