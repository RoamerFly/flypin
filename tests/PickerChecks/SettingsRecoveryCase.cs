using System.Xml.Linq;
using FlyPin.Core;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task<string> CheckSettingsRecovery(string directory, CancellationToken stop)
    {
        string source = Path.Combine(directory, "portable");
        string input = Directory.CreateDirectory(Path.Combine(source, "env", "data")).FullName;
        string data = Directory.CreateDirectory(Path.Combine(directory, "target")).FullName;
        await File.WriteAllTextAsync(Path.Combine(input, "settings.xml"),
            "<Preferences><CloseToTray>true</CloseToTray><GuideMode>1</GuideMode>" +
            "<OpenImagesAsPins>false</OpenImagesAsPins>" +
            "<ChatInstructions>private</ChatInstructions><HistoryLimit>77</HistoryLimit></Preferences>", stop);
        CloseToTrayPreference.Write(input, false);
        OpenAsPins.Write(input, true);
        var guides = new CaptureGuideSettings(GuideMode: 2, MagnifierZoom: 7);
        guides.Store(input);
        var mouse = new SelectionMouseSettings(SelectionMouseAction.Pin, SelectionMouseAction.Save);
        mouse.Store(input);
        var scroll = new LongCaptureSettings(true, true);
        scroll.Store(input);
        var toolbar = RegionToolbarSettings.Defaults with { TextButtons = true };
        Array.Reverse(toolbar.Items);
        toolbar.Store(input);
        OcrCopyPreference.Write(input, true);
        new PinSessionSettings(true, true).Store(input);
        var local = new PinSessionSettings(false, false);
        local.Store(data);
        ThemePreference.Write(data, ThemePreference.DarkIndex);
        CloseToTrayPreference.Write(data, true);
        void Check(string folder)
        {
            if (CloseToTrayPreference.Read(folder) || !OpenAsPins.Read(folder) || HistoryLimits.Read(folder) != 77 ||
                CaptureGuideSettings.Read(folder) != guides || SelectionMouseSettings.Read(folder) != mouse ||
                LongCaptureSettings.Read(folder) != scroll || RegionToolbarSettings.Read(folder).Encode() != toolbar.Encode() ||
                !OcrCopyPreference.Read(folder)) throw new IOException("Desktop preferences did not survive transfer");
        }

        var transfer = new ProfileTransfer(data);
        using (var draft = transfer.Begin())
        {
            var summary = await StageProfile(draft, source, data, true, false, false, stop);
            if (!summary.Contains("长截图") || !summary.Contains("辅助线") ||
                !summary.Contains("直接贴图　开启") || summary.Contains("private"))
                throw new IOException("Incomplete or sensitive folder preview");
            if (draft.Changes.Contains("theme.txt") || draft.Changes.Contains(ProfilePreferences.PinSessionFile))
                throw new IOException("Unspecified settings or local pin policy overwritten");
            draft.Queue();
        }
        transfer.Activate();
        Check(data);
        if (ThemePreference.Read(data) != ThemePreference.DarkIndex || PinSessionSettings.Load(data) != local)
            throw new IOException("Local preferences overwritten");
        transfer.UndoOnRestart();
        transfer.Activate();
        if (!CloseToTrayPreference.Read(data) || OpenAsPins.Read(data) ||
            File.Exists(Path.Combine(data, ProfilePreferences.OpenAsPinsFile)) ||
            File.Exists(Path.Combine(data, ProfilePreferences.MouseFile)))
            throw new IOException("Cannot undo migrated settings");

        var xml = SettingsExport.Create(input);
        var payload = XElement.Load(new MemoryStream(xml));
        if (payload.ToString().Contains("private") || payload.Element("RestoreSession") != null)
            throw new IOException("Backup contains private values");
        using (var draft = transfer.Begin())
        {
            string preview = PrepareSettingsPreview(draft, new MemoryStream(xml));
            Check(draft.Staging);
            if (!preview.Contains("工具栏") || !preview.Contains("长截图") ||
                !preview.Contains("识字后") || !preview.Contains("直接贴图　开启"))
                throw new IOException("Incomplete settings preview");
        }
        payload.Element("FlyPinSelectionMouse")!.Value = """{"DoubleClick":998,"MiddleClick":0}""";
        using var invalid = new MemoryStream();
        payload.Save(invalid);
        invalid.Position = 0;
        using var bad = transfer.Begin();
        try { PrepareSettingsPreview(bad, invalid); }
        catch (InvalidDataException) { return "desktop overrides, local settings, undo, backup and bad enum"; }
        throw new IOException("Accepted unknown selection action");
    }
}
