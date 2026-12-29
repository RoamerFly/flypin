using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace FlyPin.Desktop;

public partial class ClassicPreferences
{
    // Aurora.Mix used integer channel truncation. Keep those stops local to
    // the settings window so changing its theme cannot recolor other dialogs.
    private void RefreshControlBrushes()
    {
        if (Application.Current is not { } app) return;
        Color Read(string name) => app.TryGetResource(name,ActualThemeVariant,out var brush) &&
            brush is ISolidColorBrush solid ? solid.Color : Colors.Transparent;
        static Color Mix(Color a,Color b,float weight) => Color.FromRgb(
            (byte)(a.R+(b.R-a.R)*weight),(byte)(a.G+(b.G-a.G)*weight),(byte)(a.B+(b.B-a.B)*weight));
        static LinearGradientBrush Face(Color start,Color end) => new()
        {
            StartPoint=new RelativePoint(0,0,RelativeUnit.Relative),
            EndPoint=new RelativePoint(0,1,RelativeUnit.Relative),
            GradientStops=[new GradientStop(start,0),new GradientStop(end,1)]
        };
        var field=Read("FlyPinField");
        var panel=Read("FlyPinPanel");
        var mint=Read("FlyPinMint");
        var top=Mix(field,mint,.06f);
        var bottom=Mix(mint,Read("FlyPinNight"),ActualThemeVariant==ThemeVariant.Dark ? .15f : .03f);
        Resources["PreferenceFace"]=Face(top,panel);
        Resources["PreferenceHover"]=Face(Mix(top,mint,.12f),Mix(panel,top,.65f));
        Resources["PreferenceAccent"]=Face(mint,bottom);
        Resources["PreferenceAccentHover"]=Face(Mix(mint,field,.12f),Mix(bottom,mint,.65f));
        Resources["PreferenceChoice"]=Face(field,panel);
        Resources["PreferenceChoiceHover"]=Face(Mix(field,mint,.17f),panel);
        Resources["ComboBoxBackgroundPointerOver"]=Resources["PreferenceChoiceHover"];
        Resources["ComboBoxBorderBrushPointerOver"]=new SolidColorBrush(Read("FlyPinEdge"));
        Resources["ComboBoxForegroundDisabled"]=new SolidColorBrush(Read("FlyPinMuted"));
        Resources["ComboBoxBackgroundDisabled"]=Resources["PreferenceChoice"];
        Resources["TextControlBorderBrushFocused"]=new SolidColorBrush(mint);
    }
}
