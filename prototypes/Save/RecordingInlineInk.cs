using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;

namespace FlyPin.Desktop;

internal sealed partial class RecordingInkBoard
{
    internal event Action? Changed;
    internal event Action<string>? Error;
    private PixelRect overlay;
    private bool drawing;
    internal bool HasMarks => marks.Length != 0;
    internal bool CanUndo => undo.Count > 0;
    internal bool CanRedo => redo.Count > 0;

    private void SetupOverlay(PixelRect rect, double scale)
    {
        overlay = rect;
        Title = "录制标注";
        WindowStartupLocation = WindowStartupLocation.Manual;
        WindowDecorations = WindowDecorations.None;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        ShowActivated = ShowInTaskbar = CanResize = false;
        Topmost = true;
        MinHeight = MinWidth = 0;
        Width = rect.Width / scale;
        Height = rect.Height / scale;
        Background = Brushes.Transparent;
        Position = rect.Position;
        Content = new Viewbox { Stretch = Stretch.Fill, Child = board };
        board.Background = Brush.Parse("#01000000");
        Closing += (_,e) => { if (drawing) { e.Cancel = true; ReturnToDesktop?.Invoke(); } };
    }

    internal Action? ReturnToDesktop;
    internal void SelectInline(PinTool? next, uint argb, int width)
    {
        CancelStroke();
        drawing = next != null;
        if (next != null) tool = next.Value;
        color = argb;
        thickness = width > 0 ? width : tool switch
        {
            PinTool.Pen => DesktopTheme.PenWidth,
            PinTool.Arrow => DesktopTheme.ArrowWidth,
            _ => DesktopTheme.BoxWidth
        };
        if (!drawing && !HasMarks) { Hide(); return; }
        if (!IsVisible)
        {
            Show();
            Position = overlay.Position;
            if (ActualTransparencyLevel == WindowTransparencyLevel.None)
            {
                Hide();
                throw new IOException("系统不支持透明绘制层，已改用标注面板。");
            }
        }
        IsHitTestVisible = drawing;
        try { PinInput.SetPassThrough(this, !drawing); }
        catch { Hide(); throw; }
    }

    internal void InlineHistory(bool redo) => History(redo);
    internal void InlineClear() { CancelStroke(); if (HasMarks) Commit([]); }
    internal void ReleaseOverlay() { drawing = false; Close(); }
}

internal sealed class RecordingInlineInk : IDisposable
{
    private readonly RecordingInkBoard overlay;
    private readonly List<Button> tools = [];
    private readonly Button undo, redo, clear, color, width;
    private static readonly PinTool?[] Modes = [null,PinTool.Pen,PinTool.Arrow,PinTool.Box,PinTool.Ellipse,PinTool.Number];
    private readonly uint[] colors = [DesktopTheme.InkColor,0xff7ceec0,0xffffd700,0xffffffff,0xff00bfff];
    private readonly int[] widths = [0,3,6,12];
    private int selected, shade, line;
    private readonly Window bar;
    private readonly Action<string> failed;
    private bool blocked;
    internal StackPanel Panel { get; } = new() { Spacing = 4 };
    internal bool Active => selected != 0;

    internal RecordingInlineInk(Window bar, PixelRect target, PixelSize pixels, double scale,
        Action<byte[]> publish, Action<string> failed)
    {
        this.bar = bar;
        this.failed = failed;
        overlay = new RecordingInkBoard(pixels.Width,pixels.Height,publish,target,scale);
        overlay.Error += failed;
        overlay.ReturnToDesktop = () => Choose(0);
        overlay.KeyDown += Keys;
        bar.KeyDown += Keys;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3 };
        var settings = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3 };
        Panel.Children.Add(row);
        Panel.Children.Add(settings);
        Button Add(StackPanel parent, string name, int pixels, Action action)
        {
            var button = new Button { Content = name, Width = pixels, Height = 33, Padding = new(3,0),
                HorizontalContentAlignment = HorizontalAlignment.Center };
            parent.Children.Add(button);
            button.Click += (_,_) => action();
            return button;
        }
        foreach (var label in new[] { "操作桌面","画笔","箭头","矩形","椭圆","序号" })
        {
            int index = tools.Count;
            tools.Add(Add(row,label,index == 0 ? 94 : 61,() => Choose(index)));
        }
        color = Add(settings,"换色",82,() => { shade = (shade+1)%colors.Length; Refresh(); });
        width = Add(settings,"默认粗细",92,() => { line = (line+1)%widths.Length; Refresh(); });
        undo = Add(settings,"撤销",70,() => overlay.InlineHistory(false));
        redo = Add(settings,"重做",70,() => overlay.InlineHistory(true));
        clear = Add(settings,"清空",76,overlay.InlineClear);
        overlay.Changed += Refresh;
        Refresh();
    }

    private void Choose(int index)
    {
        selected = selected == index ? 0 : index;
        Refresh();
    }

    private void Refresh()
    {
        for (int i = 0; i < tools.Count; i++) tools[i].Classes.Set("accent", selected == i);
        color.BorderThickness = new(0,0,0,3);
        color.BorderBrush = new SolidColorBrush(Color.FromUInt32(colors[shade]));
        width.Content = line == 0 ? "默认粗细" : $"{widths[line]} px";
        undo.IsEnabled = overlay.CanUndo;
        redo.IsEnabled = overlay.CanRedo;
        clear.IsEnabled = overlay.HasMarks;
        if (blocked) return;
        try { overlay.SelectInline(Modes[selected],colors[shade],widths[line]); }
        catch (Exception e) { selected = 0; overlay.Hide(); failed(e.Message); }
    }

    private void Keys(object? sender, KeyEventArgs e)
    {
        if (blocked) return;
        if (e.Key == Key.Escape && selected != 0) Choose(0);
        else if ((e.KeyModifiers & (KeyModifiers.Control|KeyModifiers.Meta)) != 0 && e.Key is Key.Z or Key.Y)
            overlay.InlineHistory(e.Key == Key.Y || e.KeyModifiers.HasFlag(KeyModifiers.Shift));
        else return;
        e.Handled = true;
    }

    internal void Suspend(bool value)
    {
        blocked = value;
        Panel.IsEnabled = !value;
        if (!value) Refresh();
        else overlay.Hide();
    }

    public void Dispose()
    {
        bar.KeyDown -= Keys;
        overlay.ReleaseOverlay();
    }
}
