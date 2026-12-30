#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    // S45 already checked the neutral and arrow glyphs, all help strings,
    // spacers and primary tint. S72 covered pointer states on Pen/Arrow/Ask.
    internal static async Task CheckToolbarMatrix(IClassicDesktopStyleApplicationLifetime app)
    {
        string[] all=["active","menu","hover","captions"];
        var ids=Environment.GetEnvironmentVariable("FLYPIN_TOOLBAR_MATRIX")?.Split(',',StringSplitOptions.TrimEntries) ?? all;
        if (ids.Except(all).Any() || ids.Distinct().Count()!=ids.Length ||
            Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any() || app.Windows.Any(w=>w.IsVisible))
            throw new IOException("Select unique matrix cases in a fresh isolated desktop profile");
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(14));
        var token=limit.Token;
        foreach (var id in ids)
        {
            var area=new PixelRect(61,100,873,295);
            using var frame=new RenderTargetBitmap(new PixelSize(1024,544),new Vector(96,96));
            using var pixels=new SKBitmap(1024,544,SKColorType.Bgra8888,SKAlphaType.Premul);
            pixels.Erase(SKColors.AliceBlue);
            int accepted=0, cancelled=0;
            var commands=new List<RegionAction>();
            var picker=new RegionPicker(frame,rect=>{
                if (rect!=area) throw new IOException("Unexpected selection "+rect);
                ++accepted;
            }) { Focusable=true, picked=_=>{}, regionAction=commands.Add, cancelSelection=()=>++cancelled,
                snapPixels=pixels, primary=id=="menu"?RegionAction.Ask:RegionAction.Edit };
            var window=new Window { Content=picker.Surface(), Width=1024, Height=544,
                WindowDecorations=WindowDecorations.None, RequestedThemeVariant=id=="hover" ? ThemeVariant.Dark : ThemeVariant.Light };
            // Null area and callback prevent sampling the desktop or cursor.
            using var refresh=new FrameRefresh(window,picker,null,null,token);
            picker.frameControls=refresh;
            // As in RegionPicker.Select, stage only after primary action and
            // frame controls exist. This setter builds the More menu once.
            picker.recalled=area;
            try
            {
                window.Show();
                picker.UpdateActionBar();
                await InkUndoCase.Until(()=>picker.moreButton?.Bounds.Width>0,id+" missing toolbar",token);
                window.UpdateLayout();
                switch (id)
                {
                    case "active":
                        picker.CheckMatrixActive();
                        await Snap(window,"toolbar-ellipse");
                        picker.toolButtons[RegionAction.Copy].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Check(accepted==1 && cancelled==0 && commands.SequenceEqual(new[]{RegionAction.Copy}),
                            "F01-21 Copy button routes selected area only to the memory callback");
                        break;
                    case "menu":
                        await picker.CheckMatrixMenu(window,token);
                        picker.toolButtons[RegionAction.Cancel].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Check(accepted==0 && cancelled==1 && commands.Count==0,
                            "F01-21 Cancel after More routes only to cancellation");
                        break;
                    case "hover":
                        await picker.CheckMatrixHover(window,token);
                        Check(accepted==0 && cancelled==0 && commands.Count==0,"F01-21 hover does not dispatch");
                        break;
                    case "captions":
                        await picker.CheckRemainingCaptions(window,token);
                        Check(accepted==0 && cancelled==0 && commands.Count==0,"F01-21 deferred captions do not dispatch");
                        break;
                }
            }
            finally
            {
                picker.moreMenu?.Hide();
                picker.ClearCaption();
                picker.ReleasePreview();
                window.Close();
            }
        }
    }

    private void CheckMatrixActive()
    {
        Check(AutomationProperties.GetHelpText(toolButtons[RegionAction.Edit])=="送到工作台（Enter）",
            "F01-21 workbench as Enter destination");
        void Click(RegionAction action)=>toolButtons[action].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        bool Stroke(RegionAction action,string hex)=>toolButtons[action].Content is
            Avalonia.Controls.Shapes.Path { Stroke:ISolidColorBrush brush } && brush.Color==Color.Parse(hex);
        // CaptureInk.RefreshInkTools selects exactly one of the four direct
        // ink tools or the palette. Ask retains its independent primary role.
        void Selected(RegionAction action,PinTool expected)
        {
            RegionAction[] tools=[RegionAction.Box,RegionAction.Arrow,RegionAction.Pen,RegionAction.Erase,RegionAction.Annotate];
            Check(inkMode && ink?.Tool==expected && tools.All(t=>Stroke(t,t==action?"#14684F":"#152F2A") &&
                (t==action ? toolButtons[t].Background is ISolidColorBrush b && b.Color==Color.Parse("#D0E0DB")
                    : toolButtons[t].Background==Brushes.Transparent)),
                "F01-21 one selected icon and inset "+action+" for "+expected);
        }
        Click(RegionAction.Box);
        Selected(RegionAction.Box,PinTool.Box);
        ink!.Begin(new(130,180));
        ink.End(new(235,260));
        RefreshInk();
        Check(toolButtons[RegionAction.Undo].IsEffectivelyEnabled && Stroke(RegionAction.Undo,"#152F2A"),
            "F01-21 first mark activates the Undo glyph");
        Click(RegionAction.Undo);
        Check(!toolButtons[RegionAction.Undo].IsEffectivelyEnabled && Stroke(RegionAction.Undo,"#506B62") &&
            ink.Marks.Length==0,"F01-21 last undo returns to muted glyph");
        Click(RegionAction.Pen);
        Selected(RegionAction.Pen,PinTool.Pen);
        Click(RegionAction.Erase);
        Selected(RegionAction.Erase,PinTool.Erase);
        InkChoices().OfType<MenuItem>().Single(m=>m.Header as string=="椭圆").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Selected(RegionAction.Annotate,PinTool.Ellipse);
    }

    private async Task CheckMatrixMenu(Window host,CancellationToken token)
    {
        // CaptureToolbarMode.BuildToolbarMenu uses the label as the header
        // and the description, including shortcuts, as the tooltip only.
        async Task<MenuItem[]> Open(RegionPicker picker)
        {
            var button=picker.moreButton!;
            if (button.ContextFlyout==null || button.ContextFlyout!=button.Flyout)
                throw new IOException("Different click/context menus");
            button.ContextFlyout.ShowAt(button);
            await InkUndoCase.Until(()=>picker.moreMenu!.IsOpen,"More not opened",token);
            return picker.moreMenu!.ItemsSource!.OfType<MenuItem>().ToArray();
        }
        var normal=await Open(this);
        string mod=OperatingSystem.IsMacOS()?"Cmd":"Ctrl";
        var headers=normal.Select(m=>m.Header as string).ToArray();
        var separators=moreMenu!.ItemsSource!.Cast<Control>().Select((c,i)=>c is Separator?i:-1).Where(i=>i>=0).ToArray();
        Check(headers.SequenceEqual(new[]{"快速保存","图标模式","文本按钮模式","在截图中显示鼠标指针","自定义工具栏…"}) &&
            separators.SequenceEqual(new[]{1,4}),
            $"F01-21 shared More menu [{string.Join(", ",headers)}] dividers [{string.Join(",",separators)}]");
        var quick=ToolTip.GetTip(normal[0]) as string;
        var ask=AutomationProperties.GetHelpText(toolButtons[RegionAction.Ask]);
        Check(quick==$"快速保存（{mod}+Shift+S）" && ask=="问答（Enter）",
            $"F01-21 More tooltip {quick}, primary {ask}");
        Check(normal[1].IsChecked && !normal[2].IsChecked && normal[3].IsEnabled,
            $"F01-21 More icons={normal[1].IsChecked} labels={normal[2].IsChecked} cursor enabled={normal[3].IsEnabled}");
        moreMenu!.Hide();
        var original=toolbar;
        void Place(RegionAction action,RegionButtonPlace where)
        {
            SyncToolbar(original with { Items=original.Items.Select(i=>i.Action==action?i with { Place=where }:i).ToArray() });
            host.UpdateLayout();
        }
        Place(RegionAction.Box,RegionButtonPlace.More);
        UseTool(PinTool.Box,false);
        var direct=(await Open(this)).First();
        Check(direct.Header as string=="矩形" && direct.IsChecked && direct.IsEnabled &&
            ToolTip.GetTip(direct) as string=="矩形（再次点击可调整选区）" &&
            toolButtons[RegionAction.Annotate].Background==Brushes.Transparent,
            "F01-21 direct tool in More owns its checkmark without selecting the palette");
        moreMenu!.Hide();
        Place(RegionAction.Box,RegionButtonPlace.Hidden);
        Check(toolButtons[RegionAction.Annotate].Background==Brushes.Transparent,
            "F01-21 hidden named tool keeps palette neutral");
        Place(RegionAction.Annotate,RegionButtonPlace.More);
        UseTool(PinTool.Ellipse,false);
        var palette=(await Open(this)).First();
        Check(palette.Header as string=="标注工具" && palette.IsChecked,
            "F01-21 palette in More owns indirect ink selection");
        moreMenu!.Hide();
        UseTool(null);
        SyncToolbar(original);
        host.UpdateLayout();
        using var pages=new HistoryBrowser(host,this,p=>host.Content=p.Surface(),token);
        browser=pages;
        await LegacyReview.Archive(Portable.Data,snapPixels!,null,token);
        pages.Browse(1);
        await InkUndoCase.Until(()=>!pages.Busy,"history page for cursor option",token);
        var current=pages.Page ?? throw new IOException("Missing history page "+layerWarning);
        current.UpdateActionBar();
        host.UpdateLayout();
        try
        {
            var cursor=(await Open(current)).Single(m=>m.Header as string=="在截图中显示鼠标指针");
            Check(!cursor.IsEnabled && !cursor.IsChecked,"F01-21 history retains disabled cursor option");
        }
        finally
        {
            current.moreMenu?.Hide();
            host.Content=Surface();
            browser=null;
            host.UpdateLayout();
        }
    }

    // RegionCaptionCase already waits for Arrow. The matrix checks the
    // remaining buttons except for Pen and Ask, previously tint-only.
    private async Task CheckRemainingCaptions(Window host,CancellationToken token)
    {
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(host.UpdateLayout,
            Avalonia.Threading.DispatcherPriority.Background);
        var root=this.GetPresentationSource()?.RootVisual ?? throw new IOException("Detached picker");
        using var mouse=new Pointer(1120,PointerType.Mouse,true);
        foreach (var (action,label) in new[]{(RegionAction.Pen,"画笔（再次点击可调整选区）"),(RegionAction.Ask,"问答")})
        {
            var button=toolButtons[action];
            var center=button.TranslatePoint(new Point(17,17),root)!.Value;
            button.RaiseEvent(new PointerEventArgs(PointerEnteredEvent,button,mouse,root,center,1,new(),0));
            Check(hoverTarget==button && hoverCaption==null && hoverDelay is {IsEnabled:true} &&
                hoverDelay.Interval==TimeSpan.FromMilliseconds(280) && AutomationProperties.GetHelpText(button)==label,
                "F01-21 scheduled "+label);
            await InkUndoCase.Until(()=>hoverCaption!=null,action+" deferred tooltip",token);
            var tip=hoverCaption!.Value;
            Check(hoverTarget==button && tip.Box.Top==Child!.Bounds.Bottom+6 &&
                tip.Text.Width==Caption(label,InkForeground).Width && tip.Box.Width==Math.Ceiling(tip.Text.Width)+22 &&
                new Rect(Bounds.Size).Contains(tip.Box),"F01-21 visible tooltip below strip "+label);
            await Snap(host,"toolbar-caption-"+action);
            button.RaiseEvent(new PointerEventArgs(PointerExitedEvent,button,mouse,root,new Point(2,2),2,new(),0));
            Check(hoverCaption==null && hoverTarget==null && !hoverDelay!.IsEnabled,"F01-21 removed "+label);
        }
    }

    private async Task CheckMatrixHover(Window host,CancellationToken token)
    {
        UseTool(PinTool.Box);
        ink!.Begin(new(125,150));
        ink.End(new(280,245));
        UseTool(null);
        var presentation=this.GetPresentationSource()?.RootVisual ?? throw new IOException("Detached picker");
        using var mouse=new Pointer(1119,PointerType.Mouse,true);
        // 1.0.1 Aurora.SoftButton blends Panel and Mint at 18% with
        // truncation. Wait for the animation, not another 280 ms delay test.
        var expected=Color.FromRgb((byte)(16+(124-16)*.18f),(byte)(46+(238-46)*.18f),(byte)(48+(192-48)*.18f));
        var buttons=toolButtons.Where(pair=>pair.Key is not (RegionAction.Pen or RegionAction.Arrow or RegionAction.Ask))
            .Select(pair=>pair.Value).Append(moreButton!);
        foreach (var button in buttons)
        {
            var name=AutomationProperties.GetName(button);
            var center=button.TranslatePoint(new Point(17,17),presentation)!.Value;
            var presenter=button.GetVisualDescendants().OfType<ContentPresenter>().Single();
            var fill=((Grid)presenter.GetVisualParent()!).Children.OfType<Border>().Single();
            button.RaiseEvent(new PointerEventArgs(PointerEnteredEvent,button,mouse,presentation,center,1,new(),0));
            if (hoverTarget!=button) throw new IOException("Missing pointer entry "+name);
            ShowCaption();
            var help=AutomationProperties.GetHelpText(button)!;
            await InkUndoCase.Until(()=>fill.Background is ISolidColorBrush b && b.Color==expected,
                name+" dark hover "+expected,token);
            Check(button.IsEffectivelyEnabled && hoverCaption is { } tip && tip.Text.Width==Caption(help,InkForeground).Width &&
                tip.Box.Width==Math.Ceiling(tip.Text.Width)+22 && !tip.Box.Intersects(Child!.Bounds) &&
                button.Content is Avalonia.Controls.Shapes.Path { Stroke:ISolidColorBrush brush } &&
                brush.Color==Color.Parse("#EFFAF2"),"F01-21 enabled hover, tint and overlay caption "+name+" "+help);
            if (button==moreButton) await Snap(host,"toolbar-hover-more");
            button.RaiseEvent(new PointerEventArgs(PointerExitedEvent,button,mouse,presentation,new Point(2,2),2,new(),0));
            if (hoverCaption!=null) throw new IOException("Stale caption "+name);
        }
    }
}
#endif
