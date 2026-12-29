using System.Xml;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;
using FlyPin.Core;

namespace FlyPin.Desktop;

internal static class DesktopTheme
{
    internal static int Index { get; private set; } = ThemePreference.SystemIndex;

    private static ClassicAppearance appearance = new();
    internal static ClassicAppearance Appearance
    {
        get => appearance;
        set
        {
            bool changed = appearance.Animations != value.Animations;
            appearance = value;
            if (changed && Application.Current is { } app) UpdateMotion(app);
        }
    }

    private static readonly Style Motion = new(x => x.OfType<Button>())
    {
        Setters = { new Setter(Visual.TransitionsProperty, new Transitions
            { new DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(120) } }) }
    };
    private static readonly Style Hover = new(x => x.OfType<Button>().Class(":pointerover"))
    {
        Setters = { new Setter(Visual.OpacityProperty, 0.86d) }
    };
    // Context menus and the selector's MenuFlyout presenters both derive
    // from MenuBase. The popup keeps the same palette as its owner.
    private static readonly Styles MenuColors =
    [
        new Style(x => x.Is<MenuBase>()) { Setters =
        {
            new Setter(MenuBase.BackgroundProperty, new DynamicResourceExtension("FlyPinPanel")),
            new Setter(MenuBase.BorderBrushProperty, new DynamicResourceExtension("FlyPinEdge"))
        } },
        new Style(x => x.Is<MenuBase>().Descendant().OfType<Separator>()) { Setters =
        {
            new Setter(Separator.BackgroundProperty, new DynamicResourceExtension("FlyPinEdge"))
        } },
        new Style(x => x.Is<MenuBase>().Descendant().OfType<MenuItem>()) { Setters =
        {
            new Setter(MenuItem.ForegroundProperty, new DynamicResourceExtension("FlyPinLight"))
        } },
        new Style(x => x.Is<MenuBase>().Descendant().OfType<MenuItem>().Class(":disabled")) { Setters =
        {
            new Setter(MenuItem.ForegroundProperty, new DynamicResourceExtension("FlyPinMuted"))
        } },
        new Style(x => x.Is<MenuBase>().Descendant().OfType<MenuItem>().Class(":pointerover")) { Setters =
        {
            new Setter(MenuItem.BackgroundProperty, new DynamicResourceExtension("FlyPinMenuHover"))
        } }
    ];
    private static void UpdateMotion(Application app)
    {
        if (appearance.Animations)
        {
            if (app.Styles.Contains(Motion)) return;
            app.Styles.Add(Motion);
            app.Styles.Add(Hover);
        }
        else
        {
            app.Styles.Remove(Hover);
            app.Styles.Remove(Motion);
        }
    }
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
        Pair("FlyPinMenuHover",    "#BFD8CF", "#254E4C"); // 1.0.1 JadeMenuRenderer, 20% mint on panel
        Pair("FlyPinLight",        "#152F2A", "#EFFAF2");
        Pair("FlyPinMint",         "#14684F", "#7CEEC0");
        Pair("FlyPinHistorySelection", "#C5DCD3", "#224E48");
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
        if (!app.Styles.Contains(MenuColors)) app.Styles.Add(MenuColors);
        WindowsCaptionTheme.Initialize();

        try { appearance = ClassicAppearance.Read(Portable.Data); }
        catch (Exception) { appearance = new(); }
        UpdateMotion(app);

        try { LanguageService.Current = LanguageService.LoadChoices(Portable.Data); }
        catch (Exception) { LanguageService.Current = new(); }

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

    internal static void StyleDialog(Window dialog)
    {
        dialog.Bind(Window.BackgroundProperty, dialog.GetResourceObservable("FlyPinPanel"));
        dialog.Bind(Window.ForegroundProperty, dialog.GetResourceObservable("FlyPinLight"));
        dialog.FontSize = 13;
        dialog.Styles.Add(new Style(x => x.OfType<Button>()) { Setters =
        {
            new Setter(Button.CornerRadiusProperty, new CornerRadius(10)),
            new Setter(Button.MinHeightProperty, 34d),
            new Setter(Button.HorizontalContentAlignmentProperty, Avalonia.Layout.HorizontalAlignment.Center),
            new Setter(Button.PaddingProperty, new Thickness(10, 4))
        } });
        dialog.Styles.Add(new Style(x => x.OfType<Button>().Class("accent")) { Setters =
        {
            new Setter(Button.BackgroundProperty, new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("FlyPinMint")),
            new Setter(Button.ForegroundProperty, new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("FlyPinAccentText"))
        } });
    }

    internal static void Status(TextBlock field, bool positive) => field.Classes.Set("positive", positive);
}
