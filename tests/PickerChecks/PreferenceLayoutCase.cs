using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckPreferenceLayout(IClassicDesktopStyleApplicationLifetime app)
    {
        if (app.MainWindow!=this || !workbench || IsVisible || canReactivate || tray!=null || registered.Count!=0 ||
            Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data"))
            throw new IOException("Isolated detached settings required");
        string[] cases=["navigation","narrow","focus","palette"];
        var selection=Environment.GetEnvironmentVariable("FLYPIN_PREFERENCE_LAYOUT")?.Split(',') ?? cases;
        if (selection.Except(cases).Any() || selection.Distinct().Count()!=selection.Length)
            throw new IOException("Unknown settings layout case");
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(23));
        foreach (var route in selection)
        {
            var window=new ClassicPreferences();
            var editor=new PreferenceEditor(this,window);
            await editor.ProbeNavigation(route,stop.Token);
        }
    }

    private sealed partial class PreferenceEditor
    {
        internal async Task ProbeNavigation(string route,CancellationToken token)
        {
            // OpenDraft bypasses system integrations, stored settings, credentials and startup checks.
            unavailable["privacy"]=unavailable["login"]=unavailable["menu"]=unavailable["documents"]=null;
            string[] names=["系统","外观","截图","贴图","保存","标注","快捷键与动作","内置快捷键","鼠标","视觉识别","导入与导出","关于"];
            bool narrow=route=="narrow";
            if (narrow) { view.Width=view.MinWidth; view.Height=view.MinHeight; }
            string initial=narrow?"保存":"系统";
            OpenDraft(new PreferenceDraft { Quick=QuickOptions.Defaults with { Folder=Root } },initial);
            var modal=host.ShowSettingsDialog(view,host);
            var items=view.Navigation.Children.OfType<Button>().ToArray();
            string Info()=>route+" "+view.Heading.Text+" "+view.ClientSize+" "+view.Body.Offset;
            void Assert(bool value,string step)=>Check(value,"F10-11 "+step+" / "+Info());
            bool CloseTo(double value,double target)=>Math.Abs(value-target)*view.RenderScaling<=1.01;
            Rect Box(Control control)
            {
                var origin=control.TranslatePoint(default,view) ?? throw new IOException("Detached "+control);
                return new Rect(origin,control.Bounds.Size);
            }
            bool Within(Rect child,Rect parent)=>child.Left>=parent.Left-1 && child.Right<=parent.Right+1 &&
                child.Top>=parent.Top-1 && child.Bottom<=parent.Bottom+1;
            void Click(Button button)
            {
                if (!button.IsEffectivelyEnabled || !button.IsEffectivelyVisible) throw new IOException("Not available "+button.Content);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                view.UpdateLayout();
            }
            try
            {
                await InkUndoCase.Until(()=>view.IsVisible && view.Body.Viewport.Height>100 && items.Any(b=>b.IsKeyboardFocusWithin),
                    "initial focus "+route,token);
                view.UpdateLayout();
                var frame=new Rect(view.ClientSize);
                var header=Box(view.Heading);
                var list=Box(view.NavigationScroll);
                var body=Box(view.Body);
                var apply=Box(view.ApplyButton);
                var cancel=Box(view.DismissButton);
                var reset=Box(view.ResetButton);
                Assert(items.Single(b=>b.IsKeyboardFocusWithin).Content as string==initial && view.Heading.Text==initial,
                    "selected category receives focus on opening");
                if (route=="palette")
                {
                    foreach (var dark in new[]{false,true})
                    {
                        view.RequestedThemeVariant=dark ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light;
                        await Snap(view,dark?"settings-night":"settings-day");
                        bool BrushIs(Avalonia.Media.IBrush? value,string light,string night) =>
                            value is Avalonia.Media.ISolidColorBrush s && s.Color==Avalonia.Media.Color.Parse(dark?night:light);
                        var first=items[0];
                        var toggles=view.Rows.GetVisualDescendants().OfType<ToggleButton>()
                            .Where(t=>t.Classes.Contains("switch")).ToArray();
                        bool On(ToggleButton t) => t.IsChecked==true;
                        bool Rail(ToggleButton t)
                        {
                            var bar=t.GetVisualDescendants().OfType<Border>().Single(b=>b.Name=="Rail");
                            var thumb=t.GetVisualDescendants().OfType<Border>().Single(b=>b.Name=="Thumb");
                            return (Box(thumb).Center.X>Box(bar).Center.X)==On(t) &&
                                (!On(t) || BrushIs(bar.Background,"#14684F","#7CEEC0"));
                        }
                        Check(BrushIs(view.Body.Background,"#EAF4EF","#102E30") &&
                            BrushIs(first.Background,"#14684F","#7CEEC0") &&
                            BrushIs(view.ApplyButton.Background,"#14684F","#7CEEC0") &&
                            toggles.Any(On) && toggles.Any(t=>!On(t)) && toggles.All(Rail) &&
                            first.IsKeyboardFocusWithin && Box(view.ApplyButton)==apply,
                            $"F10-16 system colors, switches, retained focus and button alignment {view.ActualThemeVariant}, "+
                            $"body {view.Body.Background} active {first.Background} primary {view.ApplyButton.Background}");
                    }
                }
                else if (route=="focus")
                {
                    void Tab(Button target,bool backwards=false)
                    {
                        bool moved=view.FocusManager!.TryMoveFocus(backwards?NavigationDirection.Previous:NavigationDirection.Next,
                            new FindNextElementOptions());
                        if (!moved || !target.IsKeyboardFocusWithin)
                            throw new IOException("Expected Tab focus "+target.Content+" got "+view.FocusManager.GetFocusedElement());
                    }
                    foreach(var item in items.Skip(1)) Tab(item);
                    Assert(view.Heading.Text=="系统","Tab traverses all twelve buttons without activating a page");
                    Click(items[^1]);
                    var links=view.Rows.Children.OfType<Border>().Select(c=>((Grid)c.Child!).Children[1]).OfType<Button>().ToArray();
                    if (links.Length==0) throw new IOException("No About actions");
                    foreach(var link in links) Tab(link);
                    Tab(view.ApplyButton); Tab(view.DismissButton); Tab(view.ResetButton);
                    Tab(view.DismissButton,true); Tab(view.ApplyButton,true); Tab(links[^1],true);
                    Assert(view.Heading.Text=="关于" && view.IsVisible && !busy,
                        "body then Apply, Cancel and Reset in original insertion order, Shift+Tab reverses it");
                }
                else
                {
                    Assert(view.Title=="FlyPin 设置" && view.MinWidth==740 && view.MinHeight==540 &&
                        CloseTo(frame.Width,narrow?740:860) && CloseTo(frame.Height,narrow?540:590) &&
                        CloseTo(list.Width,185) && CloseTo(body.Left,185) && CloseTo(body.Top,80) &&
                        CloseTo(frame.Height-body.Bottom,56) && Within(header,new Rect(185,0,frame.Width-185,80)),
                        "legacy dimensions and independent side, header, scrolling page and footer");
                    Assert(view.ResetButton.Content as string=="恢复默认" && view.DismissButton.Content as string=="取消" &&
                        view.ApplyButton.Content as string=="应用设置" && view.DismissButton.IsCancel && view.ApplyButton.IsDefault &&
                        reset.Right<cancel.Left && cancel.Right<apply.Left &&
                        new[]{reset,cancel,apply}.All(rect=>rect.Top>=body.Bottom && Within(rect,frame)),
                        "footer visual order, default, cancel and full bounds");
                    if (!narrow)
                    {
                        Assert(items.Select(i=>i.Content as string).SequenceEqual(names) &&
                            items.All(i=>Within(Box(i),list)) &&
                            items.Zip(items.Skip(1)).All(pair=>Box(pair.First).Bottom<Box(pair.Second).Top),
                            "exact 1.0.1 category names and vertical order");
                        foreach (var item in items)
                        {
                            Click(item);
                            Assert(view.Heading.Text==item.Content as string && item.IsKeyboardFocusWithin &&
                                view.Rows.Children.Count>0 && items.Single(i=>i.Classes.Contains("selected"))==item &&
                                view.Body.Offset.Y==0,"one selected category, matching title, content and keyboard focus");
                        }
                        await Snap(view,"preference-navigation");
                    }
                    else
                    {
                        view.Feedback.Text="当前设置暂时无法应用，请核对所有填写的项目。";
                        await Snap(view,"preference-narrow");
                        int scrolled=0;
                        foreach(var item in items)
                        {
                            Click(item);
                            await Task.Delay(25,token);
                            view.UpdateLayout();
                            if (view.Body.Offset.Y!=0) throw new IOException("Page did not return to top "+Info());
                            foreach(var card in view.Rows.Children.OfType<Border>())
                            {
                                if (card.Child is not Grid row) continue;
                                foreach(var child in row.Children)
                                    if (!Within(Box(child),Box(card))) throw new IOException("Clipped field "+Info()+" "+Box(child)+" / "+Box(card));
                            }
                            double limit=Math.Max(0,view.Body.Extent.Height-view.Body.Viewport.Height);
                            if (limit>1)
                            {
                                view.Body.Offset=new Vector(0,limit);
                                view.UpdateLayout();
                                ++scrolled;
                                var last=Box(view.Rows.Children[^1]);
                                if (!CloseTo(view.Body.Offset.Y,limit) || !Within(last,body))
                                    throw new IOException("Cannot reach final setting "+Info()+" "+last+" / "+body);
                                if (item.Content as string=="保存") await Snap(view,"preference-bottom");
                            }
                            Assert(view.Body.Extent.Width<=view.Body.Viewport.Width+1 && Box(view.Body)==body &&
                                CloseTo(Box(view.Heading).Top,header.Top) && Box(view.ApplyButton)==apply &&
                                Box(view.DismissButton)==cancel && Box(view.ResetButton)==reset && Within(Box(item),list),
                                "minimum width, all controls fit and fixed regions stay in place through scroll");
                        }
                        Assert(scrolled>=3,"multiple long sections reach bottom and reset independently");
                    }
                }
                Click(view.DismissButton);
                Assert(!await modal.WaitAsync(token) && !view.IsVisible && !host.IsVisible && host.registered.Count==0,
                    "Cancel closes the isolated dialog without opening workbench or registering keys");
            }
            finally { if (view.IsVisible) view.Close(false); }
        }
    }
}
