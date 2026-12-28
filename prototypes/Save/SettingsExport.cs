using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using FlyPin.Core;

namespace FlyPin.Desktop;

internal static class SettingsExport
{
    private static readonly string[] KeyFields =
        ["CaptureKey", "PinKey", "DelayKey", "RestoreKey", "ClosePinsKey", "CopyKey"];

    // Directory migration overlays only present settings on the legacy XML.
    // A standalone backup carries the complete set of effective preferences.
    internal static XElement Fields(string data, bool explicitOnly)
    {
        bool Has(string name)
        {
            var file = new FileInfo(Path.Combine(data, name));
            if (file.LinkTarget != null || Directory.Exists(file.FullName) ||
                file.Exists && file.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException($"设置文件 {name} 不能是链接或目录。");
            return file.Exists;
        }

        Has("settings.xml");
        var legacy = LegacyPreferences.Load(data);
        bool Include(string name, params string[] old) =>
            Has(name) || !explicitOnly || old.Any(k => legacy.Element(k) != null);

        var xml = new XElement("Preferences");
        if (Include("theme.txt"))
            xml.Add(new XElement("Theme", ThemePreference.Read(data) switch
            {
                ThemePreference.SystemIndex => "System",
                ThemePreference.LightIndex => "Light",
                ThemePreference.DarkIndex => "Dark",
                _ => throw new InvalidDataException("界面主题无法识别。")
            }));
        if (Include(ProfilePreferences.CloseToTrayFile))
            xml.Add(new XElement("CloseToTray", CloseToTrayPreference.Read(data)));
        if (Include(ProfilePreferences.OpenAsPinsFile))
            xml.Add(new XElement(ProfilePreferences.OpenAsPinsField, SaveWindow.OpenAsPins.Read(data)));
        if (Include(ProfilePreferences.DisplayPrivacyFile))
            xml.Add(new XElement(ProfilePreferences.DisplayPrivacyField, DesktopWindowPrivacy.Preference.Read(data)));
        if (Include(ProfilePreferences.RegionReleaseFile))
            xml.Add(new XElement(ProfilePreferences.RegionReleaseField, RegionReleasePreference.Read(data)));
        bool global = Include("global-f1");
        if (Include(ShortcutProfile.FileName) || global)
        {
            var keys = ShortcutProfile.Read(data);
            if (keys.Any(k => k == null || k.Any(char.IsControl)) || JsonSerializer.SerializeToUtf8Bytes(keys).Length > 4096)
                throw new InvalidDataException("快捷键设置无效，请重新设置。");
            var bindings = ShortcutProfile.Parse(keys);
            if (global)
                xml.Add(new XElement("Hotkeys", ReadSwitch(data, "global-f1") ??
                    (bindings.Count > 0 && legacy.Value("Hotkeys")?.Trim() is not ("false" or "0"))));
            // Preserve explicit unbindings instead of reinstalling the legacy defaults.
            xml.Add(KeyFields.Select((name, i) => new XElement(name, keys[i])));
        }
        if (Include("pause-fullscreen"))
            xml.Add(new XElement("PauseFullscreen", ReadSwitch(data, "pause-fullscreen") ??
                (legacy.Value("PauseFullscreen") == "true")));
        if (Include(HistoryLimits.LimitFile(false)))
            xml.Add(new XElement("HistoryLimit", HistoryLimits.Read(data)));
        if (Include(HistoryLimits.LimitFile(true)))
            xml.Add(new XElement("RegionHistoryLimit", HistoryLimits.Read(data, regions: true)));
        if (Include("capture-setup.json"))
        {
            var capture = CapturePlan.Read(data);
            xml.Add(new XElement("CaptureSetup",
                new XElement("Placement", capture.Placement),
                new XElement("X", capture.X), new XElement("Y", capture.Y),
                new XElement("Width", capture.Width), new XElement("Height", capture.Height),
                new XElement("LockRatio", capture.LockRatio), new XElement("DelaySeconds", capture.Seconds)));
        }
        if (Include("quick-save.json")) xml.Add(SaveWindow.QuickExportFields(data));
        if (Include(ProfilePreferences.GuideFile, "GuideMode", "GuideCursor", "GuideCenter", "GuideEdges",
            "GuideThirds", "GuideMagnifier", "MagnifierZoom", "CaptureDetectElements", "NestedCaptureCursor"))
            xml.Add(new XElement("FlyPinCaptureGuides", JsonSerializer.Serialize(CaptureGuideSettings.Read(data))));
        if (Include(ProfilePreferences.MouseFile, "CaptureDoubleClick", "CaptureMiddleClick"))
            xml.Add(new XElement("FlyPinSelectionMouse", JsonSerializer.Serialize(SelectionMouseSettings.Read(data))));
        if (Include(ProfilePreferences.ToolbarFile, "CaptureTextButtons", "CaptureCursor", "CaptureToolbarLayout"))
            xml.Add(new XElement("FlyPinRegionToolbar", RegionToolbarSettings.Read(data).Encode()));
        if (Include(ProfilePreferences.LongCaptureFile, "LongHorizontal", "LongTrimReverse", "LongIncludeCursor", "LongShortcuts"))
            xml.Add(new XElement("FlyPinLongCapture", JsonSerializer.Serialize(LongCaptureSettings.Read(data))));
        if (Include(ProfilePreferences.OcrCopyFile))
            xml.Add(new XElement("OcrDirectCopy", OcrCopyPreference.Read(data)));
        if (explicitOnly && Has(ProfilePreferences.PinSessionFile))
        {
            var pin = PinSessionSettings.Load(data);
            xml.Add(new XElement("RestoreSession", pin.RestoreSession), new XElement("ConfirmPinClose", pin.ConfirmPinClose));
        }
        return xml;
    }

    internal static void ValidatePages(string staging)
    {
        bool Has(string name) => File.Exists(Path.Combine(staging, name));
        if (Has(ProfilePreferences.GuideFile)) _ = CaptureGuideSettings.Read(staging);
        if (Has(ProfilePreferences.MouseFile)) _ = SelectionMouseSettings.Read(staging);
        if (Has(ProfilePreferences.ToolbarFile)) _ = RegionToolbarSettings.Read(staging);
        if (Has(ProfilePreferences.LongCaptureFile)) _ = LongCaptureSettings.Read(staging);
        if (Has(ProfilePreferences.OcrCopyFile)) _ = OcrCopyPreference.Read(staging);
    }

    internal static byte[] Create(string data)
    {
        var xml = Fields(data, explicitOnly: false);
        using var output = new MemoryStream();
        using (var writer = XmlWriter.Create(output, new XmlWriterSettings {
            Encoding = new UTF8Encoding(false, true), Indent = true, NewLineChars = "\n"
        })) xml.Save(writer);
        return output.ToArray();
    }

    private static bool? ReadSwitch(string data, string name)
    {
        try
        {
            using var stream = File.OpenRead(Path.Combine(data, name));
            int value = stream.ReadByte();
            if (value is not ('0' or '1') || stream.ReadByte() != -1)
                throw new InvalidDataException("快捷键开关设置无效，请重新设置。");
            return value == '1';
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }
}

public partial class SaveWindow
{
    // Use the editor's private QuickOptions and name validator without changing
    // Portable.Data or resolving a relative / foreign path on this machine.
    internal static XElement[] QuickExportFields(string data)
    {
        QuickOptions options;
        try
        {
            using var input = File.OpenRead(Path.Combine(data, "quick-save.json"));
            if (input.Length > 65536) throw new InvalidDataException("快速保存配置过大。");
            options = JsonSerializer.Deserialize<QuickOptions>(input)
                ?? throw new InvalidDataException("请重新设置快速保存。");
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            var old = LegacyPreferences.Load(data);
            options = new(old.Value("QuickFolder") ?? "", old.Value("QuickName") ?? QuickOptions.Defaults.Template,
                old.Value("QuickOverwrite") == "true", old.Value("QuickNotify") != "false");
        }
        if (options.Folder is not { Length: <= 4096 } || options.Folder.Any(char.IsControl) ||
            options.Folder.Contains("://", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(options.Template) ||
            options.Template.Any(char.IsControl) || options.Template.AsSpan().IndexOfAny('/', '\\') >= 0 ||
            Path.GetExtension(options.Template).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or
                ".gif" or ".bmp" or ".tif" or ".tiff"))
            throw new InvalidDataException("快速保存目录或文件名模板无效。");
        options.Name(320, 180, DateTime.Now);
        return [new XElement("QuickFolder", options.Folder), new XElement("QuickName", options.Template),
            new XElement("QuickOverwrite", options.Overwrite), new XElement("QuickNotify", options.Notify)];
    }
}
