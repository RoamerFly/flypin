using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckEditorAppearance(IClassicDesktopStyleApplicationLifetime app)
    {
        if (!workbench || IsVisible || canReactivate || tray!=null || registered.Count!=0 ||
            Portable.Data!=Path.Combine(Root,"env","data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Only for an isolated empty workbench");
        var original=DesktopTheme.Appearance;
        using var sample=new SKBitmap(170,230);
        sample.Erase(SKColors.Teal);
        RequestedThemeVariant=ThemeVariant.Dark;
        Show();
        try
        {
            LoadSelection(sample,null,[],null,null);
            await pendingPreview;
            var command=workbenchCommands["新截图    F1"];
            async Task<(HashSet<uint> tones, byte[] strip)> Inspect(string name,bool motion,bool sky)
            {
                await Snap(this,"look-"+name);
                var point=workbenchSky.TranslatePoint(new Point(2,2),this)!.Value;
                using var b=SKBitmap.Decode(Path.Combine(Root,"look-"+name+".png"));
                var colors=new HashSet<uint>();
                // The narrow source leaves both margins of the active canvas visible.
                for(int y=(int)point.Y;y<point.Y+workbenchSky.Bounds.Height-5;y+=3)
                    for(int x=(int)point.X;x<point.X+52;x+=3) colors.Add((uint)b.GetPixel(x,y));
                var band=new List<byte>();
                for(int x=189;x<380;x+=5) for(int y=4;y<55;y+=4)
                {
                    var px=b.GetPixel(x,y);
                    band.AddRange([px.Red,px.Green,px.Blue]);
                }
                bool animated=command.Transitions?.OfType<Avalonia.Animation.DoubleTransition>().Any(t=>t.Property==Visual.OpacityProperty)==true;
                Check(DesktopTheme.EditorSky==sky && DesktopTheme.Animations==motion &&
                    animated==motion && (sky?colors.Count>3:colors.SetEquals([0xff071d20])),
                    $"F10-17 {name} live sky tones={colors.Count} motion={animated} sky={DesktopTheme.EditorSky}");
                return (colors,band.ToArray());
            }
            async Task Toggle(string field,bool cancel=false)
            {
                var page=new ClassicPreferences();
                var edit=new PreferenceEditor(this,page);
                await edit.ChangeAppearance(field,cancel);
            }
            const string animate="按钮悬停动画",background="编辑画布显示极光背景";
            var before=await Inspect("before",true,true);
            await Toggle(animate,true);
            Check(!Directory.EnumerateFileSystemEntries(Portable.Data).Any() && DesktopTheme.Appearance==original,
                "F10-17 dismiss leaves both enabled without writing");
            await Toggle(animate);
            var quiet=await Inspect("quiet",false,true);
            Check(before.tones.SetEquals(quiet.tones),"F10-17 changing motion leaves the loaded sky unchanged");
            await Toggle(background);
            var flat=await Inspect("plain",false,false);
            await Toggle(animate);
            var active=await Inspect("active",true,false);
            await Toggle(background,true);
            Check(ClassicAppearance.Read(Portable.Data)==DesktopTheme.Appearance && !DesktopTheme.EditorSky &&
                before.strip.SequenceEqual(flat.strip) && flat.strip.SequenceEqual(active.strip) &&
                app.Windows.Count(w=>w.IsVisible)==1,
                "F10-17 cancelling a background edit preserves the saved choice, header and document");
        }
        finally { DesktopTheme.Appearance=original; Hide(); }
    }

    private sealed partial class PreferenceEditor
    {
        internal async Task ChangeAppearance(string field,bool cancel)
        {
            OpenDraft(new PreferenceDraft { Look=DesktopTheme.Appearance, Theme=DesktopTheme.Index }, "外观");
            var task=view.ShowDialog<bool>(host);
            try
            {
                await Task.Delay(80);
                view.UpdateLayout();
                var rows=view.Rows.GetVisualDescendants().OfType<ToggleButton>()
                    .Where(b=>b.Classes.Contains("switch")).ToArray();
                var choice=rows.Single(b=>AutomationProperties.GetName(b)==field);
                if (rows.Length!=2 || !choice.IsEffectivelyEnabled || !choice.IsEffectivelyVisible)
                    throw new IOException("Missing appearance control "+field);
                var active=DesktopTheme.Appearance;
                choice.IsChecked=choice.IsChecked!=true;
                choice.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (draft.Look==active || DesktopTheme.Appearance!=active) throw new IOException("Premature appearance change");
                if (cancel) view.DismissButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                else
                {
                    await CommitPreferences(_=>throw new IOException("No startup changes"));
                    view.Close(true);
                }
                await task.WaitAsync(TimeSpan.FromSeconds(3));
            }
            finally { if (view.IsVisible) view.Close(false); }
        }
    }
}
