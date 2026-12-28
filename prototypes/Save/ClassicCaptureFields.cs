using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace FlyPin.Desktop;

// The 1.0.1 capture and question dialogs use 9 pt type and pale Jade controls.
// Fluent's disabled fills otherwise obscure the values of inactive steppers.
internal static class ClassicCaptureFields
{
    internal static void Apply(Window window)
    {
        window.FontFamily = new FontFamily("Microsoft YaHei UI, PingFang SC, Noto Sans CJK SC");
        window.FontSize = 12;
        window.Bind(Window.BackgroundProperty,window.GetResourceObservable("FlyPinNight"));
        window.Bind(Window.ForegroundProperty,window.GetResourceObservable("FlyPinLight"));
        window.ActualThemeVariantChanged += (_,_) => Update();
        Update();

        void Update()
        {
            bool dark = window.ActualThemeVariant == ThemeVariant.Dark;
            IBrush ColorOf(string name,string day,string night)
            {
                if (Application.Current is { } app && app.TryGetResource(name,window.ActualThemeVariant,out var value) &&
                    value is IBrush brush) return brush;
                return Brush.Parse(dark ? night : day);
            }
            var panel = ColorOf("FlyPinPanel","#EAF4EF","#102E30");
            var muted = ColorOf("FlyPinMuted","#506B62","#9DB9B2");
            var edge = ColorOf("FlyPinEdge","#9AB9AE","#39635F");
            var field = ColorOf("FlyPinField","#FFFFFF","#123436");
            var mint = ColorOf("FlyPinMint","#14684F","#7CEEC0");
            var light = ColorOf("FlyPinLight","#152F2A","#EFFAF2");
            var hover = ColorOf("FlyPinChatQuestion","#D6EDE3","#135044");
            var resources = window.Resources;
            resources["ButtonBackgroundDisabled"] = panel;
            resources["ButtonBorderBrushDisabled"] = edge;
            resources["ButtonForegroundDisabled"] = muted;
            resources["ButtonBackgroundPointerOver"] = hover;
            resources["ButtonBorderBrushPointerOver"] = mint;
            resources["ButtonForegroundPointerOver"] = light;
            resources["TextControlBackgroundDisabled"] = field;
            resources["TextControlBorderBrushDisabled"] = Brushes.Transparent;
            resources["TextControlForegroundDisabled"] = muted;
            resources["TextControlBackgroundFocused"] = field;
            resources["TextControlBorderBrushFocused"] = edge;
            resources["TextControlBorderThemeThicknessFocused"] = new Thickness(1);
            resources["CheckBoxCheckBackgroundFillUncheckedDisabled"] = field;
            resources["CheckBoxCheckBackgroundStrokeUncheckedDisabled"] = edge;
            resources["CheckBoxCheckBackgroundFillCheckedDisabled"] = mint;
            resources["CheckBoxForegroundUncheckedDisabled"] = muted;
            resources["CheckBoxForegroundCheckedDisabled"] = muted;
            resources["ComboBoxDropDownGlyphForeground"] = mint;
            resources["ComboBoxDropDownGlyphForegroundFocused"] = mint;
            resources["ComboBoxBackgroundPointerOver"] = hover;
            resources["ComboBoxBorderBrushPointerOver"] = mint;
        }
    }
}
