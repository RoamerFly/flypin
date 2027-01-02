using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Threading;
using Avalonia.Input;
using Avalonia.Media;

namespace FlyPin.Desktop;

internal enum RegionAction
{
    Edit, Copy, Pin, Ocr, Ask, QuickSave, Annotate, Translate, Scroll, ScrollHorizontal, Record,
    Box, Arrow, Pen, Erase, Undo, Save, Print, Refresh, Cancel
}

internal sealed partial class RegionPicker
{
    private Action<RegionAction>? regionAction;
    private RegionAction primary;
    private FrameRefresh? frameControls;
    private readonly Dictionary<RegionAction, Button> toolButtons = [];
    private Button? moreButton;
    private MenuFlyout? moreMenu;

    private bool CanChooseAction => regionAction != null && !custom && !confirmPortal && notice == null &&
        anchor == null && moving == null && recalled is { Width: >= 1, Height: >= 1, X: >= 0, Y: >= 0 } rect &&
        (Browsing || rect.Width >= 2 && rect.Height >= 2) &&
        rect.Right <= selectionSize.Width && rect.Bottom <= selectionSize.Height;

    private static PinTool? ActionTool(RegionAction kind) => kind switch
    {
        RegionAction.Box => PinTool.Box, RegionAction.Arrow => PinTool.Arrow,
        RegionAction.Pen => PinTool.Pen, RegionAction.Erase => PinTool.Erase, _ => null
    };

    private bool ChooseAction(RegionAction kind)
    {
        if (browser?.Busy == true || reviewingText || !CanChooseAction || recalled is not PixelRect selected || !FinishText(true) ||
            (RegionToolbarSettings.RequiresMedia(kind) && !Enabled(kind))) return false;
        if (ActionTool(kind) is PinTool tool) { UseTool(tool); return true; }
        switch (kind)
        {
            case RegionAction.Undo: ink?.Undo(); RefreshInk(); return true;
            case RegionAction.Annotate: ShowInkMenu(); return true;
            case RegionAction.Refresh:
                if (!Enabled(kind)) return false;
                frameControls!.Begin();
                frameControls.Finish();
                return true;
            case RegionAction.Cancel: cancelSelection?.Invoke(); return true;
        }
        if (ink is { DrawingPath: true }) ink.FinishPath();
        if (ink?.Active == true) return false;
        if (kind == RegionAction.Ocr && SaveWindow.ShouldPreviewSelectionText &&
            TopLevel.GetTopLevel(this) is Window owner)
        {
            ReviewText(owner,selected);
            return true;
        }
        regionAction!(kind);
        confirm(selected);
        return true;
    }

    private bool HandleActionKey(KeyEventArgs e)
    {
        if (!CanChooseAction) return false;
        if (e.Key == Key.Apps || (e.Key == Key.F10 && e.KeyModifiers == KeyModifiers.Shift))
        {
            // Space hides only the toolbar. A keyboard menu should not
            // force the strip back into a screenshot where it was hidden.
            if (toolbarHidden) moreMenu?.ShowAt(this,true);
            else if (moreButton != null) moreMenu?.ShowAt(moreButton);
            return true;
        }
        var mods = e.KeyModifiers;
        if (OperatingSystem.IsMacOS() && mods.HasFlag(KeyModifiers.Meta))
            mods = (mods & ~KeyModifiers.Meta) | KeyModifiers.Control;
        RegionAction? choice = (mods, e.Key) switch
        {
            (KeyModifiers.None, Key.Enter) => primary,
            (KeyModifiers.Control, Key.C) => RegionAction.Copy,
            (KeyModifiers.Control, Key.S) => RegionAction.Save,
            (KeyModifiers.Control | KeyModifiers.Shift, Key.S) => RegionAction.QuickSave,
            (KeyModifiers.Control, Key.P) => RegionAction.Print,
            (KeyModifiers.Control, Key.T) => RegionAction.Pin,
            (KeyModifiers.Shift, Key.C) => RegionAction.Ocr,
            (KeyModifiers.None, Key.L) => RegionAction.Scroll,
            (KeyModifiers.None, Key.G) => RegionAction.Record,
            _ => null
        };
        return choice.HasValue && ChooseAction(choice.Value);
    }

    private void UpdateActionBar()
    {
        if (!CanChooseAction || toolbarHidden)
        {
            ClearCaption();
            if (Child != null) Child.IsVisible = false;
            return;
        }
        if (Child == null) Child = CreateActionBar();
        Child.IsVisible = true;
        HighlightTools();
        InvalidateArrange();
    }

    private void SyncToolbar(RegionToolbarSettings value)
    {
        if (toolbar == value) return;
        toolbar = value;
        Child = null;
        UpdateActionBar();
        InvalidateMeasure();
        InvalidateVisual();
    }

    private bool Enabled(RegionAction action) => action switch
    {
        RegionAction.Undo => ink?.CanUndo == true,
        RegionAction.Refresh => !Browsing && depth == 0 && frameControls != null,
        RegionAction.Scroll or RegionAction.ScrollHorizontal => CanStartScroll,
        RegionAction.Record => CanStartMedia,
        _ => true
    };

    // CaptureInk.RefreshInkTools counts all four named tools, even if
    // customized into the More menu or hidden. Ask is primary, not checked.
    private bool SelectedInkAction(RegionAction kind) => inkMode && ink != null &&
        (kind == RegionAction.Annotate
            ? ink.Tool is not (PinTool.Box or PinTool.Arrow or PinTool.Pen or PinTool.Erase)
            : ActionTool(kind) == ink.Tool);

    private void HighlightTools()
    {
        if (moreButton?.Content is Avalonia.Controls.Shapes.Path dots) dots.Stroke = InkForeground;
        foreach (var (kind,button) in toolButtons)
        {
            bool selected = kind == RegionAction.Ask || SelectedInkAction(kind);
            button.IsEnabled = Enabled(kind);
            button.Background = IconTint(Dark,selected,0);
            button.Foreground = selected ? InkAccent : InkForeground;
            if (button.Content is Avalonia.Controls.Shapes.Path path) path.Stroke = button.IsEnabled ? button.Foreground : Brush.Parse(Dark ? "#9DB9B2" : "#506B62");
        }
    }

    // SoftButton.CenterGlyph in 1.0.1 paints only the inset rounded tint.
    // Keep the whole 34 px cell clickable, including its transparent padding.
    internal static IBrush IconTint(bool dark, bool selected, float amount)
    {
        if (!selected && amount <= .01f) return Brushes.Transparent;
        var tint = Color.Parse(selected ? dark ? "#275951" : "#D0E0DB" : dark ? "#102E30" : "#EAF4EF");
        if (amount == 0) return new SolidColorBrush(tint);
        var mint = Color.Parse(dark ? "#7CEEC0" : "#14684F");
        byte Mix(byte a, byte b) => (byte)(a + (b - a) * (amount * .18f));
        return new SolidColorBrush(Color.FromRgb(Mix(tint.R,mint.R),Mix(tint.G,mint.G),Mix(tint.B,mint.B)));
    }

    private void StyleIcon(Button button) => StyleCenterGlyph(button,() => Dark);

    internal static void StyleCenterGlyph(Button button,Func<bool> dark)
    {
        button.Opacity = 1; // This template animates its inset, not the glyph.
        var fill = new Border { UseLayoutRounding=false, CornerRadius=new(9), IsHitTestVisible=false };
        float amount = 0;
        bool over = false, down = false;
        DispatcherTimer? timer = null;
        void Paint()
        {
            fill.Margin = down ? new(1.5,2.5,1.5,1.5) : new(1.5,1.5,1.5,2.5);
            fill.Background = IconTint(dark(),button.Background != Brushes.Transparent,amount);
        }
        void Transition()
        {
            if (!DesktopTheme.Animations || !button.IsEffectivelyEnabled)
            {
                timer?.Stop();
                amount = button.IsEffectivelyEnabled && over ? 1 : 0;
                Paint();
                return;
            }
            if (timer == null)
            {
                timer = new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(16) };
                timer.Tick += (_,_) =>
                {
                    float target = down ? .5f : over ? 1 : 0;
                    amount += (target-amount)*.25f;
                    if (Math.Abs(target-amount) < .015f)
                    {
                        amount = target;
                        timer.Stop();
                    }
                    Paint();
                };
            }
            Paint();
            timer.Start();
        }
        // SoftButton resets both flags on leave, even if the button still
        // owns pointer capture. The inset moves with the press, not the glyph.
        button.PointerEntered += (_,_) => { over = true; Transition(); };
        button.PointerExited += (_,_) => { over = down = false; Transition(); };
        button.PropertyChanged += (_,args) =>
        {
            if (args.Property == Button.BackgroundProperty) Paint();
            else if (args.Property == Button.IsPressedProperty)
            {
                down = button.IsEffectivelyEnabled && button.IsPressed;
                Transition();
            }
            else if (args.Property == Button.IsEffectivelyEnabledProperty)
            {
                if (!button.IsEffectivelyEnabled) over = down = false;
                Transition();
            }
        };
        button.DetachedFromVisualTree += (_,_) => { timer?.Stop(); over = down = false; amount = 0; Paint(); };
        button.Template = new FuncControlTemplate<Button>((owner,_) =>
        {
            var content = new ContentPresenter { Name="PART_ContentPresenter",
                HorizontalContentAlignment=Avalonia.Layout.HorizontalAlignment.Center,
                VerticalContentAlignment=Avalonia.Layout.VerticalAlignment.Center,
                Background=Brushes.Transparent, BorderThickness=new(0) };
            if (owner.ContentTemplate != null) content.ContentTemplate = owner.ContentTemplate;
            content.Bind(ContentPresenter.ContentProperty,owner.GetObservable(ContentControl.ContentProperty));
            Paint();
            return new Grid { Background=Brushes.Transparent,UseLayoutRounding=false,Children={fill,content} };
        });
    }

    private Control ActionIcon(RegionAction? kind) => CenterGlyph(kind,InkForeground);

    internal static Avalonia.Controls.Shapes.Path CenterGlyph(RegionAction? kind,IBrush foreground)
    {
        string path = kind switch
        {
            RegionAction.Box => "M1 1 H21 V21 H1 Z",
            RegionAction.Arrow => "M2 11 H20 M12 3 L20 11 L12 19",
            // Segoe MDL2 E70F / E72C in the 1.0.1 capture are left of the
            // button centre. Use their measured 22-DIP cells without a second
            // scale. The two long pen edges lie on x+y = 17.9 and 24.1.
            RegionAction.Pen => "M2.06 18.94 L3.5 14.4 L14.45 3.45 A2.2 2.2 0 0 1 17.55 6.55 L6.6 17.5 Z M3.5 14.4 L6.6 17.5 M13.25 4.65 L16.35 7.75",
            RegionAction.Erase => "M-0.5 14 L11 1.5 L18.5 9 L9 19 H4 Z M4 9 L11 16.5 M4 19 H15",
            RegionAction.Annotate => "M2 12 C-1 5 5 0 10 0 C24 0 25 19 11 20.5 Q6 21 9 14 C10 8 5 13 2 12 Z M5 7.8 h0.8 M9 5 h0.8 M14.5 6.4 h0.8 M16 12 h0.8 M12 15.5 h0.8",
            RegionAction.Undo => "M2.5 1 V5.5 H7 M2.5 5.5 C11 -6 22 5 13.5 13 L6.5 20",
            RegionAction.Copy => "M6 16 H1.5 V1 H10 L14 5 M6 5 H14 L18 9 V21 H6 Z M14 5 V9 H18",
            RegionAction.Pin => "M1 10.5 H9 M9 5.5 V15.5 L12 13 H18 L20 14 V6 L18 7.5 H12 L9 5.5",
            // Aurora.SoftButton.DrawTextScan uses an unscaled 18 × 18 frame centered in the button.
            RegionAction.Ocr => "M2 6 V2 H6 M16 2 H20 V6 M20 16 V20 H16 M6 20 H2 V16 M7 16 L11 6 L15 16 M9 12 H13",
            // The classic translation button combines a globe, a Latin A and a character.
            RegionAction.Translate => "M1 6 A5 5 0 1 0 11 6 A5 5 0 1 0 1 6 M1 6 H11 " +
                "M6 1 C3 3 3 9 6 11 C9 9 9 3 6 1 M2 21 L5 13 L8 21 M3 18 H7 " +
                "M15 9 V11 M10 14 V11 H20 V14 M12 14 H18 L15 16 V21 H13 M10 17 H20",
            RegionAction.Ask => "M1 2 H21 V16 H8 L3 21 V16 H1 Z",
            RegionAction.QuickSave => "M3 3 H16 L19 6 V19 H3 Z M7 3 V9 H14 V3 M7 19 V13 H15 V19",
            RegionAction.Save => "M9 1 V16 M3 11 L9 16 L15 11 M4 21 H14",
            RegionAction.Edit => "M11 6 H0 V16.5 H15 V11 M12 8.5 L18.5 3 M16 3 H18.5 V6",
            RegionAction.Scroll => "M5 8 L11 2 L17 8 M5 14 L11 20 L17 14",
            RegionAction.ScrollHorizontal => "M8 5 L2 11 L8 17 M14 5 L20 11 L14 17",
            RegionAction.Record => "M0 6.5 H14.5 V15 H0 Z M14.5 9 L20 6.5 V15 L14.5 12",
            RegionAction.Refresh => "M7.5 3.4 A8 8 0 1 0 12.5 3.4 M3.7 3 H7.5 V6.5",
            RegionAction.Cancel => "M2 3.5 L16.5 18 M2 18 L16.5 3.5",
            RegionAction.Print => "M5 7 V2 H17 V7 M5 16 H2 V7 H20 V16 H17 M5 13 H17 V20 H5 Z",
            _ => "M0.7 11 h0.5 M9 11 h0.5 M17.3 11 h0.5"
        };
        bool scan = kind == RegionAction.Ocr;
        return new Avalonia.Controls.Shapes.Path
        {
            Data = StreamGeometry.Parse(path), Width = 22, Height = 22, Stretch = Stretch.None,
            Stroke = foreground, StrokeThickness = scan ? 1.5 : kind switch {
                null => 2, RegionAction.Pen or RegionAction.Refresh => 1,
                RegionAction.Annotate or RegionAction.Cancel or RegionAction.Erase => 1.36,
                RegionAction.Undo or RegionAction.Copy or RegionAction.Pin => 1.27, _ => 1.15 },
            RenderTransformOrigin = new RelativePoint(.5,.5,RelativeUnit.Relative),
            RenderTransform = kind is RegionAction.Ocr or RegionAction.Pen or RegionAction.Refresh ? null : new ScaleTransform(.82,.82),
            StrokeLineCap = scan ? PenLineCap.Flat : PenLineCap.Round,
            StrokeJoin = scan ? PenLineJoin.Miter : PenLineJoin.Round
        };
    }

    // Layout follows SelectionToolbar.PlaceToolbar in the original desktop app.
    // Keep both final actions together. A divider belongs to the following icon
    // and never occupies a slot at the beginning or end of a wrapped row.
    private sealed class SelectionButtons(bool textMode) : Panel
    {
        private readonly List<Border> dividers = new();

        internal void AddDividers()
        {
            if (textMode) return;
            for (int i=0; i<2; ++i)
            {
                var divider = new Border { IsHitTestVisible = false, UseLayoutRounding = false };
                divider.Bind(Border.BackgroundProperty,divider.GetResourceObservable("FlyPinEdge"));
                dividers.Add(divider);
                Children.Add(divider);
            }
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            foreach (var button in Children)
                button.Measure(new Size(Math.Max(0,availableSize.Width-10),34));
            return LayoutBar(availableSize.Width,false);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            // The legacy measure retains four pixels after the final icon.
            LayoutBar(finalSize.Width+1,true);
            return finalSize;
        }

        private Size LayoutBar(double available, bool arrange)
        {
            double x = 5, y = 4, widest = 0;
            int divider = 0;
            int count = Children.Count - dividers.Count;
            for (int i = 0; i < count; i++)
            {
                var button = Children[i];
                bool group = !textMode && button.Tag is RegionAction.Edit or null;
                double gap = group && x > 5 ? 7 : 0;
                double width = button.DesiredSize.Width;
                double pair = button.Tag is RegionAction.Copy && i+1 < count &&
                    Children[i+1].Tag is RegionAction.Cancel ? Children[i+1].DesiredSize.Width+2 : 0;
                if (x > 5 && x+gap+width+pair+5 > Math.Max(96,available))
                {
                    x = 5;
                    y += 37;
                }
                else if (gap > 0)
                {
                    x += gap;
                    if (arrange) dividers[divider++].Arrange(new Rect(x-5,y+9,1,16));
                }
                if (arrange) button.Arrange(new Rect(x,y,width,34));
                x += width+2;
                widest = Math.Max(widest,x+2);
            }
            if (arrange)
                while (divider < dividers.Count) dividers[divider++].Arrange(default);
            return new Size(widest,y+37);
        }
    }

    private Border CreateActionBar()
    {
        toolButtons.Clear();
        var buttons = new SelectionButtons(toolbar.TextButtons)
        { UseLayoutRounding = false };
        var more = new List<Control>();
        string mod = OperatingSystem.IsMacOS() ? "Cmd" : "Ctrl";

        Button AddButton(RegionAction? kind, string label, string hint)
        {
            var button = new Button
            {
                Content = toolbar.TextButtons ? label : ActionIcon(kind),
                Tag = kind, UseLayoutRounding = false, Focusable = false, Padding = new(toolbar.TextButtons ? 10 : 0, 0),
                Height = 34, Width = toolbar.TextButtons ? double.NaN : 34, MinWidth = toolbar.TextButtons ? 58 : 0, MinHeight = 0,
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center,
                BorderThickness = new(0), CornerRadius = new(9), Foreground = InkForeground,
                Background = Brushes.Transparent
            };
            if (!toolbar.TextButtons) StyleIcon(button);
            AutomationProperties.SetName(button, label);
            RegisterCaption(button, hint);
            buttons.Children.Add(button);
            if (kind.HasValue) toolButtons.Add(kind.Value,button);
            return button;
        }

        var menu = moreMenu = new MenuFlyout();
        foreach (var entry in toolbar.Items)
        {
            if (entry.Place == RegionButtonPlace.Hidden) continue;
            var kind = entry.Action;
            string label = RegionToolbarSettings.Label(kind);
            string keys = kind switch
            {
                RegionAction.Copy => mod + "+C", RegionAction.Pin => mod + "+T",
                RegionAction.Ocr => "Shift+C",
                RegionAction.Undo => mod + "+Z", RegionAction.Save => mod + "+S",
                RegionAction.Scroll => "L", RegionAction.Record => "G",
                RegionAction.Print => mod + "+P", RegionAction.QuickSave => mod + "+Shift+S",
                RegionAction.Refresh => "F5", RegionAction.Cancel => "Esc", _ => ""
            };
            string hint = ToolbarCaption(kind,label,keys);
            if (entry.Place == RegionButtonPlace.More)
            {
                var item = new MenuItem { Header = label };
                AutomationProperties.SetName(item, label);
                ToolTip.SetTip(item, hint);
                menu.Opening += (_, _) =>
                {
                    item.IsEnabled = Enabled(kind);
                    bool selected = SelectedInkAction(kind);
                    item.ToggleType = selected ? MenuItemToggleType.CheckBox : MenuItemToggleType.None;
                    item.IsChecked = selected;
                };
                item.Click += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() => ChooseAction(kind));
                more.Add(item);
            }
            else
            {
                var button = AddButton(kind, label, hint);
                if (kind == RegionAction.Refresh && frameControls != null)
                {
                    bool holding = false;
                    // Handle keyboard and accessibility activation too. During a
                    // pointer gesture only release should freeze the new frame.
                    button.ClickMode = ClickMode.Press;
                    button.Click += (_, e) =>
                    {
                        e.Handled = true;
                        if (!holding && !frameControls.Busy) ChooseAction(kind);
                    };
                    button.AddHandler(PointerPressedEvent, (_, e) =>
                    {
                        if (!e.GetCurrentPoint(button).Properties.IsLeftButtonPressed) return;
                        holding = true;
                        frameControls.Begin();
                    }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
                    button.AddHandler(PointerReleasedEvent, (_, _) =>
                    {
                        if (!holding) return;
                        holding = false;
                        frameControls.Finish();
                    }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
                    button.PointerCaptureLost += (_, _) =>
                    {
                        if (!holding) return;
                        holding = false;
                        frameControls.Cancel();
                    };
                }
                else button.Click += (_, e) => { e.Handled = true; ChooseAction(kind); };
                if (kind==RegionAction.Annotate)
                    button.AddHandler(PointerPressedEvent, (_,e) =>
                    {
                        if (e.GetCurrentPoint(button).Properties.PointerUpdateKind != PointerUpdateKind.RightButtonPressed) return;
                        e.Handled=true;
                        ChooseAction(RegionAction.Annotate);
                    }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            }
        }
        if (more.Count > 0) more.Add(new Separator());
        foreach (var text in new[] { false, true })
        {
            var toggle = new MenuItem { Header = text ? "文本按钮模式" : "图标模式",
                ToggleType = MenuItemToggleType.Radio, IsChecked = text == toolbar.TextButtons };
            toggle.Click += (_, _) => ApplyToolbar(toolbar with { TextButtons = text });
            more.Add(toggle);
        }
        more.Add(new Separator());
        if ((Browsing ? browser!.Root.frameControls : frameControls) is { HasCursorMenu:true } cursorControls)
        {
            var cursorOption = new MenuItem { Header = "在截图中显示鼠标指针", ToggleType = MenuItemToggleType.CheckBox };
            menu.Opening += (_,_) =>
            {
                cursorOption.IsVisible = cursorControls.CanToggleCursor;
                cursorOption.IsEnabled = !Browsing && cursorControls.CanToggleCursor;
                cursorOption.IsChecked = cursorControls.IncludesCursor;
            };
            cursorOption.Click += (_,_) => { if (!Browsing) cursorControls.ToggleCursor(); };
            more.Add(cursorOption);
        }
        var customize = new MenuItem { Header = "自定义工具栏…" };
        customize.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is Window owner)
                await SaveWindow.ShowToolbarSettings(owner, initial: toolbar, accept: next =>
                {
                    next.Store(Portable.Data);
                    SyncToolbar(next);
                });
        };
        more.Add(customize);
        menu.ItemsSource = more;
        moreButton = AddButton(null, "更多", "更多");
        menu.Opening += (_, _) => ClearCaption();
        moreButton.Flyout = menu;
        moreButton.ContextFlyout = menu;
        buttons.AddDividers();
        var bar = new Border { Child = buttons, UseLayoutRounding = false, CornerRadius = new(12),
            Cursor = new Cursor(StandardCursorType.Hand) };
        // A recalled selection can create the bar before its owner has a theme.
        bar.Bind(Border.BackgroundProperty,bar.GetResourceObservable("FlyPinNight"));
        bar.ActualThemeVariantChanged += (_,_) =>
        {
            if (Child != bar) return;
            HighlightTools();
            ClearCaption();
            InvalidateVisual();
        };
        return bar;
    }

    private void ApplyToolbar(RegionToolbarSettings next)
    {
        if (!CanChooseAction || toolbar == next) return;
        try { next.Store(Portable.Data); }
        catch (Exception)
        {
            layerWarning = "无法保存工具栏设置，已保留原样。请检查数据目录写入权限。";
            InvalidateVisual();
            return;
        }
        layerWarning = null;
        SyncToolbar(next);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = availableSize.Width;
        if (monitorAreas.Length > 0 && recalled != null && double.IsFinite(width) && double.IsFinite(availableSize.Height))
            width = MonitorBounds(ContentRect(availableSize)).Width;
        Child?.Measure(new Size(Math.Max(0, width - 4), double.PositiveInfinity));
        return default;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Child is not { IsVisible: true } bar || recalled is not PixelRect selected) return finalSize;
        var area = ContentRect(finalSize);
        double sx = area.Width / selectionSize.Width, sy = area.Height / selectionSize.Height;
        var box = new Rect(area.X + sx * selected.X, area.Y + sy * selected.Y,
            sx * selected.Width, sy * selected.Height);
        var display = Browsing ? browser!.Root.MonitorBounds(browser.Root.ContentRect()) : MonitorBounds(area);
        if (Browsing) box = pagePanel;
        double w = Math.Min(display.Width, bar.DesiredSize.Width);
        double h = Math.Min(display.Height, bar.DesiredSize.Height);
        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        double gap = 10 / scale;
        double x = Math.Clamp(box.Right - w, display.Left, Math.Max(display.Left, display.Right - w));
        double y = box.Bottom + gap;
        if (y + h > display.Bottom)
            y = box.Top - gap - h >= display.Top ? box.Top - gap - h : Math.Max(display.Top,display.Bottom - h - 3 / scale);
        var bounds = new Rect(x, y, w, h);
        if (bar.Bounds != bounds) ClearCaption();
        bar.Arrange(bounds);
        return finalSize;
    }
}
