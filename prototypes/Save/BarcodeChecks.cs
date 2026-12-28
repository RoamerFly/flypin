using Avalonia.Controls;
using Avalonia.Interactivity;
using SkiaSharp;
using ZXing;

namespace FlyPin.Desktop;

internal sealed partial class BarcodeWindow
{
    internal async Task Check(int selection, BarcodeFormat? format, string? value)
    {
        await reading.WaitAsync(TimeSpan.FromSeconds(20));
        if (mode.SelectedIndex != selection)
        {
            mode.SelectedIndex = selection;
            await reading.WaitAsync(TimeSpan.FromSeconds(20));
        }
        if (result?.BarcodeFormat != format || result?.Text != value ||
            text.Text != (value ?? "") || copy.IsEnabled != (value != null) ||
            (value == null && !status.Text!.StartsWith("未识别")))
            throw new IOException($"Expected {format} {value}, got {status.Text} {text.Text}");
    }
}

public partial class SaveWindow
{
    internal async Task CheckCodes(string samples, string folder)
    {
        foreach (var (name, value) in new[] {
            ("CODE_128", "FLYPIN-2026"), ("EAN_13", "5901234123457"), ("DATA_MATRIX", "FlyPin-42"),
            ("QR_CODE", "FlyPin-42"), ("AZTEC", "FLYPIN-AZTEC"), ("PDF_417", "FLYPIN-PDF417"),
            ("MSI1234566", "1234566"), ("MSI1234567", "1234567")
        })
        {
            await OpenImageAsync(Path.GetFullPath(Path.Combine(samples, name + ".png")));
            if (source == null) throw new IOException("Missing test image");
            var action = Preview.ContextMenu!.Items.OfType<MenuItem>().Single(m => m.Header!.ToString()!.Contains("条码"));
            action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var dialog = OwnedWindows.OfType<BarcodeWindow>().Single(w => w.IsVisible);
            await Task.Delay(100);
            if (name.StartsWith("MSI"))
            {
                await dialog.Check(1, BarcodeFormat.MSI, value);
                if (value == "1234566") await dialog.Check(2, BarcodeFormat.MSI, value);
                else await dialog.Check(2, null, null);
            }
            else await dialog.Check(0, Enum.Parse<BarcodeFormat>(name), value);
            dialog.Close();
            if (name == "QR_CODE")
            {
                for (int i = 0; i < 100 && !Save.IsEnabled; i++) await Task.Delay(50);
                PinCurrent(null, new RoutedEventArgs());
                var pin = pins.Single();
                var menu = ((Control)pin.Content!).ContextMenu!;
                var item = menu.Items.OfType<MenuItem>().Single(m => m.Header?.ToString()?.Contains("条码") == true);
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                var pinned = pin.OwnedWindows.OfType<BarcodeWindow>().Single();
                await Task.Delay(100);
                await pinned.Check(0, BarcodeFormat.QR_CODE, value);
                pinned.Close();
                pin.Close();
            }
            File.AppendAllText(Path.Combine(folder, "codes.txt"), "PASS " + name + "\n");
        }
        using var blank = new SKBitmap(320, 180);
        blank.Erase(SKColors.White);
        var empty = new BarcodeWindow(SKImage.FromBitmap(blank));
        empty.Show(this);
        await Task.Delay(100);
        await empty.Check(0, null, null);
        empty.Close();
        File.AppendAllText(Path.Combine(folder, "codes.txt"), "PASS blank image\n");
    }
}
