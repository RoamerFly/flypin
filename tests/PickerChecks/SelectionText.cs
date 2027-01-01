using Avalonia;
using SkiaSharp;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FlyPin.Desktop;

internal sealed partial class OcrWindow
{
    [STAThread]
    public static int Main()
    {
        var temp = Directory.CreateTempSubdirectory("FlyPin-SelectionText-");
        try
        {
            string data = Portable.Data = temp.FullName;
            AppBuilder.Configure<Program>().UsePlatformDetect().SetupWithoutStarting();
            if (OcrCopyPreference.Read(data)) throw new IOException("Direct copy enabled without consent");
            File.WriteAllText(Path.Combine(data, "settings.xml"),
                "<Preferences><OcrDirectCopy>true</OcrDirectCopy></Preferences>");
            if (!OcrCopyPreference.Read(data)) throw new IOException("Missing legacy direct copy");
            OcrCopyPreference.Write(data, false);
            if (OcrCopyPreference.Read(data)) throw new IOException("Old preference overrode explicit choice");
            using var pixels = new SKBitmap(8, 8);
            using var snapshot = SKImage.FromBitmap(pixels);
            const string text = "FlyPin 选区识字 123";
            var view = new OcrWindow(snapshot, 0, true, text, "复制未完成", true);
            if (view.Result != text || !view.copy.IsEnabled || view.Notice != "复制未完成" ||
                !view.Reading.IsCompletedSuccessfully || view.autoCopy.IsChecked != true)
                throw new IOException("Missing fallback preview");
            var prior = RegionToolbarSettings.Defaults;
            RegionAction[] previous = [RegionAction.Copy, RegionAction.Pin, RegionAction.Ocr, RegionAction.Ask,
                RegionAction.Annotate, RegionAction.QuickSave, RegionAction.Edit];
            prior = prior with { Items = previous.Reverse().Select(a => new RegionButton(a, RegionButtonPlace.Bar)).ToArray() };
            var expected = prior.Items.Select(i => i.Action == RegionAction.Edit ? i with { Action = RegionAction.Save } : i);
            File.WriteAllText(Path.Combine(data, RegionToolbarSettings.FileName), JsonSerializer.Serialize(prior,
                new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } }));
            var next = RegionToolbarSettings.Read(data);
            if (!next.Items.Take(7).SequenceEqual(expected) ||
                !next.Items.Contains(new RegionButton(RegionAction.Translate, RegionButtonPlace.Bar)))
                throw new IOException("Toolbar migration lost existing choices");
            _ = new LanguageWindow("", () => throw new IOException("Unexpected image submission"), null);
            Console.WriteLine("PASS OCR opt-in and fallback, toolbar upgrade and translation dialog construction");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        finally { temp.Delete(true); }
    }
}
