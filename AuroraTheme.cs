using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Microsoft.Win32;

public enum FlyPinTheme { System, Light, Dark }

internal static partial class Aurora
{
    sealed class Palette
    {
        internal readonly Color[] Colors;
        internal Palette(params int[] colors)
        { Colors=colors.Select(value=>Color.FromArgb(unchecked((int)0xff000000) | value)).ToArray(); }
    }

    static readonly Palette dark=new Palette(0x071d20,0x102e30,0xeffaf2,0x7ceec0,0x123436,0x39635f,0x9db9b2,0x082920,0x482c2b,0x135044,0xffd6c9);
    static readonly Palette light=new Palette(0xf3f8f6,0xeaf4ef,0x152f2a,0x14684f,0xffffff,0x9ab9ae,0x506b62,0xffffff,0xf9e5df,0xd6ede3,0x8c3127);
    static Palette palette=SystemDark() ? dark : light;

    internal static bool IsDark { get { return palette==dark; } }
    internal static Color Night { get { return palette.Colors[0]; } }
    internal static Color Panel { get { return palette.Colors[1]; } }
    internal static Color Light { get { return palette.Colors[2]; } }
    internal static Color Mint { get { return palette.Colors[3]; } }
    internal static Color Field { get { return palette.Colors[4]; } }
    internal static Color Edge { get { return palette.Colors[5]; } }
    internal static Color Muted { get { return palette.Colors[6]; } }
    internal static Color AccentText { get { return palette.Colors[7]; } }
    internal static Color ErrorSurface { get { return palette.Colors[8]; } }
    internal static Color ChatQuestion { get { return palette.Colors[9]; } }
    internal static Color ErrorInk { get { return palette.Colors[10]; } }

    internal static bool SystemDark()
    {
        using(var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
            return key!=null && Equals(key.GetValue("AppsUseLightTheme"),0);
    }

    internal static void ApplyTheme(FlyPinTheme mode, Form workbench)
    {
        var next=(mode==FlyPinTheme.Dark || (mode==FlyPinTheme.System && SystemDark())) ? dark : light;
        if(next==palette) return;
        var previous=palette;
        palette=next;
        foreach(var form in Application.OpenForms.Cast<Form>().Concat(new[]{workbench}).Where(f=>f!=null).Distinct().ToArray())
        {
            RefreshColors(form,previous);
            AuroraWindow.ApplyCaption(form);
            form.Invalidate(true);
        }
    }

    static Color Recolor(Color original, Palette previous)
    {
        for(int i=0;i<previous.Colors.Length;i++)
            if(original.ToArgb()==previous.Colors[i].ToArgb()) return palette.Colors[i];
        return original;
    }

    static void RefreshColors(Control control, Palette previous)
    {
        var background=Recolor(control.BackColor,previous);
        var foreground=Recolor(control.ForeColor,previous);
        if(background!=control.BackColor) control.BackColor=background;
        if(foreground!=control.ForeColor) control.ForeColor=foreground;
        AuroraWindow.RefreshScrollbars(control);
        if(control.ContextMenuStrip!=null) RefreshColors(control.ContextMenuStrip,previous);
        foreach(Control child in control.Controls) RefreshColors(child,previous);
    }
}
