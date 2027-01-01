using System.Text.Json;
using FlyPin.Core;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task<string> CheckDesktopPinRecovery(string directory, CancellationToken stop)
    {
        string root = Path.Combine(directory, "pin-import-" + Guid.NewGuid().ToString("N"));
        string source = Directory.CreateDirectory(Path.Combine(root, "来源", "env", "data")).FullName;
        string local = Directory.CreateDirectory(Path.Combine(root, "本机")).FullName;
        const string saved = "pin-prototype", session = "auto-pins";
        string photo = Guid.NewGuid().ToString("N"), text = Guid.NewGuid().ToString("N");
        string existing = Guid.NewGuid().ToString("N"), card = Guid.NewGuid().ToString("N");
        string Place(string folder, string group, string id) =>
            Path.Combine(Directory.CreateDirectory(Path.Combine(folder, group)).FullName, id);
        byte[] layout = JsonSerializer.SerializeToUtf8Bytes(new { X = 4, Y = 7, Scale = 1 });
        byte[] hidden = JsonSerializer.SerializeToUtf8Bytes(new
        {
            X = 10, Y = 15, Scale = 1, Title = "示例", Groups = new[] { "原组" }, GroupHidden = true, Opacity = .8
        });
        string image = Place(source, saved, photo);
        using var pixels = new SKBitmap(32, 20);
        pixels.Erase(SKColors.Green);
        byte[] png = EditorInkRenderer.Png(pixels);
        var mark = new PinMark(PinTool.Box, 0xFFCC3300, 2, [new(1, 1), new(26, 18)]);
        byte[] ink = JsonSerializer.SerializeToUtf8Bytes(new { Marks = new[] { mark }, Hidden = false });
        File.WriteAllBytes(image + ".png", png);
        File.WriteAllBytes(image + ".ink", ink);
        File.WriteAllBytes(image + ".json", hidden);
        void WriteText(string prefix, string value)
        {
            File.WriteAllText(prefix + ".text", value);
            File.WriteAllBytes(prefix + ".json", layout);
        }
        WriteText(Place(source, session, text), "自动会话");
        WriteText(Place(source, session, existing), "同编号来源");
        string prior = Place(local, saved, existing);
        WriteText(prior, "本机保留");
        string files = Place(source, saved, card);
        string foreign = OperatingSystem.IsWindows() ? "/home/fixture/example" : @"D:\fixture\example";
        File.WriteAllBytes(files + ".files", JsonSerializer.SerializeToUtf8Bytes(new[] { foreign }));
        File.WriteAllBytes(files + ".json", layout);
        PinWindow.ReopenData Record(string label) => new(null, false, label, null, layout, null);
        ClosedPinStore.Save(local, [Record("本机关闭")]);
        ClosedPinStore.Save(source, [Record("来源关闭"), Record("本机关闭")]);
        var transfer = new ProfileTransfer(local);
        async Task Stage()
        {
            using var draft = transfer.Begin();
            var preview = await StageProfile(draft, source, local, false, false, true, stop);
            if (draft.Count != 8 || draft.Replacements != 1 || !preview.Contains("纯文字") ||
                draft.Changes.Any(name => name.Contains(existing)) ||
                !draft.Changes.Contains($"{session}/{text}.text") || !draft.Changes.Contains($"{saved}/{photo}.ink"))
                throw new IOException("Unexpected desktop pin changes " + preview);
            draft.Queue();
        }
        await Stage();
        string target = Path.Combine(local, saved, photo);
        if (File.Exists(target + ".json") || ClosedPinStore.Load(local).Count != 1)
            throw new IOException("Preview touched local pins");
        // A new local layer in the other store must block the whole commit.
        string collision = Path.Combine(local, saved, text + ".ink");
        File.WriteAllBytes(collision, ink);
        try
        {
            transfer.Activate();
            throw new InvalidOperationException("Late local layer was not protected");
        }
        catch (IOException) when (transfer.Pending && File.ReadAllBytes(collision).SequenceEqual(ink)) { }
        transfer.CancelPending();
        File.Delete(collision);

        await Stage();
        new ProfileTransfer(local).Activate();
        string automatic = Path.Combine(local, session, text);
        string converted = Path.Combine(local, saved, card + ".text");
        if (!transfer.CanUndo || File.ReadAllText(prior + ".text") != "本机保留" ||
            File.ReadAllText(converted) != foreign || File.ReadAllText(automatic + ".text") != "自动会话" ||
            !File.ReadAllBytes(target + ".json").SequenceEqual(hidden) ||
            !File.ReadAllBytes(target + ".ink").SequenceEqual(ink) ||
            !File.ReadAllBytes(target + ".png").SequenceEqual(png) ||
            !ClosedPinStore.Load(local).Select(r => r.Text).SequenceEqual(["来源关闭", "本机关闭"]))
            throw new IOException("Lost layout, local priority, queue order or content");
        using (var repeat = transfer.Begin())
        {
            await StageProfile(repeat, source, local, false, false, true, stop);
            if (repeat.Count != 0) throw new IOException("Repeated desktop import duplicated pins");
        }
        File.WriteAllBytes(target + ".json", layout);
        transfer.UndoOnRestart();
        new ProfileTransfer(local).Activate();
        if (File.Exists(automatic + ".json") || File.Exists(automatic + ".text") || File.Exists(converted) ||
            !File.ReadAllBytes(target + ".ink").SequenceEqual(ink) || !File.ReadAllBytes(target + ".png").SequenceEqual(png) ||
            !File.ReadAllBytes(target + ".json").SequenceEqual(layout) || !File.ReadAllBytes(image + ".json").SequenceEqual(hidden) ||
            ClosedPinStore.Load(local).Single().Text != "本机关闭" || ClosedPinStore.Load(source).Count != 2)
            throw new IOException("Undo lost an edited pin or modified the source");
        new PinSessionSettings(false, false).Store(local);
        using var disabled = transfer.Begin();
        await StageProfile(disabled, source, local, false, false, true, stop);
        if (disabled.Changes.Any(name => !name.StartsWith(saved + "/", StringComparison.Ordinal)) || disabled.Count != 2)
            throw new IOException("Disabled recovery still staged session pins");
        return "desktop pins, manual and automatic stores, path fallback, late collision, local-first merge and grouped undo";
    }
}
