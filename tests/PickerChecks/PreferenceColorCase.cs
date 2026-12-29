using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Evidence = FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckPreferenceColor(IClassicDesktopStyleApplicationLifetime app,CancellationToken token)
    {
        if (app.MainWindow!=this || !workbench || IsVisible || canReactivate || tray!=null || registered.Count!=0 ||
            Portable.Data!=Path.Combine(Evidence.Root,"env","data"))
            throw new IOException("An isolated workbench is required.");
        var view = new ClassicPreferences();
        await new PreferenceEditor(this,view).ProbeColor(app,token);
    }

    private sealed partial class PreferenceEditor
    {
        internal async Task ProbeColor(IClassicDesktopStyleApplicationLifetime app,CancellationToken token)
        {
            unavailable["privacy"]=unavailable["login"]=unavailable["menu"]=unavailable["documents"]=null;
            var initial = DesktopTheme.Appearance;
            OpenDraft(new PreferenceDraft { Look = initial }, "系统");
            var modal = host.ShowSettingsDialog(view,host);
            static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Task Wait(Func<bool> done,string label) => InkUndoCase.Until(done,label,token);
            try
            {
                await Wait(()=>view.IsVisible && view.Body.Viewport.Height>100,"mounted settings");
                view.UpdateLayout();
                var labels = view.Rows.GetVisualDescendants().OfType<TextBlock>().Select(t=>t.Text).ToList();
                bool Ordered(params string[] items)
                {
                    int at = -1;
                    foreach (var item in items)
                    {
                        at = labels.IndexOf(item,at+1);
                        if (at<0) return false;
                    }
                    return true;
                }
                Evidence.Check(Ordered("启动与窗口","启动时检查更新","全局快捷键","剪贴板","打开方式"),
                    "F10-11/25 original system groups precede additional file associations");
                await Evidence.Snap(view,"system-order");
                Click(view.Navigation.Children.OfType<Button>().Single(b=>Equals(b.Content,"标注")));
                view.UpdateLayout();
                var edit = view.Rows.GetVisualDescendants().OfType<TextBox>()
                    .Single(b=>AutomationProperties.GetName(b)=="标注颜色");
                var choose = view.Rows.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="pickAnnotationColor");
                string? originalText = edit.Text;
                foreach (bool accept in new[] {false,true})
                {
                    Click(choose);
                    await Wait(()=>app.Windows.Any(w=>w.Title=="颜色" && w.IsVisible),"open color modal");
                    var dialog = app.Windows.Single(w=>w.Title=="颜色" && w.IsVisible);
                    try
                    {
                        dialog.UpdateLayout();
                        var buttons = dialog.GetVisualDescendants().OfType<Button>().ToArray();
                        Click(buttons.Single(b=>AutomationProperties.GetName(b)=="#FF8000"));
                        var sliders = dialog.GetVisualDescendants().OfType<Slider>().ToArray();
                        Evidence.Check(sliders.Select(b=>b.Value).SequenceEqual(new double[]{255,128,0}),
                            "F10-16 palette synchronizes RGB values");
                        sliders[2].Value=42;
                        Evidence.Check(dialog.GetVisualDescendants().OfType<TextBlock>()
                            .Any(t=>t.Name=="selectedColor" && t.Text=="#FF802A"), "RGB change updates preview");
                        if (accept) await Evidence.Snap(dialog,"color-modal");
                        Click(buttons.Single(b=>Equals(b.Content,accept?"确定":"取消")));
                        await Wait(()=>!busy && view.IsEnabled,"color returns to draft");
                        Evidence.Check(edit.Text==(accept?"#FF802A":originalText) && DesktopTheme.Appearance==initial &&
                            draft.Look.InkArgb==(accept?unchecked((int)0xffff802a):initial.InkArgb),
                            accept?"F10-12 color changes the draft only":"F10-12 cancelled color leaves draft unchanged");
                    }
                    finally { if (dialog.IsVisible) dialog.Close(false); }
                }
                Click(view.DismissButton);
                Evidence.Check(!await modal.WaitAsync(token) && DesktopTheme.Appearance==initial,
                    "F10-12 settings cancellation discards accepted color");
            }
            finally { if(view.IsVisible) view.Close(false); await modal.WaitAsync(token); }
        }
    }
}
