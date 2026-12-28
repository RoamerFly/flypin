using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace FlyPin.Core;

// A read-only snapshot lets a migration read related keys from the same revision.
public sealed class LegacyPreferences
{
    private readonly XElement? root;

    private LegacyPreferences(XElement? root) => this.root = root;

    public static LegacyPreferences Load(string data)
    {
        try
        {
            using var input = File.Open(Path.Combine(data, "settings.xml"), FileMode.Open,
                FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var reader = XmlReader.Create(input, new XmlReaderSettings {
                XmlResolver = null, DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 8_388_608
            });
            var xml = XElement.Load(reader);
            if (xml.Name != "Preferences") throw new InvalidDataException("旧版设置无法识别。");
            return new(xml);
        }
        catch (FileNotFoundException) { return new(null); }
        catch (DirectoryNotFoundException) { return new(null); }
    }

    private XElement? Find(string key)
    {
        if (root == null) return null;
        var element = root.Element(key);
        if (element != null && element.ElementsAfterSelf(key).Any())
            throw new InvalidDataException("旧版设置包含重复项。");
        return element;
    }

    public XElement? Element(string key) => Find(key) is { } value ? new XElement(value) : null;

    public string? Value(string key)
    {
        var element = Find(key);
        if (element is { HasElements: true }) throw new InvalidDataException("旧版设置值无法识别。");
        return element?.Value;
    }
}

public static class HistoryLimits
{
    public const int Default = 100;
    public const int Maximum = 99_999;

    public static string LimitFile(bool regions) => regions ? "region-limit.txt" : "history-limit.txt";

    public static int Parse(string text)
    {
        // TryParse accepts trailing NULs. Reject them rather than silently
        // accepting truncated overrides that could trigger unwanted retention.
        if (!text.Contains('\0') &&
            int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n <= Maximum)
            return n;
        throw new InvalidDataException("请填写 0 到 99999 之间的整数。");
    }

    public static int ReadLegacy(string data, string key, int fallback) =>
        LegacyPreferences.Load(data).Value(key) is string value ? Parse(value) : fallback;

    public static int Read(string data, bool regions = false)
    {
        try
        {
            using var input = File.Open(Path.Combine(data, LimitFile(regions)), FileMode.Open,
                FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (input.Length > 32) throw new InvalidDataException("自动保存设置异常。");
            using var reader = new StreamReader(input);
            return Parse(reader.ReadToEnd());
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }

        // Only an absent override permits fallback. A corrupt value must stop
        // automatic deletion, even when an older valid limit exists.
        return ReadLegacy(data, regions ? "RegionHistoryLimit" : "HistoryLimit", Default);
    }

    public static void Validate(int value)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(value);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value, Maximum);
    }

    // The caller holds the corresponding history or region writer lock.
    public static void Write(string data, int value, bool regions = false)
    {
        Validate(value);
        Directory.CreateDirectory(data);
        var path = Path.Combine(data, LimitFile(regions));
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, value.ToString(CultureInfo.InvariantCulture));
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }
}
