using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace FlyPin.Desktop;

internal enum RegionAction { Edit, Copy, Pin, Ocr, Ask, QuickSave, Annotate, Translate, Scroll, ScrollHorizontal, Record }

internal sealed partial class RegionPicker
{
    private Action<RegionAction>? regionAction;
    private bool mediaOnToolbar;

    private bool CanChooseAction => regionAction != null && !custom && !confirmPortal && notice == null &&
        anchor == null && moving == null && recalled is { Width: >= 2, Height: >= 2, X: >= 0, Y: >= 0 } rect &&
        rect.Right <= selectionSize.Width && rect.Bottom <= selectionSize.Height;

    private bool ChooseAction(RegionAction kind)
    {
        if (!CanChooseAction || recalled is not PixelRect selected ||
            (RegionToolbarSettings.RequiresMedia(kind) && !CanStartMedia)) return false;
        regionAction!(kind);
        confirm(selected);
        return true;
    }

    private bool HandleActionKey(KeyEventArgs e)
    {
        if (!CanChooseAction) return false;
        var mod = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        RegionAction? choice = (e.KeyModifiers, e.Key) switch
        {
            (var m, Key.C) when m == mod => RegionAction.Copy,
            (var m, Key.S) when m == mod || m == KeyModifiers.Control => RegionAction.Edit,
            (var m, Key.T) when m == mod || m == KeyModifiers.Control => RegionAction.Pin,
            (KeyModifiers.Shift, Key.C) => RegionAction.Ocr,
            (KeyModifiers.None, Key.P) => RegionAction.Pin,
            (KeyModifiers.None, Key.O) => RegionAction.Ocr,
            (KeyModifiers.None, Key.T) => RegionAction.Translate,
            (KeyModifiers.None, Key.Q) => RegionAction.Ask,
            (KeyModifiers.None, Key.M) => RegionAction.Annotate,
            (KeyModifiers.None, Key.L) => RegionAction.Scroll,
            (KeyModifiers.Shift, Key.L) => RegionAction.ScrollHorizontal,
            (KeyModifiers.None, Key.G) => RegionAction.Record,
            _ => null
        };
        return choice.HasValue && ChooseAction(choice.Value);
    }

    private void UpdateActionBar()
    {
        if (!CanChooseAction)
        {
            if (Child != null) Child.IsVisible = false;
            return;
        }
        if (Child == null || mediaOnToolbar != CanStartMedia) Child = CreateActionBar();
        Child.IsVisible = true;
        InvalidateArrange();
    }

    private void SyncToolbar(RegionToolbarSettings value)
    {
        if (toolbar == value) return;
        toolbar = value;
        if (Child == null) return;
        Child = CanChooseAction ? CreateActionBar() : null;
        InvalidateMeasure();
        InvalidateArrange();
        InvalidateVisual();
    }

    private static Control ActionIcon(RegionAction? kind)
    {
        string path = kind switch
        {
            RegionAction.Copy => "M7 7 H19 V19 H7 Z M3 15 V3 H15",
            RegionAction.Pin => "M10 3 L19 12 M11 4 L6 9 H3 L13 19 V16 L18 11 M8 14 L3 19",
            RegionAction.Ocr => "M3 7 V3 H7 M15 3 H19 V7 M19 15 V19 H15 M7 19 H3 V15 M7 7 H15 M11 7 V15 M9 15 H13",
            RegionAction.Translate => "M2 5 H14 M8 2 V5 M12 5 Q10 13 3 16 M5 8 Q7 12 10 14 M11 19 L15.5 9 L20 19 M12.5 16 H18.5",
            RegionAction.Ask => "M3 4 H19 V16 H10 L5 19 V16 H3 Z M7 8 H15 M7 12 H12",
            RegionAction.Annotate => "M3 19 L4 14 L15 3 L19 7 L8 18 Z M12 6 L16 10 M13 19 H19",
            RegionAction.QuickSave => "M3 3 H16 L19 6 V19 H3 Z M7 3 V9 H14 V3 M7 19 V13 H15 V19",
            RegionAction.Edit => "M6 3 V16 H19 M3 6 H16 V19 M6 16 L16 6",
            RegionAction.Scroll => "M4 8 V3 H18 V8 M4 14 V19 H18 V14 M11 6 V16 M8 13 L11 16 L14 13",
            RegionAction.ScrollHorizontal => "M8 4 H3 V18 H8 M14 4 H19 V18 H14 M6 11 H16 M13 8 L16 11 L13 14",
            RegionAction.Record => "M2 5 H14 V17 H2 Z M14 9 L20 6 V16 L14 13",
            _ => "M4 11 H5 M10.5 11 H11.5 M17 11 H18"
        };
        return new Avalonia.Controls.Shapes.Path
        {
            Data = StreamGeometry.Parse(path), Width = 22, Height = 22, Stretch = Stretch.None,
            Stroke = Brushes.White, StrokeThickness = kind == null ? 3 : 1.7,
            StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round
        };
    }

    private Border CreateActionBar()
    {
        var buttons = new WrapPanel();
        var normal = Brush.Parse("#31534F");
        var primary = Brush.Parse("#007563");
        var more = new List<Control>();
        string mod = OperatingSystem.IsMacOS() ? "Cmd" : "Ctrl";

        mediaOnToolbar = CanStartMedia;

        Button AddButton(RegionAction? kind, string label, string hint)
        {
            var button = new Button
            {
                Content = toolbar.TextButtons ? label : ActionIcon(kind),
                Focusable = false, Padding = new(toolbar.TextButtons ? 10 : 7, 5), Margin = new(2),
                BorderThickness = new(0), CornerRadius = new(5), Foreground = Brushes.White,
                Background = kind == RegionAction.Copy ? primary : normal
            };
            AutomationProperties.SetName(button, label);
            ToolTip.SetTip(button, hint);
            buttons.Children.Add(button);
            return button;
        }

        foreach (var entry in toolbar.Items)
        {
            if (entry.Place == RegionButtonPlace.Hidden) continue;
            var kind = entry.Action;
            if (!mediaOnToolbar && RegionToolbarSettings.RequiresMedia(kind)) continue;
            string label = RegionToolbarSettings.Label(kind);
            var (description, keys) = kind switch
            {
                RegionAction.Copy => ("复制选区", mod + "+C"),
                RegionAction.Pin => ("置顶贴图", mod + "+T 或 P"),
                RegionAction.Ocr => ("识别选区文字", "Shift+C 或 O"),
                RegionAction.Translate => ("打开图片翻译，确认发送后才会联网", "T"),
                RegionAction.Ask => ("将图片加入待发送的问答草稿", "Q"),
                RegionAction.Annotate => ("在贴图上开始标注", "M"),
                RegionAction.Edit => ("打开保存编辑器", mod + "+S 或 Enter"),
                RegionAction.Scroll => ("在当前选区开始纵向滚动长截图", "L"),
                RegionAction.ScrollHorizontal => ("在当前选区开始横向滚动长截图", "Shift+L"),
                RegionAction.Record => ("以当前选区作为录屏范围，打开录屏设置", "G"),
                _ => ("按快速保存设置写入图片", mod + "+Shift+S")
            };
            string hint = description + "  " + keys;
            if (entry.Place == RegionButtonPlace.More)
            {
                var item = new MenuItem { Header = label + "    " + keys };
                AutomationProperties.SetName(item, label);
                ToolTip.SetTip(item, hint);
                item.Click += (_, _) => ChooseAction(kind);
                more.Add(item);
            }
            else
            {
                var button = AddButton(kind, label, hint);
                button.Click += (_, e) =>
                {
                    e.Handled = true;
                    ChooseAction(kind);
                };
            }
        }

        var menu = new MenuFlyout();
        var toggle = new MenuItem { Header = toolbar.TextButtons ? "切换为图标按钮" : "切换为文字按钮" };
        toggle.Click += (_, _) =>
        {
            if (!CanChooseAction) return;
            var next = toolbar with { TextButtons = !toolbar.TextButtons };
            try { next.Store(Portable.Data); }
            catch (Exception)
            {
                layerWarning = "无法保存工具栏设置，已保留原样。请检查数据目录写入权限。";
                InvalidateVisual();
                return;
            }
            layerWarning = null;
            menu.Hide();
            SyncToolbar(next);
        };
        if (more.Count > 0) more.Add(new Separator());
        more.Add(toggle);
        more.Add(new MenuItem { Header = "调整顺序和可见性请前往 设置 → 截图", IsEnabled = false });
        menu.ItemsSource = more;
        AddButton(null, "更多", "更多操作和工具栏样式").Flyout = menu;
        return new Border { Child = buttons, Padding = new(4), CornerRadius = new(8),
            Background = Brush.Parse("#F519302E"), Cursor = new Cursor(StandardCursorType.Hand) };
    }

    // This is an overlay child, not part of Render(). Nested F1 snapshots
    // therefore retain the original selection pixels without the action bar.
    protected override Size MeasureOverride(Size availableSize)
    {
        Child?.Measure(new Size(Math.Max(0, availableSize.Width - 16), double.PositiveInfinity));
        return default;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Child is not { IsVisible: true } bar || recalled is not PixelRect selected) return finalSize;
        var area = ContentRect(finalSize);
        double sx = area.Width / selectionSize.Width, sy = area.Height / selectionSize.Height;
        var box = new Rect(area.X + sx * selected.X, area.Y + sy * selected.Y,
            sx * selected.Width, sy * selected.Height);
        double w = Math.Min(finalSize.Width, bar.DesiredSize.Width);
        double h = Math.Min(finalSize.Height, bar.DesiredSize.Height);
        const double gap = 9;
        double maxX = Math.Max(0, finalSize.Width - w - 8);
        double maxY = Math.Max(0, finalSize.Height - h - 8);
        double top = Math.Min(depth == 0 ? 68 : 90, maxY);
        double x = Math.Clamp(box.Right - w, Math.Min(8, maxX), maxX);
        double y = Math.Max(top, box.Bottom + gap);
        if (y > maxY)
        {
            if (box.Top - gap - h >= top) y = box.Top - gap - h;
            else if (box.Right + gap <= maxX || box.Left - gap - w >= 8)
            {
                x = box.Right + gap <= maxX ? box.Right + gap : box.Left - gap - w;
                y = Math.Clamp(box.Bottom - h, top, maxY);
            }
            else
            {
                // A nearly full-screen region can leave no outside strip.
                // Prefer the edge with the least overlap and keep the hint free.
                y = box.Top - top > finalSize.Height - box.Bottom ? top : maxY;
            }
        }
        bar.Arrange(new Rect(x, y, w, h));
        return finalSize;
    }
}
