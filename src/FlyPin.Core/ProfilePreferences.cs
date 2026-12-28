using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace FlyPin.Core;

// Shared by legacy XML import, the desktop editor and its saved capture plan.
public static class CaptureDelay
{
    private const string Invalid = "延时应在 0 到 60 秒之间，精确到 0.1 秒。";

    public static decimal Validate(decimal seconds) =>
        seconds is >= 0 and <= 60 && seconds % 0.1m == 0 ? seconds : throw new InvalidDataException(Invalid);

    public static decimal Parse(string? text, CultureInfo? culture = null)
    {
        string value = text?.Trim() ?? "";
        if (culture != null && culture.NumberFormat.NumberDecimalSeparator != ".")
            value = value.Replace(culture.NumberFormat.NumberDecimalSeparator, ".", StringComparison.Ordinal);
        int point = value.IndexOf('.');
        // Ignore trailing zeroes from XML serializers, but never round a
        // value with finer precision to a different delay.
        if (value.Contains('\0') || (point >= 0 && value.TrimEnd('0').Length > point + 2) ||
            !decimal.TryParse(value, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out var seconds))
            throw new InvalidDataException(Invalid);
        return Validate(seconds);
    }

    public static int LegacyDefault(string? text)
    {
        int seconds = text == null ? 3 : HistoryLimits.Parse(text);
        return seconds <= 30 ? seconds : throw new InvalidDataException("旧版默认延时超出范围。");
    }
}

public static class ProfilePreferences
{
    public const string DisplayPrivacyFile = "capture-privacy";
    public const string DisplayPrivacyField = "HideFromCapture";
    public const string CloseToTrayFile = "close-to-tray";
    public const string OpenAsPinsFile = "open-as-pins";
    public const string OpenAsPinsField = "OpenImagesAsPins";
    public const string RegionReleaseFile = "region-release-toolbar";
    public const string RegionReleaseField = "CaptureToolbarOnRelease";
    public const string PinSessionFile = "pin-session-settings.json";
    public const string OcrCopyFile = "ocr-direct-copy";
    public const string GuideFile = "capture-guides.json";
    public const string MouseFile = "selection-mouse.json";
    public const string ToolbarFile = "region-toolbar.json";
    public const string LongCaptureFile = "long-capture.json";
    private static readonly Dictionary<string, string> DesktopPages = new(StringComparer.Ordinal)
    {
        ["FlyPinCaptureGuides"] = GuideFile, ["FlyPinSelectionMouse"] = MouseFile,
        ["FlyPinRegionToolbar"] = ToolbarFile, ["FlyPinLongCapture"] = LongCaptureFile
    };
    private static readonly HashSet<string> PinFields = ["RestoreSession", "ConfirmPinClose"];
    private static readonly string[] Keys = ["CaptureKey", "PinKey", "DelayKey", "RestoreKey", "ClosePinsKey", "CopyKey"];
    private static readonly string[] Defaults = ["F1", "Ctrl+2", "Alt+1", "Ctrl+3", "Alt+2", ""];
    private static readonly HashSet<string> Settings = [
        "Theme", "CloseToTray", OpenAsPinsField, DisplayPrivacyField, RegionReleaseField,
        "HistoryLimit", "RegionHistoryLimit", "Hotkeys", "PauseFullscreen",
        "QuickFolder", "QuickName", "QuickOverwrite", "QuickNotify", "SaveFolder", "CaptureSetup", "Delay",
        "OcrDirectCopy", .. DesktopPages.Keys, .. Keys, .. PinFields
    ];
    private static readonly HashSet<string> Capture = ["Placement", "X", "Y", "Width", "Height", "LockRatio", "DelaySeconds"];
    private static readonly HashSet<string> Places = ["LastFolder", "DefaultFolder", "LastFormat", "Recent", "Favorites"];

    // Only reconstruct settings consumed by the desktop client. Never copy the
    // Windows preferences file or materialize unrelated values from it.
    public static IReadOnlyDictionary<string, byte[]> Prepare(string sourceData) => Prepare(sourceData, null);

    public static IReadOnlyDictionary<string, byte[]> Prepare(string sourceData, string? currentData,
        XElement? overrides = null)
    {
        var prefs = Read(sourceData, "settings.xml", "Preferences", Settings, 8_388_608);
        // Merge the explicitly stored desktop fields before interpreting any
        // obsolete value. Unspecified choices must leave the target intact.
        if (overrides != null)
        {
            prefs ??= new XElement("Preferences");
            foreach (var field in overrides.Elements())
            {
                if (field.Name.NamespaceName != "" || !Settings.Contains(field.Name.LocalName))
                    throw new InvalidDataException("无法迁移未知配置。");
                prefs.Element(field.Name)?.Remove();
                prefs.Add(new XElement(field));
            }
        }
        var places = Read(sourceData, "image-save.xml", "ImageSaveHistory", Places, 65_536);
        return ConvertSettings(prefs, places, currentData);
    }

    // A single settings file cannot import a neighbouring history file,
    // change the pin lifecycle or replace the list of favourite directories.
    public static IReadOnlyDictionary<string, byte[]> PrepareSettings(Stream input)
    {
        var fields = new HashSet<string>(Settings, StringComparer.Ordinal);
        fields.Remove("SaveFolder");
        fields.ExceptWith(PinFields);
        return ConvertSettings(Decode(input, "Preferences", fields, 8_388_608), null, null);
    }

    private static IReadOnlyDictionary<string, byte[]> ConvertSettings(
        XElement? prefs, XElement? places, string? currentData)
    {
        var result = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        string? Field(string key) => prefs?.Element(key)?.Value;
        bool Has(params string[] names) => names.Any(key => Field(key) != null);
        void Text(string file, string value) => result.Add(file, Encoding.UTF8.GetBytes(value));

        if (Field("Theme")?.Trim() is string theme)
        {
            if (theme is not ("System" or "Light" or "Dark")) throw new InvalidDataException("旧版主题无法识别。");
            Text("theme.txt", theme);
        }
        foreach (var (key, regions) in new[] { ("HistoryLimit", false), ("RegionHistoryLimit", true) })
            if (Field(key) is string count)
                Text(HistoryLimits.LimitFile(regions), HistoryLimits.Parse(count).ToString(CultureInfo.InvariantCulture));

        // Keep file names fixed. The editor also validates each page with
        // its native reader in the isolated draft before offering any change.
        foreach (var (key, file) in DesktopPages)
        {
            if (Field(key) is not string json) continue;
            if (Encoding.UTF8.GetByteCount(json) > 4096) throw new InvalidDataException("截图设置过大。");
            using var page = JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
            if (page.RootElement.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("截图设置格式无效。");
            Text(file, json);
        }
        if (Field("OcrDirectCopy") is string ocr) Text(OcrCopyFile, Flag(ocr) ? "1" : "0");
        if (Field(DisplayPrivacyField) is string privacy) Text(DisplayPrivacyFile, Flag(privacy) ? "1" : "0");
        if (Field("CloseToTray") is string tray) Text(CloseToTrayFile, Flag(tray) ? "1" : "0");
        if (Field(OpenAsPinsField) is string asPins) Text(OpenAsPinsFile, Flag(asPins) ? "1" : "0");
        if (Field(RegionReleaseField) is string toolbar) Text(RegionReleaseFile, Flag(toolbar) ? "1" : "0");
        if (Field("Hotkeys") is string enabled) Text("global-f1", Flag(enabled) ? "1" : "0");
        if (Field("PauseFullscreen") is string pause) Text("pause-fullscreen", Flag(pause) ? "1" : "0");
        if (Has("RestoreSession", "ConfirmPinClose") && PinSession(prefs!, currentData) is { } session)
            result.Add(PinSessionFile, session);
        if (Has(Keys) || Field("Hotkeys") != null)
        {
            // The desktop registrar checks chord syntax, aliases and collisions.
            var keys = Keys.Select((key, i) => Field(key) ?? Defaults[i]).ToArray();
            var json = JsonSerializer.SerializeToUtf8Bytes(keys);
            if (json.Length > 4096 || keys.Any(k => k.Any(char.IsControl)))
                throw new InvalidDataException("旧版快捷键格式无效。");
            result.Add("shortcuts.json", json);
        }
        if (Has("QuickFolder", "QuickName", "QuickOverwrite", "QuickNotify"))
        {
            string template = Field("QuickName") ?? "FlyPin_$yyyy-MM-dd_HH-mm-ss$.png";
            if (string.IsNullOrWhiteSpace(template) || template.Length > 512 ||
                template.Any(char.IsControl) || template.AsSpan().IndexOfAny('/', '\\') >= 0 ||
                Path.GetExtension(template).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".tif" or ".tiff"))
                throw new InvalidDataException("旧版快速保存模板无效。");
            result.Add("quick-save.json", JsonSerializer.SerializeToUtf8Bytes(new {
                Folder = Folder(Field("QuickFolder") ?? ""), Template = template,
                Overwrite = Flag(Field("QuickOverwrite") ?? "false"), Notify = Flag(Field("QuickNotify") ?? "true")
            }));
        }
        if (Has("CaptureSetup", "Delay"))
            result.Add("capture-setup.json", CaptureOptions(prefs!));
        if (places != null || !string.IsNullOrWhiteSpace(Field("SaveFolder")))
        {
            string? preferred = places?.Element("DefaultFolder")?.Value ?? Field("SaveFolder");
            string last = Folder(places?.Element("LastFolder")?.Value ?? "");
            string format = (places?.Element("LastFormat")?.Value ?? ".png").Trim().ToLowerInvariant();
            if (format is not (".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".tif" or ".tiff" or ".pdf"))
                throw new InvalidDataException("旧版图片保存格式无效。");
            XElement List(string name) => new(name, places?.Element(name)?.Elements("string")
                .Select(path => new XElement("string", Folder(path.Value))));
            var image = new XElement("ImageSaveHistory", new XElement("LastFolder", last),
                preferred == null ? null : new XElement("DefaultFolder", Folder(preferred)),
                new XElement("LastFormat", format), List("Recent"), List("Favorites")).ToString(SaveOptions.DisableFormatting);
            if (image.Length > 65_536) throw new InvalidDataException("旧版保存记录过大。");
            Text("image-save.xml", image);
        }
        return result;
    }

    private static byte[]? PinSession(XElement source, string? currentData)
    {
        // The desktop file always contains both choices. Earlier XML may
        // contain just one, in which case only fill in the missing choice.
        XElement? local = null;
        if (currentData != null)
        {
            string path = Path.Combine(currentData, PinSessionFile);
            if (new FileInfo(path).LinkTarget != null || Directory.Exists(path))
                throw new IOException("本机贴图会话设置不能是链接或目录。");
            if (File.Exists(path)) return null;
            local = Read(currentData, "settings.xml", "Preferences", PinFields, 8_388_608);
            if (!PinFields.Any(key => source.Element(key) != null && local?.Element(key) == null))
                return null;
        }
        bool Value(string key, bool fallback) => (local?.Element(key) ?? source.Element(key)) is { } element
            ? Flag(element.Value) : fallback;
        return JsonSerializer.SerializeToUtf8Bytes(new {
            RestoreSession = Value("RestoreSession", true),
            ConfirmPinClose = Value("ConfirmPinClose", false)
        });
    }

    private static bool Flag(string value) => value.Trim() switch
    {
        "true" or "1" => true,
        "false" or "0" => false,
        _ => throw new InvalidDataException("旧版设置开关无效。")
    };

    // Keep foreign paths for the folder relinking UI. Never probe them.
    private static string Folder(string path)
    {
        if (path.Length > 4096 || path.Any(char.IsControl) || path.Contains("://", StringComparison.Ordinal))
            throw new InvalidDataException("旧版保存路径无效。");
        return path;
    }

    private static byte[] CaptureOptions(XElement prefs)
    {
        var setup = prefs.Element("CaptureSetup");
        int Field(string name, int fallback = 0) => (int?)setup?.Element(name) ?? fallback;
        int placement = Field("Placement"), x = Field("X"), y = Field("Y");
        int width = Field("Width", 640), height = Field("Height", 480);
        decimal delay = setup?.Element("DelaySeconds") is { Value.Length: > 0 } seconds
            ? CaptureDelay.Parse(seconds.Value) : CaptureDelay.LegacyDefault(prefs.Element("Delay")?.Value);
        if (placement is < 0 or > 2 || x is < -32768 or > 32768 || y is < -32768 or > 32768 ||
            width is < 2 or > 32768 || height is < 2 or > 32768 || (long)width * height > 32_000_000)
            throw new InvalidDataException("旧版截图选区超出范围。");
        return JsonSerializer.SerializeToUtf8Bytes(new {
            Placement = placement, X = x, Y = y, Width = width, Height = height,
            LockRatio = Flag(setup?.Element("LockRatio")?.Value ?? "false"), Seconds = delay
        });
    }

    private static XElement? Read(string data, string file, string root, HashSet<string> allowed, int maximum)
    {
        var path = Path.Combine(data, file);
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new IOException("不能从链接或目录导入设置文件。");
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        return Decode(stream, root, allowed, maximum);
    }

    private static XElement Decode(Stream stream, string root, HashSet<string> allowed, int maximum)
    {
        using var reader = XmlReader.Create(stream, new XmlReaderSettings {
            XmlResolver = null, DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = maximum
        });
        if (reader.MoveToContent() != XmlNodeType.Element || !reader.IsStartElement(root, ""))
            throw new InvalidDataException("无法识别旧版设置文件。");
        var result = Extract(reader, root, allowed);
        if (reader.MoveToContent() != XmlNodeType.None) throw new InvalidDataException("旧版设置文件含有多余内容。");
        return result;
    }

    private static XElement Extract(XmlReader reader, string root, HashSet<string>? allowed)
    {
        var node = new XElement(root);
        bool empty = reader.IsEmptyElement;
        reader.ReadStartElement();
        if (empty) return node;
        while (reader.MoveToContent() == XmlNodeType.Element)
        {
            var key = reader.LocalName;
            if (reader.NamespaceURI.Length != 0 || !(allowed?.Contains(key) ?? (key == "string")))
            {
                reader.Skip();
                continue;
            }
            if (allowed != null && node.Element(key) != null) throw new InvalidDataException("旧版设置包含重复项。");
            node.Add(key switch {
                "CaptureSetup" => Extract(reader, key, Capture),
                "Recent" or "Favorites" => Extract(reader, key, null),
                _ => new XElement(key, reader.ReadElementContentAsString())
            });
        }
        reader.ReadEndElement();
        return node;
    }
}
