using System.Xml;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using FlyPin.Core;

namespace FlyPin.Desktop;

internal static class DesktopTheme
{
    internal static int Index { get; private set; } = ThemePreference.LightIndex;

    internal static void Initialize(Application app)
    {
        var light = new ResourceDictionary();
        var dark = new ResourceDictionary();
        void Pair(string key, string day, string night)
        {
            light[key] = Brush.Parse(day);
            dark[key] = Brush.Parse(night);
        }
        Pair("FlyPinSurface",    "#FFFFFF", "#17211F");
        Pair("FlyPinCanvas",     "#F0F4F3", "#0F1716");
        Pair("FlyPinTranscript", "#F3F7F6", "#202F2C");
        Pair("FlyPinButton",     "#EDF3F2", "#29403B");
        Pair("FlyPinButtonText", "#15483F", "#D5F8EF");
        Pair("FlyPinInputEdge",  "#D8DEDE", "#647D75");
        Pair("FlyPinLabel",      "#40534F", "#DAE9E5");
        Pair("FlyPinMuted",      "#51655F", "#B2C9C3");
        Pair("FlyPinBrand",      "#007563", "#74DEBE");
        Pair("FlyPinNotice",     "#E5F5F0", "#193E36");
        Pair("FlyPinWarning",    "#8E3927", "#FFAF9C");
        app.Resources.ThemeDictionaries[ThemeVariant.Light] = light;
        app.Resources.ThemeDictionaries[ThemeVariant.Dark] = dark;

        int index;
        try { index = ThemePreference.Read(Portable.Data); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or XmlException)
        {
            // An unreadable preference must not block launch or overwrite its source.
            index = ThemePreference.LightIndex;
        }
        Apply(app, index);
    }

    internal static void Save(int index)
    {
        var app = Application.Current ?? throw new InvalidOperationException("界面尚未启动。");
        ThemePreference.Write(Portable.Data, index);
        Apply(app, index);
    }

    private static void Apply(Application app, int index)
    {
        app.RequestedThemeVariant = index switch
        {
            ThemePreference.SystemIndex => ThemeVariant.Default,
            ThemePreference.DarkIndex => ThemeVariant.Dark,
            _ => ThemeVariant.Light
        };
        Index = index;
    }

    internal static void Status(TextBlock field, bool positive) => field.Classes.Set("positive", positive);
}
