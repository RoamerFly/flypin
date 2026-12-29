#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal Task CheckRecordCuePaintWin(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        if (app.MainWindow != this || !workbench || canReactivate || registered.Count != 0 ||
            tray != null || source != null || capturing || editingVideo || app.Windows.Any(w => w.IsVisible) ||
            Portable.Data != Path.Combine(Root, "env", "data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Expected isolated Windows workbench");

        // Synthetic events only. Run the real mapping, shortcut state machine,
        // projection and PNG decoder without starting the input sampler or recorder.
        const int width = 960, height = 880;
        var area = new PixelRect(-1024, -30, 1024, 960);
        var region = new PixelRect(32, 40, width, height);
        PixelPoint At(int x, int y) => DesktopCapture.RecordingClicks.Map(area, region, area.Size,
            new PixelPoint(area.X + region.X + x, area.Y + region.Y + y)) ?? throw new IOException("Outside fixture");
        string folder = Directory.CreateDirectory(Path.Combine(Root, "cue-track")).FullName;
        string Snapshot(int frame) => Path.Combine(folder, $"ink-{frame:D10}.png");
        var commands = new RecordingShortcutCues();
        commands.Next(true, false, false, false, false, _ => false);
        string label = commands.Next(true, false, true, false, false, key => key.Text == "C")
            ?? throw new IOException("Missing synthetic command");
        using var ink = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        ink.Erase(SKColors.Transparent);
        for (int y = 8; y < 22; y++)
            for (int x = 8; x < 13; x++) ink.SetPixel(x, y, SKColors.Red);
        using var encoded = ink.Encode(SKEncodedImageFormat.Png, 100);
        byte[] persistent = encoded.ToArray();
        var track = new RecordingCueTrack(folder, region.Size,
            () => RecordingCuePainter.Paint(width, height, null, null, false, null));
        track.Attach();
        track.Publish(0, persistent);
        track.Insert(1, At(150, 170), false, null);
        track.Insert(2, At(218, 200), true, null);
        track.Insert(3, null, false, label);
        track.Insert(3, At(width / 2, height - 30), true, null);

        // 5aa87bb RecordingCues.Paint and Aurora.OverlayMint specify an unscaled
        // 30 px ellipse, 3 px stroke and no outer dark stroke.
        static bool Ring(SKBitmap image, int x, int y, SKColor color)
        {
            int[] stroke = [-16, -15, -14, 14, 15, 16];
            return image.GetPixel(x, y).Alpha == 0 &&
                Enumerable.Range(-19, 39).Where(d => image.GetPixel(x+d, y).Alpha > 128).SequenceEqual(stroke) &&
                Enumerable.Range(-19, 39).Where(d => image.GetPixel(x, y+d).Alpha > 128).SequenceEqual(stroke) &&
                new[] { -15, 15 }.All(d => image.GetPixel(x+d, y) == color && image.GetPixel(x, y+d) == color) &&
                new[] { -17, -13, 13, 17 }.All(d => image.GetPixel(x+d, y).Alpha < 20);
        }
        var mint = new SKColor(124, 238, 192);
        var gold = new SKColor(255, 215, 0);
        using var left = SKBitmap.Decode(Snapshot(1));
        using var right = SKBitmap.Decode(Snapshot(2));
        Check(Ring(left, 150, 170, mint) && Ring(right, 218, 200, gold) &&
            right.GetPixel(165, 170).Alpha == 0, "F09-14 fixed 30 px mint and gold rings, 3 px stroke");

        // The next projection contains the keycap alone. Retain it as evidence
        // outside the timeline, which must drop future projections on pause.
        string keyOnly = Directory.GetFiles(folder, "ink-*.png").Order(StringComparer.Ordinal)
            .First(path => string.CompareOrdinal(path, Snapshot(3)) > 0);
        File.Copy(keyOnly, Path.Combine(Root, "keycap.png"));
        using var cap = SKBitmap.Decode(keyOnly);
        int[] span = Enumerable.Range(0, width).Where(x => cap.GetPixel(x, height-25).Alpha > 180).ToArray();
        var fill = cap.GetPixel(width/2, height-15);
        Check(span.Length is > 35 and < 120 && span.SequenceEqual(Enumerable.Range((width-span.Length)/2, span.Length)) &&
            Enumerable.Range(0, height).Where(y => cap.GetPixel(width/2, y).Alpha > 180)
                .SequenceEqual(Enumerable.Range(height-39, 29)) &&
            fill.Alpha == 232 && Math.Abs(fill.Red-9) <= 1 && Math.Abs(fill.Green-42) <= 1 && Math.Abs(fill.Blue-41) <= 1 &&
            cap.Pixels.Any(p => p.Red > 160 && p.Green > 160 && p.Blue > 160 && p.Alpha > 220),
            $"F09-14 centered keycap, 29 px high, 10 px inset, white command ({span.Length}px, fill {fill})");
        using var overlap = SKBitmap.Decode(Snapshot(3));
        var under = overlap.GetPixel(width/2, height-15);
        Check(overlap.GetPixel(width/2, height-45) == gold && under.Alpha == 255 &&
            Math.Abs(under.Red-31) <= 2 && Math.Abs(under.Green-58) <= 2 && Math.Abs(under.Blue-37) <= 2,
            $"F09-14 translucent keycap above simultaneous right click ({under})");

        track.Pause(4);
        using var paused = SKBitmap.Decode(Snapshot(4));
        Check(File.ReadAllBytes(Snapshot(4)).SequenceEqual(persistent) && paused.GetPixel(10, 10) == SKColors.Red &&
            paused.GetPixel(width/2, height-15).Alpha == 0 &&
            Directory.GetFiles(folder, "ink-*.png").All(path => string.CompareOrdinal(path, Snapshot(4)) <= 0),
            "F09-14 pause removes click and shortcut projections, retaining original annotation PNG");
        track.Insert(5, At(90, 70), false, null);
        using var resumed = SKBitmap.Decode(Snapshot(5));
        Check(Ring(resumed, 90, 70, mint) && resumed.GetPixel(10, 10) == SKColors.Red &&
            resumed.GetPixel(width/2, height-15).Alpha == 0, "F09-14 resume cannot restore a paused command");

        string longLabel = commands.Next(true, false, true, true, false, key => key.Text == "Page Down")
            ?? throw new IOException("Missing synthetic navigation command");
        byte[] Tiny(int w, int h, PixelPoint? at = null) => RecordingCuePainter.Paint(w, h, null, at, false, longLabel);
        using var narrow = SKBitmap.Decode(Tiny(53, 100));
        using var shallow = SKBitmap.Decode(Tiny(162, 41));
        using var tinyRing = SKBitmap.Decode(Tiny(40, 40, new PixelPoint(20, 20)));
        Check(narrow.Pixels.All(p => p.Alpha == 0) && shallow.Pixels.All(p => p.Alpha == 0) &&
            Ring(tinyRing, 20, 20, mint), "F09-14 below 54x42 only the click is drawn");
        byte[] boundary = Tiny(54, 42);
        File.WriteAllBytes(Path.Combine(Root, "narrow.png"), boundary);
        using var compact = SKBitmap.Decode(boundary);
        Check(Enumerable.Range(0, 54).Where(x => compact.GetPixel(x, 17).Alpha > 180)
                .SequenceEqual(Enumerable.Range(8, 38)) &&
            compact.Pixels.Any(p => p.Red > 160 && p.Green > 160 && p.Blue > 160 && p.Alpha > 220) &&
            Enumerable.Range(0, 42).All(y => compact.GetPixel(6, y).Alpha == 0 && compact.GetPixel(47, y).Alpha == 0),
            "F09-14 at 54x42 the long command fits inside 8 px margins");
        return Task.CompletedTask;
    }
}
#endif
