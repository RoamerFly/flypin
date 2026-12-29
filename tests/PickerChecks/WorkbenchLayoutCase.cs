#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

// F02-21. Workbench.cs (5aa87bb) Canvas, constructor, Replace, RefreshView,
// RefreshEditButtons and FinishRetake. Only generated rasters and a private
// slot are used. No capture, shortcut registration, clipboard, or printing.
public partial class SaveWindow
{
    internal async Task CheckWorkbenchLayout(IClassicDesktopStyleApplicationLifetime app)
    {
        if (Portable.Data!=Path.Combine(Root,"env","data") || !workbench || canReactivate ||
            IsVisible || source!=null || tray!=null || registered.Count!=0 || File.Exists(LegacyReview.BaselinePath))
            throw new IOException("Expected an empty isolated workbench");
        string[] all = ["empty","image","stored","repeat","missing","divider"];
        string[] cases = Environment.GetEnvironmentVariable("FLYPIN_WORKBENCH_LAYOUT")?.Split(',') ?? all;
        if (cases.Except(all).Any()) throw new IOException("Unexpected workbench state");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(28));
        var token = limit.Token;
        Task Until(Func<bool> ready,string name) => InkUndoCase.Until(ready,"F02-21 "+name,token);
        void Click(Button button)
        {
            if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled)
                throw new IOException("Unavailable button "+button.Content);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        const int w = 420, h = 240;
        var display = new PixelRect(0,0,1280,800);
        var region = new PixelRect(148,134,w,h);
        var anchor = new ReviewAnchor(display,display.Size,region,ReviewAnchor.CurrentBackend);

        static SKBitmap Sample(bool changed)
        {
            var sample = new SKBitmap(w,h,SKColorType.Bgra8888,SKAlphaType.Premul);
            using var c = new SKCanvas(sample);
            c.Clear(new SKColor(244,248,247));
            using var bar = new SKPaint { IsAntialias=true, Color=new(26,69,66) };
            c.DrawRoundRect(20,18,380,28,5,5,bar);
            for (int i=0;i<6;i++)
            {
                float height = i==4 && changed ? 138 : 54+i*12;
                bar.Color = new(204,223,219);
                c.DrawRoundRect(34+i*61,60,43,139,3,3,bar);
                bar.Color = new(26,125,105);
                c.DrawRoundRect(34+i*61,199-height,43,height,3,3,bar);
                bar.Color = new(112,145,136);
                c.DrawRoundRect(38+i*61,209,35,6,3,3,bar);
            }
            return sample;
        }
        static bool Near(double a,double b) => Math.Abs(a-b)<1.1;

        void CheckNavigation(bool anchored)
        {
            var actions = ((StackPanel)workbenchActions.Content!).Children.Cast<Button>().ToArray();
            string[] list = ["新截图    F1","复制截图","置顶贴图","导出图片…","快速保存","打印…","识别图片文字",
                "翻译图片","公式 / 版面","表格转 Excel","识别二维码 / 条码","长截图 / 录屏…","多图拼接…",
                "保存为基准","打开上次基准","复拍原位置","重新定位复拍","复制图文反馈"];
            Check(actions.Select(b=>b.Content as string).SequenceEqual(list) && actions.All(b=>
                Near(b.Bounds.Width,154) && Near(b.Bounds.Height,31)) && actions.Zip(actions.Skip(1),
                (a,b)=>Near(b.Bounds.Top-a.Bounds.Top,34)).All(ok=>ok),"F02-21 18 navigation rows in old order at 154x31");
            Check(actions.Where((_,i)=>i is 11 or 15 or 16).All(b=>b.IsEnabled==anchored) &&
                actions.Where((_,i)=>i is not (11 or 15 or 16)).All(b=>b.IsEnabled),
                "F02-21 only capture tools and both retake commands need a position, anchored="+anchored);
        }

        void CheckStage(bool comparing)
        {
            var stage = (Grid)PreviewArea.Parent!;
            double footer = 36+48+26+(comparing ? 38 : 0);
            var tools = workbenchTools.Bounds;
            Check(Near(workbenchActions.Bounds.Width,182) && Near(workbenchBody.Bounds.X,182) &&
                Near(workbenchBody.Bounds.Y,62) && Near(stage.Bounds.Width,workbenchRoot.Bounds.Width-182) &&
                Near(stage.Bounds.Height+tools.Height+6+62+footer,workbenchRoot.Bounds.Height) &&
                Near(PreviewArea.Bounds.Width,stage.Bounds.Width-32) && Near(PreviewArea.Bounds.Height,stage.Bounds.Height-32) &&
                Message.IsEffectivelyVisible && !workbenchHero.IsVisible && workbenchNote!.IsEffectivelyEnabled &&
                workbenchNote.AcceptsReturn && workbenchNote.MaxLength==800,
                $"F02-21 stage and 16px inset, note, status, divider={comparing} stage={stage.Bounds} tools={tools}");
            Check(workbenchTools.Children.All(button=>button.Bounds.Right<=tools.Width+1 &&
                button.Bounds.Bottom<=tools.Height+1 && Near(button.Bounds.Height,30)),
                "F02-21 all command rows fit the wrapping tool strip");
        }

        Show();
        try
        {
            await Until(()=>IsVisible && Bounds.Width>=MinWidth && workbenchHero.Bounds.Height>0,
                "welcome screen did not attach");
            if (cases.Contains("empty"))
            {
                await Snap(this,"workbench-empty");
                var entries = workbenchHero.Children.OfType<Button>().ToArray();
                var header = (Grid)workbenchTitle.Parent!;
                Check(Title=="FlyPin · 截图与复拍" && MinWidth==730 && MinHeight==525 &&
                    workbenchTitle.Text=="截图工作台" && Near(header.Bounds.Height,62) &&
                    header.Children.OfType<Button>().Select(b=>b.Content as string).SequenceEqual(["打开图片为贴图…","设置"]) &&
                    header.Children.OfType<Button>().Select(b=>b.Bounds.Width).SequenceEqual([156d,76d]),
                    "F02-21 welcome title, 62px sky header, pin opener then settings");
                int left=Math.Max(28,(int)workbenchHero.Bounds.Width/12);
                int top=Math.Max(25,(int)workbenchHero.Bounds.Height/2-88);
                Check(entries.Select(b=>AutomationProperties.GetName(b)).SequenceEqual(["开始截图","打开上次基准"]) &&
                    workbenchHero.Children.OfType<TextBlock>().Select(t=>t.Text)
                        .SequenceEqual(["截图与复拍","框选屏幕或点选窗口，留下第一张基准图。"]) &&
                    Near(entries[0].Bounds.X,left) && Near(entries[1].Bounds.X,left+164) &&
                    Near(entries[0].Bounds.Y,top+114) && Near(entries[1].Bounds.Y,top+114) &&
                    Near(entries[0].Bounds.Width,154) && Near(entries[1].Bounds.Width,168) &&
                    entries.All(b=>Near(b.Bounds.Height,50) && b.IsEffectivelyEnabled),
                    "F02-21 welcome headline, prompt and both 50px entries at original offsets");
                Check(!workbenchActions.IsVisible && !workbenchTools.IsVisible && !PreviewArea.IsVisible &&
                    !workbenchNote!.IsEnabled && !workbenchMemo.IsVisible && !Message.IsVisible &&
                    Near(workbenchHero.Bounds.Width,workbenchRoot.Bounds.Width) &&
                    Near(workbenchHero.Bounds.Height,workbenchRoot.Bounds.Height-62-26) &&
                    workbenchKeys.Text=="全局快捷键已停用，可使用托盘菜单",
                    "F02-21 empty workbench reserves only header and shortcut line");
            }
            if (cases.Contains("missing"))
            {
                Click(workbenchHero.Children.OfType<Button>().Single(b=>AutomationProperties.GetName(b)=="打开上次基准"));
                Window? Alert() => app.Windows.SingleOrDefault(w=>w!=this && w.IsVisible && w.Title=="截图");
                await Until(()=>Alert()!=null,"missing baseline dialog");
                var error = Alert()!;
                await Snap(this,"workbench-welcome-under-dialog");
                await Snap(error,"workbench-missing");
                Check(error.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.Text=="还没有保存的基准。") &&
                    source==null && !Message.IsVisible,"F02-21 missing baseline opens a notice on the empty screen");
                Click(error.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string=="确定"));
                await Until(()=>Alert()==null && IsEnabled,"return to welcome");
            }
            using var image = Sample(false);
            if (cases.Contains("image"))
            {
                LoadSelection(image,null,[],null,null);
                await pendingPreview.WaitAsync(token);
                await Snap(this,"workbench-image");
                CheckNavigation(false);
                CheckStage(false);
                string[] tools = ["选择","箭头","折线","曲线","矩形","文字","椭圆","画笔","序号","高亮",
                    "马赛克","实色遮挡","忽略差异区域","橡皮擦","聚光灯","水印","局部放大","编辑样式","删除选中",
                    "撤销标注","重做","清空标注"];
                Check(workbenchTitle.Text=="截图     420 × 240" && !boardToolChosen && comparisonPanel==null &&
                    workbenchTools.Children.Cast<Button>().Select(b=>b.Content as string).SequenceEqual(tools) &&
                    boardCommands.Values.All(b=>!b.IsEnabled) && boardButtons.Values.All(b=>b.IsEnabled),
                    "F02-21 blank document starts with 17 tools, five disabled edit commands and no active tool");
                var note = workbenchNote!;
                if (!note.Focus()) throw new IOException("Unable to focus note");
                Click(boardButtons[PinTool.Arrow]);
                Check(PreviewArea.IsKeyboardFocusWithin && !note.IsKeyboardFocusWithin && Message.Text=="拖动绘制箭头" &&
                    boardButtons.Count(entry=>entry.Value.Classes.Contains("chosen"))==1 &&
                    boardButtons[PinTool.Arrow].Classes.Contains("chosen"),
                    "F02-21 clicking a tool transfers note focus to the canvas and displays the old hint");
                var marked = new PinMark(PinTool.Box,0xffef5b38,3,[new(25,53),new(84,207)]);
                using var rendered = RegionPicker.RenderSelection(image,[marked]);
                LoadSelection(rendered,image,[marked],null,null);
                await pendingPreview.WaitAsync(token);
                Check(!boardToolChosen && boardCommands.Where(c=>c.Value.IsEnabled).Select(c=>c.Key)
                    .SequenceEqual(["清空标注"]), "F02-21 loading editable marks resets tools, enables clear only");
                Click(boardButtons[PinTool.Select]);
                var model = ActiveBoard() ?? throw new IOException("No board");
                if (!model.Begin(new(25,120))) throw new IOException("Select rectangle");
                await CommitBoardEdits(model.End(new(25,120)));
                Check(boardCommands["编辑样式"].IsEnabled && boardCommands["删除选中"].IsEnabled &&
                    !boardCommands["撤销标注"].IsEnabled, "F02-21 style and delete require a selection");
                Click(boardCommands["清空标注"]);
                await Until(()=>!editingInk && editorMarks.Length==0,"clear selection");
                Check(boardCommands.Where(c=>c.Value.IsEnabled).Select(c=>c.Key).SequenceEqual(["撤销标注"]) &&
                    Message.Text=="标注已清空，按 Ctrl+Z 可恢复。","F02-21 clear updates edit controls and recovery hint");
                Click(boardCommands["撤销标注"]);
                await Until(()=>!editingInk && editorMarks.Length==1,"undo clear");
                Check(boardCommands["重做"].IsEnabled && boardCommands["清空标注"].IsEnabled &&
                    !boardCommands["撤销标注"].IsEnabled,"F02-21 redo is enabled after undoing the clear");
            }
            if (cases.Contains("stored") || cases.Contains("repeat") || cases.Contains("divider"))
            {
                LoadSelection(image,null,[],null,anchor);
                await pendingPreview.WaitAsync(token);
                workbenchNote!.Text = "第五列更新前";
                UpdateLayout();
                if (cases.Contains("stored"))
                {
                    Click(workbenchCommands["保存为基准"]);
                    await Until(()=>!savingBaseline,"saving slot");
                    await Snap(this,"workbench-stored");
                    CheckNavigation(true);
                    CheckStage(false);
                    Check(workbenchTitle.Text=="截图     420 × 240" && baselineStored &&
                        File.Exists(LegacyReview.BaselinePath) && storedNote=="第五列更新前" &&
                        Message.Text=="基准已保存在本机。下次启动可点击「打开上次基准」。" &&
                        comparisonPanel==null && boardCommands.Values.All(b=>!b.IsEnabled),
                        "F02-21 saved slot keeps canvas editable with note and exact confirmation");
                }
                if (cases.Contains("repeat") || cases.Contains("divider"))
                {
                    using var after = Sample(true);
                    var (seed,marks) = await BuildWorkbenchSeed(workbenchNote.Text);
                    var shot = new ReviewCapture(seed,anchor);
                    shot.Capture(after,display,display.Size,region);
                    await ApplyWorkbenchRetake(source!,seed,marks,shot);
                    var panel = comparisonPanel ?? throw new IOException("comparison missing");
                    var slider = panel.GetVisualDescendants().OfType<Slider>().Single();
                    // A dismissed modal can release its owner before the compositor
                    // sends keyboard enter. Don't give the slider focus ourselves.
                    if (DesktopCapture.UsesPortal && !IsActive) Activate();
                    await Until(()=>IsEnabled && (!DesktopCapture.UsesPortal || IsActive) &&
                        slider.IsEffectivelyVisible && slider.IsEffectivelyEnabled &&
                        slider.GetPresentationSource()?.RootVisual!=null &&
                        panel.Bounds.Width>128 && panel.Bounds.Height>0 && slider.Bounds.Width>20,
                        "waiting for the workbench and divider to be ready");
                    await Snap(this,cases.Contains("repeat") ? "workbench-repeat" : "workbench-divider");
                    if (cases.Contains("repeat"))
                    {
                        CheckStage(true);
                        Check(workbenchTitle.Text=="前后对照   ·   左侧基准 / 右侧复拍     420 × 240" &&
                            Message.Text=="橙色标出变化。拖动滑杆对照，或复制图文反馈。" &&
                            Near(panel.Bounds.Height,38) && Near(panel.Bounds.Y,workbenchTools.Bounds.Bottom+3) &&
                            Near(panel.Bounds.Bottom,workbenchMemo.Bounds.Y-3) &&
                            AutomationProperties.GetName(slider)=="前后对照分界" && slider.Value==50 &&
                            comparisonView is { Fraction:.5 } && !Preview.IsVisible,
                            "F02-21 repeat title, exact hint and centered 38px divider between tools and note");
                    }
                    if (cases.Contains("divider"))
                    {
                        using var pointer = new Pointer(584, PointerType.Mouse,true);
                        // Wayland decorations can place the Window inside a separate
                        // presentation root. Pointer coordinates must use that root.
                        var root = slider.GetPresentationSource()?.RootVisual ?? throw new IOException("Detached divider");
                        Point At(double x) => panel.TranslatePoint(new Point(x,panel.Bounds.Height/2),root)!.Value;
                        var span=panel.Bounds.Width-128;
                        slider.RaiseEvent(new PointerPressedEventArgs(slider,pointer,root,At(64+.243*span),1,
                            new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),0,1));
                        Check(slider.IsKeyboardFocusWithin && slider.Value==24 && comparisonView?.Fraction==.24,
                            $"F02-21 click immediately seeks divider relative to 64px track margin, active={IsActive}, " +
                            $"focus={slider.IsKeyboardFocusWithin}, value={slider.Value}, fraction={comparisonView?.Fraction}, " +
                            $"panel={panel.Bounds}, slider={slider.Bounds}, root={root.GetType().Name}");
                        slider.RaiseEvent(new PointerEventArgs(PointerMovedEvent,slider,pointer,root,At(64+.713*span),2,
                            new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.Other),0));
                        slider.RaiseEvent(new PointerReleasedEventArgs(slider,pointer,root,At(64+.713*span),3,
                            new(0,PointerUpdateKind.LeftButtonReleased),0,MouseButton.Left));
                        InkUndoCase.KeyPress(slider,Key.Left);
                        Check(pointer.Captured==null && slider.Value==70 && comparisonView?.Fraction==.70,
                            "F02-21 drag, release and decrement comparison without moving a mark");
                        InkUndoCase.KeyPress(slider,Key.Right);
                        Check(slider.Value==71 && comparisonView?.Fraction==.71,"F02-21 increment comparison by 1%");
                        await Snap(this,"workbench-divider-71");
                        slider.Value=50;
                    }
                    if (cases.Contains("repeat"))
                    {
                        slider.Value = 37;
                        Click(boardButtons[PinTool.Box]);
                        var model = ActiveBoard() ?? throw new IOException("No editable comparison");
                        if (!model.Begin(new(25,53))) throw new IOException("Begin comparison rectangle");
                        await CommitBoardEdits(model.End(new(84,207)));
                        await pendingPreview.WaitAsync(token);
                        Check(comparisonView is { Fraction:.37 } && editorMarks is [{ Tool:PinTool.Box }] &&
                            boardCommands["撤销标注"].IsEnabled && Message.Text=="拖动绘制矩形" &&
                            PreviewArea.IsKeyboardFocusWithin && workbenchNote.Text=="第五列更新前",
                            "F02-21 edit both comparison sides while keeping divider, note, focus and tool hint");
                        await Snap(this,"workbench-repeat-edit");
                    }
                }
            }
            Check(app.Windows.All(win=>!win.IsVisible || win==this) && registered.Count==0,
                "F02-21 no additional windows or system shortcut registration");
        }
        finally { Hide(); }
    }
}
#endif
