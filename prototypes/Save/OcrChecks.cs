using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using System.IO.Compression;
using System.Xml.Linq;

namespace FlyPin.Desktop;

internal sealed partial class OcrWindow
{
    internal async Task CheckText(string expected, bool clipboard)
    {
        await Reading.WaitAsync(TimeSpan.FromSeconds(50));
        string actual = expected == "截图验证" ? Result.Replace(" ", "") : Result;
        if (actual != expected) throw new IOException("OCR " + Result + " / " + Notice);
        if (!clipboard) return;
        editor.Text = "已校对 FlyPin 6172";
        await Task.Delay(100);
        copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        bool noSeat = Environment.GetEnvironmentVariable("FLYPIN_TEST_OCR_NO_SEAT") == "1";
        for (int i = 0; i < 40; i++)
        {
            await Task.Delay(50);
            if (noSeat)
            {
                if (Notice.StartsWith("未能确认复制")) return;
                if (Notice.StartsWith("已复制")) throw new IOException("Missing seat reported success");
                continue;
            }
            if (Notice.StartsWith("已复制") && await Clipboard!.TryGetTextAsync() == editor.Text) return;
        }
        throw new IOException("OCR clipboard mismatch: " + Notice);
    }

    internal void RotateAgain() => rotate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    internal void CheckWord(string folder)
    {
        if (!exportText.IsEnabled) throw new IOException("Word export unavailable");
        // Preserve the editor value for the external clipboard consumer.
        string text = Result + "\n已校对\tA & B\n  保留空格  ";
        string path = Path.GetFullPath(Path.Combine(folder, "ocr.docx"));
        if (SaveWindow.ExportOcrText(path, text))
            throw new IOException("Unexpected character substitution during Word export");
        using var doc = ZipFile.OpenRead(path);
        using var input = doc.GetEntry("word/document.xml")?.Open()
            ?? throw new IOException("Word document body missing");
        XNamespace word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        var paragraphs = XDocument.Load(input).Descendants(word + "p").Select(p =>
            string.Concat(p.Descendants().Where(e => e.Name == word + "t" || e.Name == word + "tab")
                .Select(e => e.Name == word + "tab" ? "\t" : e.Value)));
        if (string.Join("\n", paragraphs) != text.ReplaceLineEndings("\n"))
            throw new IOException("Word text, tab, spacing or paragraph mismatch");
    }
}

public partial class SaveWindow
{
    private static MenuItem PinRecognition(PinWindow pin, string command)
    {
        var menu = ((Control)pin.Content!).ContextMenu!;
        var group = menu.Items.OfType<MenuItem>().Single(i => i.Header?.ToString() == "识别");
        return group.Items.OfType<MenuItem>().Single(i => i.Header?.ToString() == command);
    }

    internal async Task CheckOcr(string input, string folder)
    {
        string expected = Path.GetFileName(input) == "baseline.png" ? "FLYPIN 6789" : "截图验证";
        await OpenImageAsync(Path.GetFullPath(input));
        for (int i = 0; i < 100 && !Save.IsEnabled; i++) await Task.Delay(50);
        if (!Save.IsEnabled || !ReadText.IsEffectivelyVisible) throw new IOException("OCR action unavailable: " + Info.Text);
        OcrWindow Open()
        {
            ReadText.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            return OwnedWindows.OfType<OcrWindow>().Single(w => w.IsVisible);
        }
        var dialog = Open();
        await Task.Delay(100);
        if (Environment.GetEnvironmentVariable("FLYPIN_TEST_OCR_MISSING") == "1")
        {
            await dialog.Reading;
            if (!dialog.Notice.Contains("缺少文字识别组件")) throw new IOException(dialog.Notice);
            dialog.Close();
            File.WriteAllText(Path.Combine(folder, "ocr.txt"), "PASS missing runtime");
            return;
        }
        await dialog.CheckText(expected, Environment.GetEnvironmentVariable("FLYPIN_TEST_OCR_CLIPBOARD") == "1");
        dialog.CheckWord(folder);
        if (Environment.GetEnvironmentVariable("FLYPIN_TEST_OCR_RECEIVER") == "1")
        {
            File.WriteAllText(Path.Combine(folder, "ready"), "copy");
            for (int i = 0; i < 200 && !File.Exists(Path.Combine(folder, "received")); i++)
                await Task.Delay(50);
            if (!File.Exists(Path.Combine(folder, "received"))) throw new IOException("GTK receiver timeout");
        }
        dialog.Close();
        PinCurrent(null, new RoutedEventArgs());
        var pin = pins.Single();
        var item = PinRecognition(pin, "文字");
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var pinned = pin.OwnedWindows.OfType<OcrWindow>().Single();
        await Task.Delay(100);
        await pinned.CheckText(expected, false);
        pinned.Close();
        pin.Close();
        for (int i = 0; i < 3; i++) Rotate(null, new RoutedEventArgs());
        var rotated = Open();
        await Task.Delay(100);
        await rotated.Reading;
        rotated.RotateAgain();
        await rotated.CheckText(expected, false);
        rotated.Close();
        var cancel = Open();
        await Task.Delay(100);
        cancel.Close();
        await cancel.Reading.WaitAsync(TimeSpan.FromSeconds(5));
        if (Directory.EnumerateDirectories(Path.Combine(Portable.Data, "temp"), "ocr-*").Any())
            throw new IOException("Temporary images remained after close");
        string copy = Environment.GetEnvironmentVariable("FLYPIN_TEST_OCR_CLIPBOARD") != "1" ? "clipboard skipped"
            : Environment.GetEnvironmentVariable("FLYPIN_TEST_OCR_NO_SEAT") == "1" ? "unconfirmed clipboard warning" : "clipboard readback";
        File.WriteAllText(Path.Combine(folder, "ocr.txt"), $"PASS editor, Word export, pin, rotation, cancellation and {copy}");
    }
}
