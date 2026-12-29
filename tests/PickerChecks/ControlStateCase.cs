using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckControlState(IClassicDesktopStyleApplicationLifetime app)
    {
        if (app.MainWindow!=this || !workbench || IsVisible || canReactivate || tray!=null || registered.Count!=0 ||
            Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data"))
            throw new IOException("Detached settings required");
        string[] cases=["alignment","day","night","update"];
        var selected=Environment.GetEnvironmentVariable("FLYPIN_CONTROL_STATE")?.Split(',') ?? cases;
        if (selected.Except(cases).Any() || selected.Distinct().Count()!=selected.Length)
            throw new IOException("Unknown or repeated control state case");
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(24));
        foreach (var route in selected)
        {
            var view=new ClassicPreferences { RequestedThemeVariant=route=="night"?ThemeVariant.Dark:ThemeVariant.Light };
            await new PreferenceEditor(this,view).ProbeControlState(route,stop.Token);
        }
    }

    private sealed partial class PreferenceEditor
    {
        internal async Task ProbeControlState(string route,CancellationToken token)
        {
            unavailable["privacy"]=unavailable["login"]=unavailable["menu"]=unavailable["documents"]=null;
            OpenDraft(new PreferenceDraft { Quick=QuickOptions.Defaults with { Folder=Root } },"系统");
            var modal=host.ShowSettingsDialog(view,host);
            bool dark=route=="night";
            void Verify(bool ok,string detail)=>Check(ok,"F10-16 "+route+" "+detail);
            Rect Box(Control c)=>new(c.TranslatePoint(default,view) ?? throw new IOException("Detached control"),c.Bounds.Size);
            Border Part(Control control,string name)=>control.GetVisualDescendants().OfType<Border>().Single(c=>c.Name==name);
            static void Hover(Control c,bool over)=>((IPseudoClasses)c.Classes).Set(":pointerover",over);
            bool Solid(IBrush? brush,string light,string night)=>brush is ISolidColorBrush s &&
                s.Color==Color.Parse(dark?night:light);
            bool Stops(IBrush? brush,string dayStart,string dayEnd,string nightStart,string nightEnd)=>
                brush is ILinearGradientBrush g && g.GradientStops.Count==2 &&
                g.GradientStops[0].Color==Color.Parse(dark?nightStart:dayStart) &&
                g.GradientStops[1].Color==Color.Parse(dark?nightEnd:dayEnd);
            try
            {
                await InkUndoCase.Until(()=>view.IsVisible && view.Body.Viewport.Height>100 && view.Navigation.IsKeyboardFocusWithin,
                    "settings state mount "+route,token);
                view.UpdateLayout();
                var toggles=view.Rows.GetVisualDescendants().OfType<ToggleButton>().Where(b=>b.Classes.Contains("switch")).ToArray();
                var first=toggles[0];
                if (route=="update")
                {
                    await Snap(view,"settings-system");
                    var update=toggles[3];
                    var card=update.GetVisualAncestors().OfType<Border>().First(c=>c.Classes.Contains("card"));
                    Verify(update.IsEffectivelyEnabled && update.IsChecked == true &&
                        string.IsNullOrEmpty(AutomationProperties.GetHelpText(update)) && ToolTip.GetTip(card)==null,
                        "standalone signed inbox check is available and enabled by default");
                    double step=Box(Part(toggles[4],"Rail")).Top-Box(Part(update,"Rail")).Top;
                    Verify(Math.Abs(step-66)<=1.6,"no extra row before file integration, interval "+step);
                    return;
                }
                if (route=="alignment")
                {
                    // WinForms reference old-settings.png has a client origin of (8,31).
                    // The control starts at x=599 and the rail at x=599+188-60.
                    await Snap(view,"settings-rail-alignment");
                    Rect[] rails=toggles.Take(5).Select(t=>Box(Part(t,"Rail"))).ToArray();
                    bool Near(double actual,double expected)=>Math.Abs(actual-expected)<=1.6;
                    Verify(rails.Length==5 && rails.All(r=>Near(r.Left,727)) &&
                        Near(Box(first).Right-rails[0].Right,6) && Near(Box(first).Width,188),
                        "legacy right inset and switch hit area "+string.Join(" / ",rails.Select(r=>r.ToString())));
                    Verify(Near(rails[0].Top,144) && Near(rails[1].Top,210) &&
                        Near(rails[2].Top,DesktopWindowPrivacy.Supported?330:276) &&
                        Near(rails[3].Top-rails[2].Top,66),
                        "32px group directly precedes the first 58px card, 8px after each card, 54px privacy note where supported");
                    return;
                }
                var nav=view.Navigation.Children.OfType<Button>().Single(b=>b.Content as string=="外观");
                var face=Part(nav,"SoftFace");
                var primary=Part(view.ApplyButton,"SoftFace");
                var disabled=Part(view.ResetButton,"SoftFace");
                first.Focus(NavigationMethod.Tab);
                view.ResetButton.IsEnabled=false;
                Hover(nav,true);
                await Snap(view,"settings-"+route+"-hover");
                Verify(face.IsVisible && Stops(face.Background,"#D5E4E0","#EDF4F2","#24544D","#153939") &&
                    Solid(face.BorderBrush,"#9AB9AE","#39635F"),
                    $"navigation hover uses classic gradient and edge, fill {face.Background}, edge {face.BorderBrush}");
                Verify(first.IsKeyboardFocusWithin && Part(first,"SwitchFocus").IsVisible &&
                    Solid(Part(first,"SwitchFocus").BorderBrush,"#14684F","#7CEEC0"),
                    "keyboard focus marked on the switch rail");
                Verify(!view.ResetButton.IsEffectivelyEnabled && Solid(view.ResetButton.Foreground,"#506B62","#9DB9B2") &&
                    Stops(disabled.Background,"#F0F5F4","#EAF4EF","#183F3E","#102E30"),
                    "disabled action has the muted label and neutral face");
                Hover(nav,false);
                Hover(view.ApplyButton,true);
                view.DismissButton.Focus(NavigationMethod.Tab);
                await Snap(view,"settings-"+route+"-primary");
                Verify(!face.IsVisible && Stops(primary.Background,"#307A64","#166950","#6FD7AF","#75E2B7") &&
                    Solid(Part(view.DismissButton,"SoftFace").BorderBrush,"#14684F","#7CEEC0"),
                    "hover exits navigation, primary keeps accent gradient and keyboard focus highlights Cancel");
                Hover(view.ApplyButton,false);
                view.ResetButton.IsEnabled=true;
                Display("外观");
                view.UpdateLayout();
                var choice=view.Rows.GetVisualDescendants().OfType<ComboBox>().Single();
                Hover(choice,true);
                choice.Focus(NavigationMethod.Tab);
                await Snap(view,"settings-"+route+"-choice");
                Verify(choice.IsKeyboardFocusWithin && Stops(choice.Background,"#D7E5E1","#EAF4EF","#24534D","#102E30") &&
                    Solid(choice.BorderBrush,"#14684F","#7CEEC0"),"choice hover uses 17% accent and focus border");
                Hover(choice,false);
                Display("标注");
                view.UpdateLayout();
                var field=view.Rows.GetVisualDescendants().OfType<TextBox>().Single(t=>AutomationProperties.GetName(t)=="标注颜色");
                string saved=field.Text!;
                var color=draft.Look.InkArgb;
                field.Focus(NavigationMethod.Tab);
                field.Text="#XYZ";
                await InkUndoCase.Until(()=>pendingColor=="#XYZ","invalid annotation color",token);
                await Snap(view,"settings-"+route+"-error");
                Verify(field.IsKeyboardFocusWithin && draft.Look.InkArgb==color &&
                    view.Feedback.Text=="请输入六位颜色，如 #D84A2F。" &&
                    Solid(view.Feedback.Foreground,"#8C3127","#FFD6C9") && Box(view.Feedback).Right<Box(view.ResetButton).Left &&
                    Box(view.Feedback).Top>=Box(view.Body).Bottom,
                    "invalid color preserves draft and emits legible error below body, clear of footer buttons");
                field.Text=saved;
                await InkUndoCase.Until(()=>pendingColor==null && string.IsNullOrEmpty(view.Feedback.Text),
                    "corrected annotation color",token);
                Verify(field.IsKeyboardFocusWithin && draft.Look.InkArgb==color && !busy,
                    "correcting value removes feedback without submitting or changing focus");
            }
            finally
            {
                if (view.IsVisible) view.Close(false);
                await modal.WaitAsync(token);
            }
        }
    }
}
