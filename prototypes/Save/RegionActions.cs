using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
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
            (RegionToolbarSettings.RequiresMedia(kind) && !CanStartMedia)) return false;
        if (ActionTool(kind) is PinTool tool) { UseTool(tool); return true; }
        switch (kind)
        {
            case RegionAction.Undo: ink?.Undo(); RefreshInk(); return true;
            case RegionAction.Annotate: ShowInkMenu(); return true;
            case RegionAction.Refresh: frameControls?.Begin(); frameControls?.Finish(); return true;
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
            (KeyModifiers.None, Key.P) => RegionAction.Pin,
            (KeyModifiers.None, Key.O) => RegionAction.Ocr,
            (KeyModifiers.None, Key.T) => RegionAction.Translate,
            (KeyModifiers.None, Key.Q) => RegionAction.Ask,
            (KeyModifiers.None, Key.L) => RegionAction.Scroll,
            (KeyModifiers.Shift, Key.L) => RegionAction.ScrollHorizontal,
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
        RegionAction.Refresh => frameControls != null,
        RegionAction.Scroll or RegionAction.ScrollHorizontal or RegionAction.Record => CanStartMedia,
        _ => true
    };

    private void HighlightTools()
    {
        bool direct = inkMode && ink != null && toolButtons.Keys.Any(k => ActionTool(k) == ink.Tool);
        foreach (var (kind,button) in toolButtons)
        {
            bool selected = kind == RegionAction.Ask || kind == RegionAction.Annotate && inkMode && !direct || (inkMode && ink != null && ActionTool(kind) == ink.Tool);
            button.IsEnabled = Enabled(kind);
            button.Background = selected ? Brush.Parse(Dark ? "#135044" : "#CEDFD9") : Brushes.Transparent;
            button.Foreground = selected ? InkAccent : InkForeground;
            if (button.Content is Avalonia.Controls.Shapes.Path path) path.Stroke = button.IsEnabled ? button.Foreground : Brush.Parse(Dark ? "#A4C2BD" : "#657F76");
        }
    }

    private Control ActionIcon(RegionAction? kind)
    {
        string path = kind switch
        {
            RegionAction.Box => "M1 1 H21 V21 H1 Z",
            RegionAction.Arrow => "M2 11 H20 M12 3 L20 11 L12 19",
            RegionAction.Pen => "M1 21 L3 14 L15 2 Q17 0 20 3 Q22 5 20 7 L8 19 Z M3 14 L8 19 M13 4 L18 9",
            RegionAction.Erase => "M1 13 L13 1 L21 9 L10 20 H8 Z M6 8 L14 16 M10 20 H21",
            RegionAction.Annotate => "M11 1 C-2 1 -2 20 9 21 Q13 21 11 17 C9 12 21 18 21 11 Q21 1 11 1 Z M6 9 h1 M10 5 h1 M15 6 h1 M17 10 h1 M5 14 h1",
            RegionAction.Undo => "M3 1 V7 H9 M3 7 C13 -4 26 6 15 16 L9 21",
            RegionAction.Copy => "M2 16 V1 H11 L16 6 M7 6 H15 L20 11 V21 H7 Z M15 6 V11 H20",
            RegionAction.Pin => "M2 10 H8 L10 7 H16 L20 5 V17 L16 15 H10 L8 12 H2 M8 6 V16",
            // Aurora.SoftButton.DrawTextScan uses an unscaled 18 × 18 frame centered in the button.
            RegionAction.Ocr => "M2 6 V2 H6 M16 2 H20 V6 M20 16 V20 H16 M6 20 H2 V16 M7 16 L11 6 L15 16 M9 12 H13",
            // The classic translation button combines a globe, a Latin A and a character.
            RegionAction.Translate => "M1 6 A5 5 0 1 0 11 6 A5 5 0 1 0 1 6 M1 6 H11 " +
                "M6 1 C3 3 3 9 6 11 C9 9 9 3 6 1 M2 21 L5 13 L8 21 M3 18 H7 " +
                "M15 9 V11 M10 14 V11 H20 V14 M12 14 H18 L15 16 V21 H13 M10 17 H20",
            RegionAction.Ask => "M1 2 H21 V16 H8 L3 21 V16 H1 Z",
            RegionAction.QuickSave => "M3 3 H16 L19 6 V19 H3 Z M7 3 V9 H14 V3 M7 19 V13 H15 V19",
            RegionAction.Save => "M11 1 V16 M5 10 L11 16 L17 10 M5 21 H17",
            RegionAction.Edit => "M11 6 H2 V18 H18 V11 M13 10 L21 2 M15 2 H21 V8",
            RegionAction.Scroll => "M5 8 L11 2 L17 8 M5 14 L11 20 L17 14",
            RegionAction.ScrollHorizontal => "M8 5 L2 11 L8 17 M14 5 L20 11 L14 17",
            RegionAction.Record => "M1 6 H14 V16 H1 Z M14 9 L21 6 V16 L14 13",
            RegionAction.Refresh => "M7 2 A10 10 0 1 0 15 2 M2 2 H7 V7",
            RegionAction.Cancel => "M3 3 L19 19 M3 19 L19 3",
            RegionAction.Print => "M5 7 V2 H17 V7 M5 16 H2 V7 H20 V16 H17 M5 13 H17 V20 H5 Z",
            _ => "M3 11 h0.5 M11 11 h0.5 M19 11 h0.5"
        };
        bool scan = kind == RegionAction.Ocr;
        return new Avalonia.Controls.Shapes.Path
        {
            Data = StreamGeometry.Parse(path), Width = 22, Height = 22, Stretch = Stretch.None,
            Stroke = InkForeground, StrokeThickness = scan ? 1.5 : kind == null ? 2 : 1.15,
            RenderTransformOrigin = new RelativePoint(.5,.5,RelativeUnit.Relative),
            RenderTransform = scan ? null : new ScaleTransform(.82,.82),
            StrokeLineCap = scan ? PenLineCap.Flat : PenLineCap.Round,
            StrokeJoin = scan ? PenLineJoin.Miter : PenLineJoin.Round
        };
    }

    // Layout follows SelectionToolbar.PlaceToolbar in the original desktop app.
    // Keep both final actions together. A divider belongs to the following icon
    // and never occupies a slot at the beginning or end of a wrapped row.
    private sealed class SelectionButtons(bool textMode, IBrush line) : Panel
    {
        private readonly List<Border> dividers = new();

        internal void AddDividers()
        {
            if (textMode) return;
            for (int i=0; i<2; ++i)
            {
                var divider = new Border { Background = line, IsHitTestVisible = false };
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
        var buttons = new SelectionButtons(toolbar.TextButtons, Brush.Parse(Dark ? "#39635F" : "#9AB9AE"))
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
            if (!toolbar.TextButtons)
            {
                button.Resources["ButtonBackgroundDisabled"] = Brushes.Transparent;
                button.Resources["ButtonBackgroundPointerOver"] = Brush.Parse(Dark ? "#1D4039" : "#DAEBE4");
                button.Resources["ButtonBackgroundPressed"] = Brush.Parse(Dark ? "#265549" : "#C8DED5");
            }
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
                RegionAction.Ocr => "Shift+C", RegionAction.Translate => "T", RegionAction.Ask => "Q",
                RegionAction.Undo => mod + "+Z", RegionAction.Save => mod + "+S",
                RegionAction.Scroll => "L", RegionAction.ScrollHorizontal => "Shift+L", RegionAction.Record => "G",
                RegionAction.Print => mod + "+P", RegionAction.QuickSave => mod + "+Shift+S",
                RegionAction.Refresh => "F5", RegionAction.Cancel => "Esc", _ => ""
            };
            string hint = ToolbarCaption(kind,label,keys);
            if (entry.Place == RegionButtonPlace.More)
            {
                var item = new MenuItem { Header = label + "    " + keys };
                AutomationProperties.SetName(item, label);
                ToolTip.SetTip(item, hint);
                menu.Opening += (_, _) =>
                {
                    item.IsEnabled = Enabled(kind);
                    bool selected = inkMode && ink != null && ActionTool(kind) == ink.Tool;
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
        if (frameControls != null)
        {
            var cursorOption = new MenuItem { Header = "在截图中显示鼠标指针", ToggleType = MenuItemToggleType.CheckBox };
            menu.Opening += (_,_) => cursorOption.IsChecked = frameControls.IncludesCursor;
            cursorOption.Click += (_,_) => frameControls.ToggleCursor();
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
        buttons.AddDividers();
        return new Border { Child = buttons, UseLayoutRounding = false, Background = BarBackground, CornerRadius = new(12),
            Cursor = new Cursor(StandardCursorType.Hand) };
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
        const double gap = 10;
        double x = Math.Clamp(box.Right - w, display.Left, Math.Max(display.Left, display.Right - w));
        double y = box.Bottom + gap;
        if (y + h > display.Bottom)
            y = box.Top - gap - h >= display.Top ? box.Top - gap - h : Math.Max(display.Top,display.Bottom - h - 3);
        var bounds = new Rect(x, y, w, h);
        if (bar.Bounds != bounds) ClearCaption();
        bar.Arrange(bounds);
        return finalSize;
    }
}
