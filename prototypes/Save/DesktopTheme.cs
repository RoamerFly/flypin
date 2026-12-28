using System.Xml;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using FlyPin.Core;

namespace FlyPin.Desktop;

internal static class DesktopTheme
{
    internal static int Index { get; private set; } = ThemePreference.SystemIndex;

    internal static ClassicAppearance Appearance { get; set; } = new();
    internal static bool Animations => Appearance.Animations;
    internal static bool EditorSky => Appearance.EditorSky;
    internal static uint InkColor => unchecked((uint)Appearance.InkArgb);
    internal static int ArrowWidth => Appearance.ArrowWidth;
    internal static int BoxWidth => Appearance.BoxWidth;
    internal static int PenWidth => Appearance.PenWidth;
    internal static int MosaicSize => Appearance.MosaicSize;
    internal static float TextPixels => Appearance.TextPixels;
    internal static int FeedbackFormat => Appearance.FeedbackFormat;

    internal static void Initialize(Application app)
    {
        var light = new ResourceDictionary();
        var dark = new ResourceDictionary();
        void Pair(string key, string day, string night)
        {
            light[key] = Brush.Parse(day);
            dark[key] = Brush.Parse(night);
        }
        // Match AuroraTheme.cs in 1.0.1, including the dark palette's
        // separate accent text colour. Keep aliases for existing controls.
        Pair("FlyPinNight",        "#F3F8F6", "#071D20");
        Pair("FlyPinPanel",        "#EAF4EF", "#102E30");
        Pair("FlyPinLight",        "#152F2A", "#EFFAF2");
        Pair("FlyPinMint",         "#14684F", "#7CEEC0");
        Pair("FlyPinField",        "#FFFFFF", "#123436");
        Pair("FlyPinEdge",         "#9AB9AE", "#39635F");
        Pair("FlyPinMuted",        "#506B62", "#9DB9B2");
        Pair("FlyPinAccentText",   "#FFFFFF", "#082920");
        Pair("FlyPinErrorSurface", "#F9E5DF", "#482C2B");
        Pair("FlyPinChatQuestion", "#D6EDE3", "#135044");
        Pair("FlyPinErrorInk",     "#8C3127", "#FFD6C9");
        Pair("FlyPinSurface",      "#F3F8F6", "#071D20");
        Pair("FlyPinCanvas",       "#EAF4EF", "#102E30");
        Pair("FlyPinTranscript",   "#FFFFFF", "#123436");
        Pair("FlyPinButton",       "#EAF4EF", "#102E30");
        Pair("FlyPinButtonText",   "#152F2A", "#EFFAF2");
        Pair("FlyPinInputEdge",    "#9AB9AE", "#39635F");
        Pair("FlyPinLabel",        "#152F2A", "#EFFAF2");
        Pair("FlyPinBrand",        "#14684F", "#7CEEC0");
        Pair("FlyPinNotice",       "#D6EDE3", "#135044");
        Pair("FlyPinWarning",      "#8C3127", "#FFD6C9");
        app.Resources.ThemeDictionaries[ThemeVariant.Light] = light;
        app.Resources.ThemeDictionaries[ThemeVariant.Dark] = dark;

        try { Appearance = ClassicAppearance.Read(Portable.Data); }
        catch (Exception) { Appearance = new(); }

        int index;
        try { index = ThemePreference.Read(Portable.Data); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or XmlException)
        {
            // An unreadable preference must not block launch or overwrite its source.
            index = ThemePreference.SystemIndex;
        }
        Apply(app, index);
    }

    internal static void Save(int index)
    {
        var app = Application.Current ?? throw new InvalidOperationException("界面尚未启动。");
        ThemePreference.Write(Portable.Data, index);
        Apply(app, index);
    }

    internal static void Apply(Application app, int index)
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
