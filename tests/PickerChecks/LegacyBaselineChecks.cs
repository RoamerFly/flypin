using System.IO.Compression;
using System.Xml.Linq;
using FlyPin.Core;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task<string> RunDesktopCase(string directory, CancellationToken stop)
    {
        string data = Path.Combine(directory, "env", "data");
        if (!Path.IsPathFullyQualified(directory) || data != Portable.Data)
            throw new IOException("Expected the isolated desktop case profile");
        string input = Path.Combine(directory, "旧版 FlyPin");
        string old = Directory.CreateDirectory(Path.Combine(input, "env", "data")).FullName;
        string baseline = Path.Combine(old, "baseline.flypin");
        string history = Path.Combine(data, "history");
        const string note = "旧版基准 & <复拍>";
        var taken = new DateTime(2025, 3, 7, 12, 30, 15);

        using var picture = new SKBitmap(48, 24, SKColorType.Bgra8888, SKAlphaType.Premul);
        picture.Erase(SKColors.White);
        picture.SetPixel(16, 12, SKColors.Blue);
        var before = EditorInkRenderer.Png(picture);
        picture.SetPixel(16, 12, SKColors.Red);
        var after = EditorInkRenderer.Png(picture);
        var info = new XElement("ReviewInfo", new XElement("Captured", taken),
            new XElement("Repeated", taken.AddMinutes(2)), new XElement("Note", note), new XElement("Marks"));
        // Build the original single-slot archive without creating a source
        // history directory or a current-format writer lock beside it.
        using (var zip = ZipFile.Open(baseline, ZipArchiveMode.Create))
        {
            using (var xml = zip.CreateEntry("review.xml").Open()) info.Save(xml);
            using (var png = zip.CreateEntry("baseline.png").Open()) png.Write(before);
            using (var png = zip.CreateEntry("retake.png").Open()) png.Write(after);
        }
        var sourceBytes = File.ReadAllBytes(baseline);
        var direct = LoadLegacyBaseline(old);
        if (direct.Path != baseline || !direct.Retake || direct.Note != note)
            throw new IOException("In-place upgrade could not open the old standalone baseline");
        var local = await LegacyReview.Store(history, taken,
            new XElement("ReviewInfo", new XElement("Captured", taken), new XElement("Note", "本机已有"),
                new XElement("Marks")), before, null, stop);
        var localBytes = File.ReadAllBytes(local.Path);

        void CheckHistory(bool imported)
        {
            var (records, errors) = LegacyReview.Scan(history, stop);
            if (errors != 0 || records.Count != (imported ? 2 : 1) ||
                !File.ReadAllBytes(local.Path).SequenceEqual(localBytes) ||
                !File.ReadAllBytes(baseline).SequenceEqual(sourceBytes))
                throw new IOException("Local history or legacy source changed unexpectedly");
            if (!imported) return;
            var copy = records.Single(record => record.Path != local.Path);
            if (!copy.Retake || copy.Note != note || copy.Captured != taken ||
                !File.ReadAllBytes(copy.Path).SequenceEqual(sourceBytes) ||
                !LegacyReview.Load(copy.Path, false).Png.SequenceEqual(before) ||
                !LegacyReview.Load(copy.Path, true).Png.SequenceEqual(after))
                throw new IOException("Legacy note, capture time or image pair lost");
        }

        var transfer = new ProfileTransfer(data);
        async Task Stage(int expected)
        {
            using var draft = transfer.Begin();
            var summary = await StageProfile(draft, input, data, false, true, false, stop);
            if (draft.Count != expected || draft.Replacements != 0 ||
                draft.Changes.Any(name => !name.StartsWith("history/", StringComparison.Ordinal)))
                throw new IOException("Unexpected migration plan: " + summary);
            if (expected != 0) draft.Queue();
        }

        await Stage(1);
        if (!transfer.Pending || Directory.Exists(Path.Combine(old, "history")))
            throw new IOException("Single-slot migration was not queued independently of legacy history");
        CheckHistory(false);
        new ProfileTransfer(data).Activate();
        if (!transfer.CanUndo) throw new IOException("Migration not undoable");
        CheckHistory(true);
        await Stage(0);
        if (transfer.Pending || !transfer.CanUndo) throw new IOException("Duplicate replaced the undo point");

        transfer.UndoOnRestart();
        CheckHistory(true);
        new ProfileTransfer(data).Activate();
        if (transfer.Pending || transfer.CanUndo || transfer.RecoveryRequired)
            throw new IOException("Incomplete migration undo");
        CheckHistory(false);

        // A second copy with a different name must collapse within a fresh
        // batch, even when the destination no longer contains that archive.
        string duplicate = Path.Combine(Directory.CreateDirectory(Path.Combine(old, "history")).FullName,
            "2025--历史副本.flypin");
        File.Copy(baseline, duplicate);
        await Stage(1);
        new ProfileTransfer(data).Activate();
        CheckHistory(true);
        await Stage(0);
        if (transfer.Pending || !File.ReadAllBytes(duplicate).SequenceEqual(sourceBytes))
            throw new IOException("Legacy history copy changed or repeated");
        return "legacy baseline-only profile, note and retake, queue, merge, undo, duplicate suppression and source preservation";
    }
}
