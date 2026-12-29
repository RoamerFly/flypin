using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Shape = Avalonia.Controls.Shapes.Path;

namespace FlyPin.Desktop;

internal sealed partial class PinWindow
{
    private PixelPoint? paletteGripOrigin;
    private static readonly Dictionary<PinTool,(string Name,string Icon)> InkIcons = new()
    {
        [PinTool.Select] = ("选择标注", "M3 2 L20 11 L12 13 L10 21 Z M12 13 L18 20"),
        [PinTool.Box] = ("矩形", "M2 3 H20 V19 H2 Z"),
        [PinTool.Ellipse] = ("椭圆", "M2 11 A9 7 0 1 0 20 11 A9 7 0 1 0 2 11"),
        [PinTool.Spotlight] = ("聚光灯", "M1 1 H21 V21 H1 Z M5 11 A6 6 0 1 0 17 11 A6 6 0 1 0 5 11"),
        [PinTool.Magnify] = ("局部放大", "M2 9 A7 7 0 1 0 16 9 A7 7 0 1 0 2 9 M14 14 L21 21 M9 5 V13 M5 9 H13"),
        [PinTool.Pen] = ("画笔", "M2 20 L4 13 L16 1 L21 6 L9 18 Z M4 13 L9 18 M13 4 L18 9"),
        [PinTool.HighlightBox] = ("高亮", "M2 20 H18 M4 16 L7 11 L11 15 L10 17 Z M7 11 L16 2 L21 7 L12 16 Z"),
        [PinTool.Highlight] = ("荧光笔", "M2 16 Q9 6 10 11 Q11 16 20 6 M2 20 H20"),
        [PinTool.Arrow] = ("箭头", "M1 11 H21 M13 3 L21 11 L13 19"),
        [PinTool.Polyline] = ("折线", "M2 18 L7 4 L14 15 L20 4"),
        [PinTool.Curve] = ("曲线", "M2 18 C1 -11 21 34 20 4"),
        [PinTool.Text] = ("文字", "M3 7 V3 H19 V7 M11 3 V19 M7 19 H15"),
        [PinTool.Watermark] = ("水印", "M11 1 Q-6 21 11 21 Q28 21 11 1 Z M6 14 Q6 17 10 18"),
        [PinTool.Number] = ("序号", "M1 11 A10 10 0 1 0 21 11 A10 10 0 1 0 1 11 M8 8 L11 5 V17 M8 17 H14"),
        [PinTool.Mosaic] = ("马赛克", "M2 2 H20 V20 H2 Z M2 8 H20 M2 14 H20 M8 2 V20 M14 2 V20"),
        [PinTool.Cover] = ("实色遮挡", "M2 3 H20 V19 H2 Z M2 8 H20 M2 11 H20 M2 14 H20"),
        [PinTool.Erase] = ("橡皮擦", "M1 13 L13 1 L21 9 L10 20 H8 Z M6 8 L14 16 M10 20 H21"),
        [PinTool.Ignore] = ("忽略差异", "M2 2 H20 V20 H2 Z M6 6 L16 16 M6 16 L16 6")
    };

    private static Shape InkIcon(string path) => new()
    {
        Data = StreamGeometry.Parse(path), Width = 22, Height = 22,
        StrokeThickness = 1.5, StrokeJoin = PenLineJoin.Round, StrokeLineCap = PenLineCap.Round
    };

    private Control ClassicInkBar()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        var options = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Margin = new(4,2),
            MinHeight = 40, HorizontalAlignment = HorizontalAlignment.Center };
        var panel = new StackPanel { Spacing = 4, Children = { row, options } };
        var box = new Border { BorderThickness = new(1), Padding = new(5), CornerRadius = new(9), Child = panel };
        box.Bind(Border.BackgroundProperty,box.GetResourceObservable("FlyPinField"));
        box.Bind(Border.BorderBrushProperty,box.GetResourceObservable("FlyPinEdge"));
        var update = new List<Action>();
        void SetIcon(Button button,string title,string path)
        {
            var icon = InkIcon(path);
            icon.Bind(Shape.StrokeProperty,button.GetObservable(Button.ForegroundProperty));
            button.Content = icon;
            AutomationProperties.SetName(button,title);
            ToolTip.SetTip(button,title);
        }
        Button Icon(string title,string path,Action run,int width=34)
        {
            var button = new Button { Width = width, Height = 34, MinWidth = 0, MinHeight = 0, Focusable = false,
                Padding = new(0), BorderThickness = new(0), Background = Brushes.Transparent, CornerRadius = new(6),
                HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
            button.Bind(Button.ForegroundProperty,button.GetResourceObservable("FlyPinLight"));
            SetIcon(button,title,path);
            button.Click += (_,_) => { run(); refreshTools?.Invoke(); Focus(); };
            row.Children.Add(button);
            return button;
        }
        var grip = Icon("拖动工具栏", "M8 5 h.5 M14 5 h.5 M8 11 h.5 M14 11 h.5 M8 17 h.5 M14 17 h.5",()=>{},22);
        grip.Cursor = new Cursor(StandardCursorType.SizeAll);
        PixelPoint corner = default;
        double startX = 0,startY = 0;
        grip.AddHandler(PointerPressedEvent,(_,e) =>
        {
            if (!e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) return;
            paletteGripOrigin = grip.PointToScreen(e.GetPosition(grip));
            corner = box.PointToScreen(default);
            startX = palette!.HorizontalOffset;
            startY = palette.VerticalOffset;
            e.Pointer.Capture(grip);
            e.Handled = true;
        },Avalonia.Interactivity.RoutingStrategies.Tunnel);
        grip.PointerMoved += (_,e) =>
        {
            if (e.Pointer.Captured != grip || paletteGripOrigin is not { } at) return;
            var p = grip.PointToScreen(e.GetPosition(grip));
            int dx=p.X-at.X,dy=p.Y-at.Y;
            // On positioned desktops the grip must stay reachable even if
            // the pointer is dragged off-screen. Wayland places its own popup.
            if (!DesktopCapture.UsesPortal && Screens.ScreenFromPoint(p) is { } screen)
            {
                var area = screen.WorkingArea;
                var pixels = PixelSize.FromSize(box.Bounds.Size,RenderScaling);
                dx = Math.Clamp(corner.X+dx,area.X,Math.Max(area.X,area.Right-pixels.Width))-corner.X;
                dy = Math.Clamp(corner.Y+dy,area.Y,Math.Max(area.Y,area.Bottom-pixels.Height))-corner.Y;
            }
            palette!.HorizontalOffset = startX + dx/RenderScaling;
            palette.VerticalOffset = startY + dy/RenderScaling;
        };
        grip.PointerReleased += (_,e) => { paletteGripOrigin = null; e.Pointer.Capture(null); };
        grip.PointerCaptureLost += (_,_) => paletteGripOrigin = null;

        void Group(params PinTool[] values)
        {
            var current = values[0];
            var first = InkIcons[current];
            var button = Icon(first.Name, first.Icon, () => ChooseTool(current));
            var entries = new Dictionary<PinTool,MenuItem>();
            if (values.Length > 1)
            {
                var menu = new ContextMenu();
                button.ContextMenu = menu;
                foreach (var option in values)
                {
                    var item = new MenuItem { Header = InkIcons[option].Name, ToggleType = MenuItemToggleType.CheckBox };
                    item.Click += (_,_) => { ChooseTool(option); refreshTools?.Invoke(); Focus(); };
                    menu.Items.Add(item);
                    entries[option] = item;
                }
                Icon(first.Name+"选项","M7 9 L11 13 L15 9", () => menu.Open(button),18);
            }
            update.Add(() =>
            {
                if (tool != current && values.Contains(tool))
                {
                    current = tool;
                    var pair = InkIcons[current];
                    SetIcon(button,pair.Name,pair.Icon);
                }
                foreach (var (option,item) in entries) item.IsChecked = option == current;
                button.Background = current == tool ? Brush.Parse("#6049B68D") : Brushes.Transparent;
            });
        }
        Group(PinTool.Select);
        Group(PinTool.Box,PinTool.Ellipse,PinTool.Spotlight,PinTool.Magnify);
        Group(PinTool.Pen,PinTool.HighlightBox,PinTool.Highlight);
        Group(PinTool.Arrow,PinTool.Polyline,PinTool.Curve);
        Group(PinTool.Text,PinTool.Watermark);
        Group(PinTool.Number);
        Group(PinTool.Mosaic,PinTool.Cover);
        Group(PinTool.Erase);
        row.Children.Add(new Border { Width = 1, Margin = new(3,4), Background = Brush.Parse("#919AB9AE") });
        var back = Icon($"撤销   {DesktopKeys.Label}+Z","M3 1 V7 H9 M3 7 C13 -4 26 6 15 16 L9 21",()=>History(false));
        var forward = Icon($"重做   {DesktopKeys.Label}+Y","M19 1 V7 H13 M19 7 C9 -4 -4 6 7 16 L13 21",()=>History(true));
        var style = Icon("样式","M11 1 C-2 1 -2 20 9 21 Q13 21 11 17 C9 12 21 18 21 11 Q21 1 11 1 Z M6 9 h1 M10 5 h1 M15 6 h1 M17 10 h1 M5 14 h1",ShowInkStyle);
        var delete = Icon("删除   Delete","M3 5 H19 M8 5 V2 H14 V5 M5 5 L6 20 H16 L17 5 M9 9 V17 M13 9 V17",RemoveActive);
        Icon("完成   空格","M2 11 L8 17 L20 4",()=>EditInk(false)).Background = Brush.Parse("#6049B68D");

        bool syncing = false;
        var swatches = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        var custom = new Button { Content="＋",Width=25,Height=25,Padding=new(0),Focusable=false };
        AutomationProperties.SetName(custom,"自定义颜色");
        ToolTip.SetTip(custom,"自定义颜色");
        custom.Click += (_,_) => ShowInkColor();
        swatches.Children.Add(custom);
        foreach (uint color in new uint[] {0xffd84a2f,0xffe8b937,0xff4ba36a,0xff4688ed,0xff222426,0xffffffff})
        {
            var chip = new Button { Width = 23, Height = 23, Padding = new(0), CornerRadius = new(12),
                BorderBrush = Brushes.Gray, Background = new SolidColorBrush(Color.FromUInt32(color)), Focusable = false };
            chip.Click += (_,_) => { inkColor = color; UpdateStyle(true); refreshTools?.Invoke(); Focus(); };
            ToolTip.SetTip(chip,$"#{color & 0xffffff:X6}");
            update.Add(()=>chip.BorderThickness = new Thickness(inkColor == color ? 3 : 1));
            swatches.Children.Add(chip);
        }
        ComboBox Choice(string name,int width,string[] choices,Action<int> set)
        {
            var choice = new ComboBox { Name=name, Width=width, ItemsSource=choices,VerticalAlignment=VerticalAlignment.Center };
            AutomationProperties.SetName(choice,name);
            choice.SelectionChanged += (_,_) =>
            {
                if (syncing || choice.SelectedIndex < 0) return;
                set(choice.SelectedIndex);
                UpdateStyle(false);
                Focus();
            };
            options.Children.Add(choice);
            return choice;
        }
        var arrow = Choice("箭头样式",131,["实心箭头","空心箭头","双向箭头"],i=>arrowStyle=i);
        var sequence = Choice("编号",104,["1.2.3","A.B.C","a.b.c"],i=>numberStyle=i);
        var shape = Choice("外形",103,["实心圆","描边圆","方形"],i=>numberShape=i);
        var title = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        var size = new NumericUpDown { Width = 86, Height = 32, Minimum = 1, Maximum = 128, Increment = 1, FormatString = "0" };
        options.Children.Add(title);
        options.Children.Add(size);
        size.ValueChanged += (_,_) =>
        {
            if (syncing || size.Value == null) return;
            int value = (int)Math.Clamp(size.Value.Value,size.Minimum,size.Maximum);
            switch (StyleTarget)
            {
                case PinTool.Mosaic: blockSize = value; break;
                case PinTool.Number: badgeSize = value; break;
                case PinTool.Magnify: factor = value; break;
                case PinTool.Text or PinTool.Watermark: fontSize = value; break;
                default: thickness = value; break;
            }
            UpdateStyle(false);
        };
        Button Option(Action run)
        {
            var button = new Button { Focusable = false, Padding = new(6,4), FontSize = 13 };
            button.Click += (_,_) => { run(); refreshTools?.Invoke(); Focus(); };
            options.Children.Add(button);
            return button;
        }
        var edit = Option(()=>EditLabel(marks[activeMark],activeMark));
        edit.Content = "编辑文字";
        var alpha = new NumericUpDown { Minimum = 5,Maximum = 100,Width = 82,Increment = 1,FormatString = "0" };
        ToolTip.SetTip(alpha,"水印不透明度（%）");
        alpha.ValueChanged += (_,_) =>
        {
            if (syncing || alpha.Value == null) return;
            watermarkOpacity = (int)Math.Clamp(alpha.Value.Value,5,100);
            UpdateStyle(false);
        };
        var opacityLabel = new TextBlock { Text="不透明度 %", VerticalAlignment=VerticalAlignment.Center };
        AutomationProperties.SetName(alpha,"不透明度 %");
        options.Children.Add(opacityLabel);
        options.Children.Add(alpha);
        options.Children.Add(swatches);
        var hint = new TextBlock { VerticalAlignment=VerticalAlignment.Center };
        options.Children.Add(hint);
        refreshTools = () =>
        {
            syncing = true;
            foreach (var apply in update) apply();
            style.IsEnabled = activeMark >= 0 && StyleTarget is not (PinTool.Spotlight or PinTool.Ignore);
            delete.IsEnabled = activeMark >= 0;
            back.IsEnabled = undo.Count != 0;
            forward.IsEnabled = redo.Count != 0;
            var target = StyleTarget;
            hint.Text = target switch {
                PinTool.Select => "点击标注修改样式，拖动移动，按住 Alt 拖动复制",
                PinTool.Spotlight => "拖出高亮区域，其他区域自动变暗",
                PinTool.Erase => $"单击或拖动擦除标注，{DesktopKeys.Label}+Z 撤销",
                _ => ""
            };
            hint.IsVisible = !string.IsNullOrEmpty(hint.Text);
            swatches.IsVisible = !hint.IsVisible && target != PinTool.Mosaic;
            title.IsVisible = size.IsVisible = !hint.IsVisible && target is not (PinTool.Cover or PinTool.HighlightBox);
            var (name,min,max,value) = target switch
            {
                PinTool.Mosaic => ("块大小",2,128,blockSize),
                PinTool.Magnify => ("放大倍数",2,5,factor),
                PinTool.Number => ("大小",8,96,badgeSize),
                PinTool.Text or PinTool.Watermark => ("字号",8,128,fontSize),
                _ => ("线宽",1,128,thickness)
            };
            title.Text = name;
            AutomationProperties.SetName(size,name);
            size.Maximum = 128;
            size.Minimum = min;
            size.Maximum = max;
            size.Value = value;
            arrow.IsVisible = target == PinTool.Arrow;
            arrow.SelectedIndex = arrowStyle;
            sequence.IsVisible = shape.IsVisible = target == PinTool.Number;
            sequence.SelectedIndex = numberStyle;
            shape.SelectedIndex = numberShape;
            edit.IsVisible = activeMark >= 0 && target is PinTool.Text or PinTool.Watermark;
            opacityLabel.IsVisible = alpha.IsVisible = target == PinTool.Watermark;
            alpha.Value = watermarkOpacity;
            syncing = false;
        };
        refreshTools();
        return box;
    }

    private async void ShowInkStyle()
    {
        if (activeMark < 0 || bitmap == null || !Editing) return;
        try
        {
            var before = marks;
            int index = activeMark;
            bool Current() => !exiting && Editing && marks == before && activeMark == index;
            var model = new RegionInk(bitmap.PixelSize);
            model.Load(before);
            model.SelectMark(index);
            if (!await SaveWindow.EditAnnotationStyle(this,model,Current) || !Current()) return;
            var replacement = model.Marks[index] with { Points=before[index].Points };
            var next = before.ToArray();
            next[index] = replacement;
            CommitInk(next);
            if (marks != next) return;
            activeMark = index;
            ReadSelectedStyle();
            refreshTools?.Invoke();
            preview?.InvalidateVisual();
            Focus();
        }
        catch (Exception error) { ReportInk(error.Message); }
    }

    private async void ShowInkColor()
    {
        if (SessionOwner is not { } host) return;
        try
        {
            var old = marks;
            int index = activeMark;
            var color = new TextBox { Name="pinColor",Text = $"#{inkColor & 0xffffff:X6}", MaxLength = 7 };
            var cancel = new Button { Content = "取消",IsCancel = true };
            var ok = new Button { Content = "确定",IsDefault = true };
            var dialog = new Window { Title = "自定义颜色",Width = 320,SizeToContent = SizeToContent.Height,
                CanResize = false,WindowStartupLocation = WindowStartupLocation.CenterOwner,Topmost = Topmost,
                Content = new StackPanel { Margin = new(16),Spacing = 10,Children = {
                    new TextBlock { Text = "颜色（#RRGGBB）" },SaveWindow.PinColorField(color),
                    new StackPanel { Orientation = Orientation.Horizontal,HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 6,Children = { cancel,ok } }
                } } };
            ok.Click += (_,_) => dialog.Close(true);
            cancel.Click += (_,_) => dialog.Close(false);
            color.TextChanged += (_,_) => ok.IsEnabled = SaveWindow.ParsePinColor(color.Text,out _);
            if (await host.ShowSettingsDialog(dialog,this) && !exiting && marks == old && index == activeMark &&
                SaveWindow.ParsePinColor(color.Text,out var value))
            {
                inkColor = value;
                UpdateStyle(true);
                refreshTools?.Invoke();
            }
        }
        catch (Exception error) { ReportInk(error.Message); }
    }
}

public partial class SaveWindow
{
    internal static Grid PinColorField(TextBox field) => AnnotationColor(field);
    internal static bool ParsePinColor(string? raw,out uint value) => TryAnnotationColor(raw,out value);
}
