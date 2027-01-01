using Avalonia;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    [STAThread]
    public static int Main()
    {
        var temp = Directory.CreateTempSubdirectory("FlyPin-RegionMedia-");
        try
        {
            Portable.Data = temp.FullName;
            AppBuilder.Configure<Program>().UsePlatformDetect().SetupWithoutStarting();
            var saved = RegionToolbarSettings.Defaults;
            RegionAction[] previous = [RegionAction.Copy, RegionAction.Pin, RegionAction.Ocr, RegionAction.Ask,
                RegionAction.Annotate, RegionAction.QuickSave, RegionAction.Edit, RegionAction.Translate];
            saved = saved with { Items = previous.Reverse().Select(a => new RegionButton(a, RegionButtonPlace.Bar)).ToArray() };
            var expected = saved.Items.Select(i => i.Action == RegionAction.Edit ? i with { Action = RegionAction.Save } : i);
            File.WriteAllText(Path.Combine(temp.FullName, RegionToolbarSettings.FileName),
                JsonSerializer.Serialize(saved, new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } }));
            var layout = RegionToolbarSettings.Read(temp.FullName);
            if (layout.Items.Length != RegionToolbarSettings.Defaults.Items.Length || !layout.Items.Take(8).SequenceEqual(expected) ||
                !layout.Items.Any(item => item.Action == RegionAction.Scroll && item.Place == RegionButtonPlace.Bar))
                throw new IOException("Invalid selection toolbar migration");
            using var frame = new RenderTargetBitmap(new PixelSize(800, 600));
            var selection = new PixelRect(64, 48, 240, 166);
            RegionAction? choice = null;
            PixelRect? accepted = null;
            var picker = new RegionPicker(frame, r => accepted = r) {
                Focusable = true, toolbar = layout, regionAction = kind => choice = kind, recalled = selection
            };
            void KeyAction(Key key, KeyModifiers modifiers, RegionAction? expect)
            {
                choice = null;
                accepted = null;
                bool handled = picker.HandleActionKey(new KeyEventArgs {
                    RoutedEvent = KeyDownEvent, Key = key, KeyModifiers = modifiers
                });
                if (handled != expect.HasValue || choice != expect || accepted != (expect == null ? null : selection))
                    throw new IOException($"Unexpected region action {key} / {modifiers}");
            }
            KeyAction(Key.L, KeyModifiers.None, RegionAction.Scroll);
            KeyAction(Key.L, KeyModifiers.Shift, null);
            if (!picker.ChooseAction(RegionAction.ScrollHorizontal) || choice != RegionAction.ScrollHorizontal ||
                accepted != selection) throw new IOException("Explicit horizontal scroll command unavailable");
            KeyAction(Key.G, KeyModifiers.None, RegionAction.Record);
            picker.depth = 1;
            KeyAction(Key.G, KeyModifiers.None, null);
            picker.depth = 0;
            picker.mode = CaptureShapeMode.Ellipse;
            KeyAction(Key.L, KeyModifiers.None, null);
            picker.mode = CaptureShapeMode.Rectangle;
            picker.combinedDisplay = true;
            KeyAction(Key.G, KeyModifiers.None, null);
            if (MediaRoute.Resolve(RegionAction.Record, true, false) != new MediaRoute(null,true,true) ||
                MediaRoute.Resolve(RegionAction.ScrollHorizontal,true,false) != new MediaRoute(true,false,false) ||
                MediaRoute.Resolve(RegionAction.Scroll,true,true) != new MediaRoute(false,false,true) ||
                MediaRoute.Resolve(RegionAction.Record,false,true) != new MediaRoute(null,true,false))
                throw new IOException("Unexpected media authorization");
            var scaled = MediaRegionConfirmation.Map(frame.PixelSize, selection, new PixelSize(400, 900));
            if (scaled != new PixelRect(32, 72, 120, 249)) throw new IOException("Wrong region mapping " + scaled);
            try
            {
                MediaRegionConfirmation.Map(frame.PixelSize, new PixelRect(799,0,10,30), frame.PixelSize);
                throw new InvalidOperationException("Out-of-bounds region accepted");
            }
            catch (IOException) { }
            Console.WriteLine("PASS selection L/G and explicit horizontal scroll, layout migration, source limits and portal mapping");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        finally { temp.Delete(true); }
    }
}
