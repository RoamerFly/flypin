using System.Globalization;
using System.Text.Json;
using FlyPin.Core;

namespace FlyPin.Desktop;

// Source-compatible values from the 1.0.1 Preferences object. Never rewrite
// settings.xml, which may contain unrelated settings and protected credentials.
internal sealed record ClassicAppearance(
    bool Animations = true, bool EditorSky = true,
    int InkArgb = unchecked((int)0xFFD84A2F), int ArrowWidth = 8, int BoxWidth = 5,
    int PenWidth = 62, int MosaicSize = 28, float TextPixels = 16.603f, int FeedbackFormat = 0)
{
    internal const string FileName = "appearance.json";

    internal ClassicAppearance Validate()
    {
        if (ArrowWidth is < 1 or > 48 || BoxWidth is < 1 or > 48 || PenWidth is < 1 or > 128 ||
            MosaicSize is < 2 or > 128 || !float.IsFinite(TextPixels) || TextPixels is < 8 or > 96 ||
            FeedbackFormat is < 0 or > 2 || (InkArgb >>> 24) != 255)
            throw new InvalidDataException("标注颜色、尺寸或反馈格式无效，请重新设置。");
        return this;
    }

    internal static ClassicAppearance Read(string directory)
    {
        try
        {
            using var file = File.OpenRead(Path.Combine(directory, FileName));
            if (file.Length > 4096) throw new InvalidDataException("外观文件过大。");
            return (JsonSerializer.Deserialize<ClassicAppearance>(file) ??
                throw new InvalidDataException("外观文件为空。")).Validate();
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
        var old = LegacyPreferences.Load(directory);
        return FromFields(old.Value, new());
    }

    internal static ClassicAppearance FromFields(Func<string,string?> get, ClassicAppearance initial)
    {
        bool Flag(string name, bool fallback) => get(name) is string s ? System.Xml.XmlConvert.ToBoolean(s.Trim()) : fallback;
        int Number(string name, int fallback) => get(name) is string s ? int.Parse(s,CultureInfo.InvariantCulture) : fallback;
        return new ClassicAppearance(Flag(nameof(Animations), initial.Animations), Flag(nameof(EditorSky), initial.EditorSky),
            Number(nameof(InkArgb), initial.InkArgb), Number(nameof(ArrowWidth), initial.ArrowWidth),
            Number(nameof(BoxWidth), initial.BoxWidth), Number(nameof(PenWidth), initial.PenWidth),
            Number(nameof(MosaicSize), initial.MosaicSize),
            get(nameof(TextPixels)) is string px ? float.Parse(px, CultureInfo.InvariantCulture) : initial.TextPixels,
            Number(nameof(FeedbackFormat), initial.FeedbackFormat)).Validate();
    }
}
