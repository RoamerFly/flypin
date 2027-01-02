using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using SkiaSharp;

namespace FlyPin.Desktop;

internal sealed partial class RecordingInkBoard : Window
{
    private readonly PixelSize size;
    private readonly Action<byte[]> publish;
    private readonly Image backdrop = new() { Stretch = Stretch.Fill };
    private readonly Image layer = new() { Stretch = Stretch.Fill };
    private readonly Grid board;
    private readonly Draft draft;
    private readonly List<Point> points = [];
    // A GNOME monitor can expose the same drawing through a transparent
    // overlay and the paused preview. Keep one vector history and one bitmap
    // for the take. Gestures and transient cues still belong to each window.
    private sealed class DrawingState
    {
        internal readonly List<PinMark[]> Undo = [], Redo = [];
        internal PinMark[] Marks = [];
        internal readonly List<RecordingInkBoard> Views = [];
        internal Bitmap? Preview;
    }

    private readonly DrawingState drawingState;
    private List<PinMark[]> undo => drawingState.Undo;
    private List<PinMark[]> redo => drawingState.Redo;
    private PinMark[] marks => drawingState.Marks;
    private IPointer? pointer;
    private PinTool tool = PinTool.Pen;
    private uint color = 0xffeb394c;
    private int thickness = 4;
    private readonly Button back = new() { Content = "撤销" };
    private readonly Button forward = new() { Content = "重做" };
    private readonly Button clear = new() { Content = "清空" };
    private readonly TextBlock status = new() { VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly StackPanel cues = new() { Orientation = Orientation.Horizontal, Spacing = 6,
        Margin = new(0, 2), IsVisible = false };
    private readonly Button leftCue = new() { Content = "左键提示", Padding = new(8, 5) };
    private readonly Button rightCue = new() { Content = "右键提示", Padding = new(8, 5) };
    private readonly DispatcherTimer ringTimer = new() { Interval = TimeSpan.FromMilliseconds(650) };
    private (PixelPoint Point, bool Secondary)? ring;
    private Button? activeTool;
    private bool? nextClick;
    private Action<PixelPoint?, bool, string?>? insertCue;

    internal Action<PixelPoint?, bool, string?>? InsertCue
    {
        get => insertCue;
        set
        {
            insertCue = value;
            cues.IsVisible = value != null;
            if (value == null && nextClick.HasValue) SelectClick(null);
        }
    }

    internal RecordingInkBoard(int width, int height, Action<byte[]> publish, PixelRect? overlay = null,
        double scale = 1, RecordingInkBoard? monitorOverlay = null)
    {
        DesktopCapture.CheckImageSize(width, height);
        size = new PixelSize(width, height);
        this.publish = publish;
        if (monitorOverlay != null && (monitorOverlay.size != size || monitorOverlay.monitorLayer == null ||
            overlay != null || monitorOverlay.drawingState.Views.Count != 1))
            throw new InvalidOperationException("原位标注与录制画面不匹配。");
        drawingState = monitorOverlay?.drawingState ?? new DrawingState();
        drawingState.Views.Add(this);
        layer.Source = drawingState.Preview;
        Closed += (_,_) =>
        {
            layer.Source = null;
            drawingState.Views.Remove(this);
            if (drawingState.Views.Count == 0)
            {
                drawingState.Preview?.Dispose();
                drawingState.Preview = null;
            }
        };
        Title = "FlyPin · 录屏标注（暂停期间的标注将在继续录制时生效）";
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Width = 900;
        Height = Math.Clamp(860d * height / width + 150, 410, 710);
        MinWidth = 510;
        MinHeight = 340;
        CanResize = true;

        // The Viewbox scales all three planes together. Pointer coordinates inside
        // the board always refer to the original recording, even after resizing.
        draft = new Draft(this) { IsHitTestVisible = false };
        board = new Grid { Width = width, Height = height, ClipToBounds = true,
            Background = Brush.Parse("#293342"), Cursor = new Cursor(StandardCursorType.Cross),
            Children = { backdrop, layer, draft } };
        board.PointerPressed += Start;
        board.PointerMoved += Move;
        board.PointerReleased += Finish;
        board.PointerCaptureLost += (_, e) => { if (pointer == e.Pointer) CancelStroke(); };
        if (overlay is PixelRect rect)
        {
            SetupOverlay(rect,scale);
            Closed += (_, _) => CancelStroke();
            return;
        }
        var canvas = new Border { Background = Brush.Parse("#111720"), CornerRadius = new(6),
            Child = new Viewbox { Stretch = Stretch.Uniform, Child = board } };
        Control toolbar,footer;
        if (DesktopCapture.UsesPortal)
        {
            toolbar = WaylandBoardTools();
            footer = status;
        }
        else
        {
            var desktop = new Button { Content = "回到桌面" };
            desktop.Classes.Add("accent");
            desktop.Click += (_, _) => Close();
            back.Click += (_, _) => History(false);
            forward.Click += (_, _) => History(true);
            clear.Click += (_, _) => { CancelStroke(); if (marks.Length > 0) Commit([]); };
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6,
                Children = { back, forward, clear, desktop } };
            footer = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8,
                Children = { status, actions } };
            Grid.SetColumn(actions, 1);
            toolbar = Toolbar();
        }
        Content = new Grid { RowDefinitions = new("Auto,*,Auto"), Margin = new(12), RowSpacing = 10,
            Children = { toolbar, canvas, footer } };
        Grid.SetRow(canvas, 1);
        Grid.SetRow(footer, 2);
        ringTimer.Tick += (_, _) => ClearRing();
        Refresh();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
            {
                if (pointer != null) CancelStroke();
                else if (nextClick.HasValue) SelectClick(null);
                else Close();
            }
            else if (TryHistoryKey(e, out bool redo))
                History(redo);
            else
            {
                // Only unconsumed canvas keys may reach the recorded hints.
                if (boardCues && e.Source == board) CanvasCommand(e);
                return;
            }
            e.Handled = true;
        };
        Closing += (_, _) => CancelGesture();
        Closed += (_, _) => Replace(backdrop, null);
    }

    internal static bool TryHistoryKey(KeyEventArgs e, out bool redo)
    {
        // Ctrl+Alt may be AltGr. Never cancel a stroke on a text chord.
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        redo = e.Key == Key.Y || shift;
        if (e.Key != Key.Z && (e.Key != Key.Y || shift)) return false;
        var modifier = e.KeyModifiers & ~KeyModifiers.Shift;
        return modifier == KeyModifiers.Control || (OperatingSystem.IsMacOS() && modifier == KeyModifiers.Meta);
    }

    private WrapPanel Toolbar()
    {
        var bar = new WrapPanel();
        (string Name, PinTool Tool)[] tools = [("画笔", PinTool.Pen), ("箭头", PinTool.Arrow),
            ("矩形", PinTool.Box), ("椭圆", PinTool.Ellipse), ("序号", PinTool.Number)];
        foreach (var (name, kind) in tools)
        {
            var button = new Button { Content = name, Margin = new(0, 2, 4, 2) };
            if (kind == tool) { activeTool = button; button.Classes.Add("accent"); }
            button.Click += (_, _) =>
            {
                activeTool?.Classes.Remove("accent");
                activeTool = button;
                tool = kind;
                SelectClick(null);
            };
            bar.Children.Add(button);
        }
        var colors = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(8, 2) };
        (string Name, uint Argb)[] swatches = [("红", 0xffeb394c), ("黄", 0xffffca20),
            ("绿", 0xff0ba577), ("蓝", 0xff1378df), ("黑", 0xff121820), ("白", 0xffffffff)];
        foreach (var (name, argb) in swatches)
        {
            var chip = new Button { Width = 30, Height = 32, Padding = new(3), Margin = new(1, 0),
                Content = new Border { Width = 18, Height = 18, CornerRadius = new(9),
                    Background = new SolidColorBrush(Color.FromUInt32(argb)), BorderBrush = Brushes.Gray,
                    BorderThickness = new(1) } };
            if (color == argb) chip.Classes.Add("accent");
            ToolTip.SetTip(chip, name + "色");
            chip.Click += (_, _) =>
            {
                CancelStroke();
                color = argb;
                foreach (var item in colors.Children) item.Classes.Remove("accent");
                chip.Classes.Add("accent");
            };
            colors.Children.Add(chip);
        }
        bar.Children.Add(colors);
        int[] widths = [2, 4, 6, 8, 12, 16];
        var line = new ComboBox { ItemsSource = widths.Select(v => $"{v} px").ToArray(),
            SelectedIndex = Array.IndexOf(widths, thickness), MinWidth = 92, Margin = new(0, 2) };
        ToolTip.SetTip(line, "线宽和序号大小");
        line.SelectionChanged += (_, _) =>
        {
            if (line.SelectedIndex >= 0) thickness = widths[line.SelectedIndex];
        };
        bar.Children.Add(line);
        AddCues();
        bar.Children.Add(cues);
        return bar;
    }

    private void AddCues()
    {
        string prefix = OperatingSystem.IsMacOS() ? "Cmd+" : "Ctrl+";
        string[] shortcuts = [
            .. new[] { "C", "V", "X", "Z", "Y", "A", "S", "F", "P", "T", "W", "Shift+Z" }.Select(key => prefix + key),
            "Tab", "Enter", "Esc", "Space", "Backspace", "Delete", "Home", "End", "Page Up", "Page Down",
            "Left", "Right", "Up", "Down", .. Enumerable.Range(1, 12).Select(n => "F" + n)
        ];
        var keys = new ComboBox { ItemsSource = shortcuts, SelectedIndex = 0, Width = 146, MaxDropDownHeight = 230 };
        var insert = new Button { Content = "插入按键提示", Padding = new(8, 5) };
        leftCue.Click += (_, _) => SelectClick(nextClick == false ? null : false);
        rightCue.Click += (_, _) => SelectClick(nextClick == true ? null : true);
        insert.Click += (_, _) =>
        {
            // Only send a fixed list entry, never typed text or keyboard events.
            int index = keys.SelectedIndex;
            if (index >= 0 && index < shortcuts.Length)
                SendCue(null, false, shortcuts[index]);
        };
        ToolTip.SetTip(leftCue, "在画面单击一次插入左键圆环，按 Esc 取消");
        ToolTip.SetTip(rightCue, "在画面单击一次插入右键圆环，按 Esc 取消");
        ToolTip.SetTip(insert, "仅显示所选按键。暂停时插入的提示将在下一段开头显示。");
        cues.Children.Add(leftCue);
        cues.Children.Add(rightCue);
        cues.Children.Add(keys);
        cues.Children.Add(insert);
    }

    private void SelectClick(bool? secondary)
    {
        CancelStroke();
        nextClick = secondary;
        leftCue.Classes.Remove("accent");
        rightCue.Classes.Remove("accent");
        activeTool?.Classes.Remove("accent");
        if (secondary.HasValue) (secondary.Value ? rightCue : leftCue).Classes.Add("accent");
        else activeTool?.Classes.Add("accent");
        Refresh();
    }

    // Pausing hides and reuses the board without raising Closing. Drop
    // unplaced cues and preview gestures, never marks or published cues.
    internal void CancelGesture()
    {
        SelectClick(null);
        ClearRing();
    }

    private void ClearRing()
    {
        ringTimer.Stop();
        ring = null;
        draft.InvalidateVisual();
    }

    private void SendCue(PixelPoint? point, bool secondary, string? shortcut)
    {
        if (insertCue == null) return;
        try { insertCue(point, secondary, shortcut); }
        catch (Exception error)
        {
            status.Text = "未插入提示。" + error.Message;
            ToolTip.SetTip(status, status.Text);
            return;
        }
        SelectClick(null);
        if (point is PixelPoint at)
        {
            // Acknowledgement on the board only. The recorder times the actual
            // cue separately, so it cannot leak into PNG layers or undo history.
            ringTimer.Stop();
            ring = (at, secondary);
            ringTimer.Start();
            draft.InvalidateVisual();
        }
        string label = shortcut ?? (secondary ? "右键" : "左键");
        status.Text = $"已插入 {label} 提示。暂停时将在下一段开头显示。";
    }

    private static void Replace(Image plane, Bitmap? next)
    {
        var previous = plane.Source as Bitmap;
        plane.Source = next;
        previous?.Dispose();
    }

    private static Bitmap Copy(SKBitmap image) => new(
        image.ColorType == SKColorType.Rgba8888 ? PixelFormat.Rgba8888 : PixelFormat.Bgra8888,
        image.AlphaType == SKAlphaType.Opaque ? AlphaFormat.Opaque : AlphaFormat.Premul, image.GetPixels(),
        new PixelSize(image.Width, image.Height), new Vector(96, 96), image.RowBytes);

    internal void SetBackdrop(SKBitmap frame)
    {
        DesktopCapture.CheckImageSize(frame.Width, frame.Height);
        if (frame.ColorType is SKColorType.Bgra8888 or SKColorType.Rgba8888 &&
            frame.AlphaType is SKAlphaType.Premul or SKAlphaType.Opaque)
            Replace(backdrop, Copy(frame));
        else
        {
            using var converted = new SKBitmap(frame.Width, frame.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using (var canvas = new SKCanvas(converted))
            {
                canvas.Clear(SKColors.Transparent);
                canvas.DrawBitmap(frame, 0, 0);
            }
            Replace(backdrop, Copy(converted));
        }
    }

    private void Refresh()
    {
        back.IsEnabled = undo.Count > 0;
        forward.IsEnabled = redo.Count > 0;
        clear.IsEnabled = marks.Length > 0;
        Changed?.Invoke();
        ToolTip.SetTip(status, null);
        if (nextClick is bool secondary)
        {
            status.Text = $"单击画面插入{(secondary ? "右键" : "左键")}圆环。暂停时将在下一段开头显示。";
            return;
        }
        status.Text = $"{size.Width} × {size.Height}  ·  " +
            (tool == PinTool.Number ? "单击添加序号" : "拖动画线，松开后写入录屏");
    }

    // History only retains immutable vectors. The reference frame never enters
    // the exported PNG or undo records, including after a clear or redo.
    private bool Apply(PinMark[] next)
    {
        Bitmap? preview = null;
        try
        {
            using var surface = new SKBitmap(size.Width, size.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
            using (var canvas = new SKCanvas(surface))
            {
                canvas.Clear(SKColors.Transparent);
                foreach (var mark in next) mark.Draw(canvas);
            }
            using var data = surface.Encode(SKEncodedImageFormat.Png, 100)
                ?? throw new IOException("无法生成标注图层。");
            if (next.Length > 0) preview = Copy(surface);
            publish(data.ToArray());
        }
        catch (Exception error)
        {
            preview?.Dispose();
            status.Text = "标注未应用。" + error.Message;
            Error?.Invoke(status.Text);
            ToolTip.SetTip(status, status.Text);
            return false;
        }
        // Publish once, then switch both views before releasing the
        // previous image. A failed publish leaves both histories intact.
        var previous = drawingState.Preview;
        drawingState.Preview = preview;
        drawingState.Marks = next;
        foreach (var view in drawingState.Views) view.layer.Source = preview;
        previous?.Dispose();
        return true;
    }

    private void Commit(PinMark[] next)
    {
        if (!FlyPin.Core.AnnotationData.ValidLayers(next, size.Width, size.Height))
        {
            status.Text = "标注过多，请先清空画板。";
            Error?.Invoke(status.Text);
            return;
        }
        var previous = marks;
        if (!Apply(next)) return;
        if (undo.Count >= 48) undo.RemoveAt(0);
        undo.Add(previous);
        redo.Clear();
        RefreshDrawing();
    }

    private void History(bool isRedo)
    {
        CancelStroke();
        var from = isRedo ? redo : undo;
        var to = isRedo ? undo : redo;
        var previous = marks;
        if (from.Count == 0 || !Apply(from[^1])) return;
        from.RemoveAt(from.Count - 1);
        to.Add(previous);
        RefreshDrawing();
    }

    private void RefreshDrawing()
    {
        foreach (var view in drawingState.Views)
        {
            if (view != this) view.CancelStroke();
            view.Refresh();
        }
    }

    private Point PositionOf(PointerEventArgs e)
    {
        var p = e.GetPosition(board);
        return new Point(Math.Clamp(Math.Floor(p.X), 0, size.Width - 1), Math.Clamp(Math.Floor(p.Y), 0, size.Height - 1));
    }

    private void Start(object? sender, PointerPressedEventArgs e)
    {
        if (pointer != null || (overlay.Width > 0 && !drawing) || !e.GetCurrentPoint(board).Properties.IsLeftButtonPressed) return;
        if (nextClick is bool secondary)
        {
            e.Handled = true;
            var p = PositionOf(e);
            SendCue(new PixelPoint(Math.Min((int)p.X, size.Width - 1), Math.Min((int)p.Y, size.Height - 1)),
                secondary, null);
            return;
        }
        var position = PositionOf(e);
        if (tool == PinTool.Number)
        {
            // Like 1.0.1, the badge belongs to the press location and
            // time. Holding or moving the pointer must not defer it.
            var at = new MarkPoint((float)position.X, (float)position.Y);
            AddStroke([at,at]);
            e.Handled = true;
            return;
        }
        pointer = e.Pointer;
        points.Add(position);
        pointer.Capture(board);
        draft.InvalidateVisual();
        e.Handled = true;
    }

    private void Move(object? sender, PointerEventArgs e)
    {
        if (pointer != e.Pointer) return;
        var point = PositionOf(e);
        if (point == points[^1]) return;
        if (points.Count > 1 && (tool != PinTool.Pen || points.Count == 65536)) points[^1] = point;
        else points.Add(point);
        draft.InvalidateVisual();
    }

    private void Finish(object? sender, PointerReleasedEventArgs e)
    {
        if (pointer != e.Pointer) return;
        e.Handled = true;
        Move(sender, e);
        if (points.Count == 1) points.Add(points[0]);
        var path = points.Select(p => new MarkPoint((float)p.X, (float)p.Y)).ToArray();
        CancelStroke();
        AddStroke(path);
    }

    internal void AddStroke(MarkPoint[] path)
    {
        if (path.Length < 2) return;
        if (tool == PinTool.Arrow && path[0] == path[^1]) return;
        if (tool is PinTool.Box or PinTool.Ellipse && (path[0].X == path[^1].X || path[0].Y == path[^1].Y)) return;
        var mark = new PinMark(tool, color, thickness, path);
        if (tool == PinTool.Number)
        {
            int sequence = marks.Count(m => m.Tool == PinTool.Number) + 1;
            int radius = overlay.Width > 0 || sharedTools != null ? 14 : 12 + thickness * 2;
            mark = mark with { Label = new PinLabel(PinLabel.Sequence(sequence, 0), radius, 0, 0, 0, 100) };
        }
        Commit([.. marks, mark]);
    }

    private void CancelStroke()
    {
        var active = pointer;
        pointer = null;
        points.Clear();
        draft.InvalidateVisual();
        if (active?.Captured == board) active.Capture(null);
    }

    private sealed class Draft(RecordingInkBoard owner) : Control
    {
        public override void Render(DrawingContext context)
        {
            if (owner.ring is { } ring)
            {
                var at = new Point(ring.Point.X + .5, ring.Point.Y + .5);
                double radius = Math.Max(6, Math.Min(owner.size.Width, owner.size.Height) / 45d);
                context.DrawEllipse(null, new Pen(Brushes.White, radius / 3), at, radius, radius);
                context.DrawEllipse(null, new Pen(ring.Secondary ? Brushes.OrangeRed : Brushes.DodgerBlue,
                    radius / 5), at, radius, radius);
            }
            var path = owner.points;
            if (path.Count == 0) return;
            var brush = new SolidColorBrush(Color.FromUInt32(owner.color));
            if (path.Count == 1)
            {
                if (owner.tool == PinTool.Pen)
                    context.DrawEllipse(brush,null,path[0],owner.thickness / 2d,owner.thickness / 2d);
                return;
            }
            var pen = new Pen(brush, owner.thickness);
            var half = new Vector(.5,.5);
            var box = new Rect(path[0] + half, path[^1] + half).Normalize();
            if (owner.tool == PinTool.Box) context.DrawRectangle(null, pen, box);
            else if (owner.tool == PinTool.Ellipse) context.DrawEllipse(null, pen, box.Center, box.Width / 2, box.Height / 2);
            else if (owner.tool == PinTool.Arrow)
            {
                // The live stroke is visible to the desktop recorder too.
                // Share the exported solid cap and flat shaft geometry.
                var end = path[^1] + half;
                if (path[0] == path[^1]) return;
                var arrow = PinMark.Arrow(path[0] + half,end,owner.thickness,0);
                if (arrow.Shaft) context.DrawLine(pen,arrow.From,arrow.To);
                var head = new StreamGeometry();
                using (var line = head.Open())
                {
                    line.BeginFigure(end - arrow.Head + arrow.Side,true);
                    line.LineTo(end);
                    line.LineTo(end - arrow.Head - arrow.Side);
                    line.EndFigure(true);
                }
                context.DrawGeometry(brush,null,head);
            }
            else
            {
                pen.LineCap = PenLineCap.Round;
                pen.LineJoin = PenLineJoin.Round;
                var shape = new StreamGeometry();
                using (var line = shape.Open())
                {
                    line.BeginFigure(path[0], false);
                    for (int i = 1; i < path.Count; i++) line.LineTo(path[i]);
                    line.EndFigure(false);
                }
                context.DrawGeometry(null, pen, shape);
            }
        }
    }
}
