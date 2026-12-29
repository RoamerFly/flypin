using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace FlyPin.Desktop;

internal sealed partial class PinWindow
{
    private sealed record InkData(PinMark[] Marks,bool Hidden);
    private PinMark[] marks = [];
    private bool inkHidden;
    private readonly List<PinMark[]> undo = [], redo = [];
    private readonly List<Point> draft = new();
    private IPointer? pen;
    private Popup? palette;
    private Control? preview;
    private MenuItem? editInk, hideInk;
    private int activeMark = -1;
    private int arrowStyle;
    private bool altCopy;
    private KeyModifiers CopyModifiers => editingForSave
        ? KeyModifiers.Control | KeyModifiers.Meta | KeyModifiers.Alt : KeyModifiers.Alt;
    private PinTool tool;
    private int thickness = DesktopTheme.BoxWidth;
    private int blockSize = DesktopTheme.MosaicSize, factor = 2;
    private PinTool StyleTarget => activeMark>=0 ? marks[activeMark].Tool : tool;
    private uint inkColor = DesktopTheme.InkColor;
    private sealed record InkChoice(uint Color,int Thickness,int Arrow,int Block,int Factor,int Font,
        int Badge,int NumberStyle,int Shape,int Opacity);
    private readonly Dictionary<PinTool,InkChoice> inkChoices = new();
    private Action? refreshTools;
    private bool Editing => editingForSave || palette?.IsOpen == true;
    private const int MaxInkBytes = 8*1024*1024;

    private void SaveInk()
    {
        if (editingForSave || !persisted) return;
        try
        {
            if (marks.Length == 0) File.Delete(FileName(".ink"));
            else Write(".ink",JsonSerializer.SerializeToUtf8Bytes(new InkData(marks,inkHidden)));
        }
        catch (Exception error) { report("标注未能保存。" + error.Message); }
    }

    private void LoadInk()
    {
        if (bitmap == null || animation != null) return;
        string path = FileName(".ink");
        if (!File.Exists(path)) return;
        try
        {
            if (new FileInfo(path).Length>MaxInkBytes) throw new JsonException();
            var saved = JsonSerializer.Deserialize<InkData>(File.ReadAllBytes(path));
            if (saved?.Marks is not { Length: <=4096 } ||
                saved.Marks.Any(mark => mark==null || !mark.Valid(bitmap.PixelSize))) throw new JsonException();
            PinMark.Renumber(saved.Marks);
            PaintInk(saved.Marks,saved.Hidden);
        }
        catch (Exception) { report("标注记录无法读取，已保留原图。"); }
    }

    private void PaintInk(PinMark[] next,bool hidden)
    {
        ShowAdjusted(effects.Render(bitmap!,hidden ? null : next),bitmap!);
        activeMark = -1;
        preview?.InvalidateVisual();
        marks = next;
        inkHidden = hidden;
        hideInk!.IsEnabled = marks.Length!=0;
        hideInk.Header = hidden ? "显示标注" : "隐藏标注";
        refreshTools?.Invoke();
    }

    private void CommitInk(PinMark[] next)
    {
        PinMark.Renumber(next);
        if (next.Length>4096 || editingForSave && !ValidEditorMarks(next) ||
            JsonSerializer.SerializeToUtf8Bytes(new InkData(next,false)).Length>MaxInkBytes)
        {
            ReportInk("标注较多，请先减少笔画。");
            return;
        }
        var previous = marks;
        try { PaintInk(next,false); }
        catch (Exception error) { ReportInk("无法应用标注。" + error.Message); return; }
        if (undo.Count>=32) undo.RemoveAt(0);
        undo.Add(previous);
        redo.Clear();
        SaveInk();
        refreshTools?.Invoke();
    }

    private void History(bool forward)
    {
        CancelStroke();
        var source = forward ? redo : undo;
        var destination = forward ? undo : redo;
        if (source.Count==0) return;
        var next=source[^1];
        var old = marks;
        PaintInk(next,false);
        destination.Add(old);
        source.RemoveAt(source.Count-1);
        SaveInk();
        refreshTools?.Invoke();
    }

    private void CancelStroke()
    {
        var pointer = pen;
        pen = null;
        eraser = null;
        altCopy = false;
        vertices.Clear();
        movingVertex=-1;
        draft.Clear();
        preview?.InvalidateVisual();
        pointer?.Capture(null);
    }

    internal void BeginAnnotation()
    {
        Activate();
        EditInk(true);
    }

    private void EditInk(bool open)
    {
        if (editingForSave || palette==null || animation!=null || IsLive) return;
        CancelStroke();
        if (open && inkHidden) { PaintInk(marks,false); SaveInk(); }
        activeMark=-1;
        preview?.InvalidateVisual();
        if (open) palette.Child ??= ClassicInkBar();
        else { palette.HorizontalOffset = 0; palette.VerticalOffset = 9; }
        refreshTools?.Invoke();
        palette.IsOpen = open;
        editInk!.Header = open ? "完成标注" : "标注";
        if (Content is Border host) host.Cursor = open ? new Cursor(StandardCursorType.Cross) : null;
        Focus();
    }

    private void HideInk()
    {
        if (marks.Length==0) return;
        EditInk(false);
        PaintInk(marks,!inkHidden);
        SaveInk();
    }

    private bool InkKey(KeyEventArgs e)
    {
        if (palette==null || animation!=null || IsLive) return false;
        bool command = (e.KeyModifiers & (KeyModifiers.Control|KeyModifiers.Meta))!=0;
        if (!editingForSave && e.KeyModifiers==KeyModifiers.None && e.Key==Key.Y) return false;
        if (!editingForSave && e.Key==Key.Space && e.KeyModifiers==KeyModifiers.None) EditInk(!Editing);
        else if (!editingForSave && e.Key==Key.H && e.KeyModifiers==KeyModifiers.None) HideInk();
        else if (!Editing) return false;
        else if (HandleNodeKey(e,command)) return true;
        else if (e.Key==Key.Escape)
        {
            if (pen!=null || eraser!=null || activeMark>=0)
            {
                activeMark=-1;
                CancelStroke();
                refreshTools?.Invoke();
            }
            else EditInk(false);
        }
        else if (e.Key==Key.Z && e.KeyModifiers is (KeyModifiers.Control | KeyModifiers.Shift) or
            (KeyModifiers.Meta | KeyModifiers.Shift))
        {
            CancelStroke();
            if (marks.Length!=0) CommitInk([]);
        }
        else if (e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta && e.Key is Key.Z or Key.Y)
            History(e.Key==Key.Y);
        else if (pen!=null) return true;
        // The floating annotation palette in 1.0.1 consumes drawing commands,
        // not the underlying pin's transforms and window shortcuts. The
        // standalone save editor has no pin underneath and keeps its tool keys.
        else if (!editingForSave && e.KeyModifiers==KeyModifiers.None && e.Key is
            (>= Key.D0 and <= Key.D8) or (>= Key.NumPad0 and <= Key.NumPad8) or
            Key.V or Key.T or Key.L or Key.R or Key.F2 or Key.Left or Key.Right or Key.Up or Key.Down)
            return false;
        else if (e.KeyModifiers==KeyModifiers.None && e.Key is Key.Delete or Key.Back) RemoveActive();
        else if (e.KeyModifiers==KeyModifiers.None && e.Key>=Key.D1 && e.Key<=Key.D8)
        {
            ChooseTool((PinTool)(e.Key-Key.D1));
            refreshTools?.Invoke();
        }
        else if (e.KeyModifiers==KeyModifiers.None && e.Key is Key.D9 or Key.D0 or Key.M)
        {
            ChooseTool(e.Key switch { Key.D9=>PinTool.Mosaic, Key.D0=>PinTool.Spotlight, _=>PinTool.Magnify });
            refreshTools?.Invoke();
        }
        else if (e.Key==Key.Enter && activeMark>=0 && StyleTarget is PinTool.Text or PinTool.Watermark)
            EditLabel(marks[activeMark],activeMark);
        else if (e.KeyModifiers==KeyModifiers.None && e.Key is Key.T or Key.N or Key.W)
        {
            ChooseTool(e.Key switch { Key.T=>PinTool.Text, Key.N=>PinTool.Number, _=>PinTool.Watermark });
            refreshTools?.Invoke();
        }
        else if (e.KeyModifiers==KeyModifiers.None && e.Key is Key.L or Key.B)
        {
            ChooseTool(e.Key==Key.L ? PinTool.Polyline : PinTool.Curve);
            refreshTools?.Invoke();
        }
        else if (!command) return true;
        else return false;
        return true;
    }

    private void ChooseTool(PinTool next)
    {
        CancelStroke();
        activeMark=-1;
        // Separate per-tool palettes in both the pin and the image editor.
        // Selecting a coloured pen must not change the first solid cover.
        var choice = inkChoices.GetValueOrDefault(next) ?? new InkChoice(
            next switch {
                PinTool.Cover=>0xff000000, PinTool.HighlightBox=>0xff55ff7f,
                PinTool.Watermark=>0xffffffff, _=>DesktopTheme.InkColor
            },
            next switch {
                PinTool.Arrow=>DesktopTheme.ArrowWidth,
                PinTool.Pen or PinTool.Highlight=>DesktopTheme.PenWidth,
                _=>DesktopTheme.BoxWidth
            },0,DesktopTheme.MosaicSize,2,
            Math.Clamp((int)Math.Round(DesktopTheme.TextPixels),next==PinTool.Watermark?20:8,128),16,0,0,45);
        (inkColor,thickness,arrowStyle,blockSize,factor,fontSize,badgeSize,numberStyle,numberShape,watermarkOpacity)=choice;
        tool=next;
        if (editorNotice != null)
            editorNotice.Text = next switch
            {
                PinTool.Erase => "单击擦除最上层标注，拖动可擦除多项。松开生效，Esc 放弃本次擦除，撤销可整笔恢复。",
                PinTool.Select => "拖动移动，按住 Alt 拖动复制。按住 Shift 可沿水平或垂直方向移动。选中后可调整样式或按 Delete 移除。",
                _ => "在图片上绘制标注。滚轮浏览长图，按住 Ctrl 滚轮缩放。完成后返回保存窗口。"
            };
        preview!.InvalidateVisual();
    }

    private void RemoveActive()
    {
        if (activeMark>=0) CommitInk(marks.Where((_,i)=>i!=activeMark).ToArray());
    }

    private void UpdateStyle(bool color)
    {
        if (activeMark<0)
        {
            inkChoices[tool] = new(inkColor,thickness,arrowStyle,blockSize,factor,fontSize,badgeSize,
                numberStyle,numberShape,watermarkOpacity);
            return;
        }
        int index=activeMark;
        var next=marks.ToArray();
        var current = next[index];
        next[index] = color ? current with { Color=inkColor } :
            current.Label is { } label ? current with { Label=StyleTarget == PinTool.Number
                ? label.WithSize(badgeSize) with { Style=numberStyle, Shape=numberShape }
                : (label.Size==fontSize ? label : label.WithSize(fontSize)) with {
                    Opacity=StyleTarget==PinTool.Watermark ? watermarkOpacity : label.Opacity } } :
            current with { Width=StyleTarget==PinTool.Mosaic ? blockSize : thickness,
                Factor=StyleTarget==PinTool.Magnify ? factor : current.Factor,
                ArrowStyle=StyleTarget==PinTool.Arrow ? arrowStyle : current.ArrowStyle };
        if (next[index]==current) return;
        CommitInk(next);
        activeMark=index;
        refreshTools?.Invoke();
        preview!.InvalidateVisual();
    }

    private MarkPoint Original(Point p)
    {
        var area=PictureBounds();
        var size=SnapshotSize;
        return effects.OriginalPoint(bitmap!.PixelSize,
            (float)Math.Clamp((p.X-area.X)*size.Width/area.Width,0,size.Width),
            (float)Math.Clamp((p.Y-area.Y)*size.Height/area.Height,0,size.Height));
    }

    private PinMark MovedMark(Point end)
    {
        var a=Original(draft[0]);
        var b=Original(end);
        return marks[activeMark].Move(b.X-a.X,b.Y-a.Y,bitmap!.PixelSize,movingVertex);
    }

    private Point ConstrainMove(Point end, KeyModifiers modifiers)
    {
        if (movingVertex >= 0 || !modifiers.HasFlag(KeyModifiers.Shift)) return end;
        var start = draft[0];
        return Math.Abs(end.X - start.X) >= Math.Abs(end.Y - start.Y)
            ? new Point(end.X, start.Y) : new Point(start.X, end.Y);
    }

    private void CompleteMove(Point end, KeyModifiers modifiers)
    {
        int index = activeMark;
        var next = MovedMark(ConstrainMove(end, modifiers));
        if (next == marks[index]) return;
        bool copy = altCopy || (modifiers & CopyModifiers) != 0;
        var changed = copy ? marks.Append(next).ToArray() : marks.ToArray();
        if (copy) index = changed.Length - 1;
        changed[index] = next;
        CommitInk(changed);
        if (marks == changed) activeMark = index;
        refreshTools?.Invoke();
    }

    private PinMark InkStroke(MarkPoint[] points) =>
        new(tool, inkColor, tool == PinTool.Mosaic ? blockSize : thickness, points)
        { Factor = factor, ArrowStyle = tool == PinTool.Arrow ? arrowStyle : 0 };

    private void NextArrowStyle()
    {
        arrowStyle = (arrowStyle + 1) % 3;
        UpdateStyle(false);
    }

    private void ReadSelectedStyle()
    {
        var mark = marks[activeMark];
        inkColor=mark.Color;
        if (mark.Tool==PinTool.Arrow) arrowStyle=mark.ArrowStyle;
        if (mark.Label is { } label) LoadStyle(label);
        if (mark.Tool==PinTool.Mosaic) blockSize=mark.Width;
        else thickness=mark.Width;
        if (mark.Tool==PinTool.Magnify) factor=mark.Factor;
    }

    private void AddInk(Grid host,List<MenuItem> menu)
    {
        editInk = new MenuItem { Header="标注", InputGesture=new KeyGesture(Key.Space), IsVisible=animation==null };
        hideInk = new MenuItem { Header="隐藏标注", InputGesture=new KeyGesture(Key.H), IsEnabled=false, IsVisible=animation==null };
        editInk.Click += (_,_) => EditInk(!Editing);
        hideInk.Click += (_,_) => HideInk();
        preview = new DraftView(this) { IsHitTestVisible=false };
        host.Children.Add(preview);
        palette = new Popup { PlacementTarget=host, Placement=PlacementMode.BottomEdgeAlignedRight, VerticalOffset=9,
            IsLightDismissEnabled=false };
        host.Children.Add(palette);
        host.PointerPressed += (_,e) => {
            if (!Editing) return;
            if (pen != null) { e.Handled = true; return; }
            if (NodePress(e,host)) { e.Handled=true; return; }
            if (!e.GetCurrentPoint(host).Properties.IsLeftButtonPressed) return;
            e.Handled=true;
            if (tool==PinTool.Erase)
            {
                try { BeginErase(e.GetPosition(host)); }
                catch (Exception error) { CancelStroke(); ReportInk("无法擦除标注。" + error.Message); return; }
            }
            else if (tool==PinTool.Select)
            {
                var area=PictureBounds();
                if (area.Width<=0 || area.Height<=0) return;
                var where=Original(e.GetPosition(host));
                movingVertex=FindVertex(e.GetPosition(host),e.KeyModifiers);
                // Use the displayed image scale, including during initial layout
                // and DPI transitions when the requested zoom can be stale.
                float tolerance=(float)(4*SnapshotSize.Width/area.Width);
                if (movingVertex<0) activeMark=Array.FindLastIndex(marks,m=>m.Hit(where,tolerance));
                preview.InvalidateVisual();
                if (activeMark<0) { refreshTools?.Invoke(); return; }
                altCopy=e.KeyModifiers.HasFlag(KeyModifiers.Alt);
                ReadSelectedStyle();
                refreshTools?.Invoke();
                if (e.ClickCount == 2 && StyleTarget is PinTool.Text or PinTool.Watermark)
                {
                    EditLabel(marks[activeMark],activeMark);
                    return;
                }
            }
            pen=e.Pointer;
            draft.Clear();
            draft.Add(e.GetPosition(host));
            pen.Capture(host);
        };
        host.PointerMoved += (_,e) => {
            if (vertices.Count>0) preview.InvalidateVisual();
            if (e.Pointer!=pen) return;
            var point=e.GetPosition(host);
            if (tool==PinTool.Erase)
            {
                try { SweepErase(point); }
                catch (Exception error) { CancelStroke(); ReportInk("无法擦除标注。" + error.Message); }
                return;
            }
            if (tool==PinTool.Select) point=ConstrainMove(point,e.KeyModifiers);
            if (tool is not (PinTool.Pen or PinTool.Highlight) && draft.Count>1) draft.RemoveAt(1);
            if (draft.Count<65535 && point!=draft[^1]) draft.Add(point);
            preview.InvalidateVisual();
        };
        host.PointerCaptureLost += (_,e) => { if (pen==e.Pointer && pen.Captured!=host) CancelStroke(); };
        host.PointerReleased += (_,e) => {
            if (pen!=e.Pointer || e.InitialPressMouseButton!=MouseButton.Left) return;
            e.Handled=true;
            try
            {
                var end=e.GetPosition(host);
                if (tool==PinTool.Erase) { EndErase(end); return; }
                if (tool is PinTool.Text or PinTool.Watermark or PinTool.Number)
                {
                    var anchor=Original(draft[0]);
                    CancelStroke();
                    PlaceLabel(anchor);
                    return;
                }
                if (tool==PinTool.Select)
                {
                    CompleteMove(end,e.KeyModifiers);
                    return;
                }
                if (tool is not (PinTool.Pen or PinTool.Highlight) && draft.Count>1) draft.RemoveAt(1);
                draft.Add(end);
                var points=draft.Select(Original).ToArray();
                if (points.All(p=>p==points[0]) && tool is not (PinTool.Pen or PinTool.Highlight)) return;
                if (tool is PinTool.Mosaic or PinTool.Spotlight or PinTool.Magnify)
                {
                    int minimum=tool==PinTool.Magnify ? 2 : 1;
                    if (Math.Abs((int)points[0].X-(int)points[^1].X)<minimum ||
                        Math.Abs((int)points[0].Y-(int)points[^1].Y)<minimum) return;
                }
                CommitInk([..marks,InkStroke(points)]);
            }
            catch (Exception error) { ReportInk("标注失败。" + error.Message); }
            finally { CancelStroke(); }
        };
    }

    private Control InkBar()
    {
        var panel = new StackPanel { Spacing=3 };
        Panel NewRow() => editingForSave
            ? new WrapPanel { ItemSpacing=3, LineSpacing=3 }
            : new StackPanel { Orientation=Orientation.Horizontal,Spacing=3 };
        var row = NewRow();
        panel.Children.Add(row);
        Button Add(string label,Action action)
        {
            var button=new Button { Content=label,Padding=new Thickness(8,6),Focusable=false,
                FontSize=13,BorderThickness=new Thickness(0) };
            button.Click += (_,_) => { action(); refreshTools?.Invoke(); Focus(); };
            row.Children.Add(button);
            return button;
        }
        string[] names=["矩形","椭圆","箭头","画笔","高亮","遮挡","选择","擦除"];
        var tools=names.Select((label,index)=>Add(label,()=>ChooseTool((PinTool)index))).ToArray();
        ToolTip.SetTip(tools[(int)PinTool.Select],"7 · Alt、Ctrl 或 Cmd 拖动复制，按住 Shift 水平或垂直移动");
        ToolTip.SetTip(tools[(int)PinTool.Erase],"8 · 单击擦除最上层标注，拖动可擦除多项，Esc 取消");
        uint[] colors=[0xFFEB394C,0xFF1378DF,0xFF0BA577,0xFFFFCA20,0xFF121820,0xFFFFFFFF];
        int[] sizes=[2,4,8,12];
        var color=Add("●",()=>{ inkColor=colors[(Array.IndexOf(colors,inkColor)+1)%colors.Length]; UpdateStyle(true); });
        ToolTip.SetTip(color,"切换颜色");
        int[] fonts=[8,10,12,14,16,18,20,24,28,32,40,48,56,64,72,80,96,112,128];
        var width=Add("",()=>{
            if (StyleTarget==PinTool.Number) badgeSize=fonts[(Array.IndexOf(fonts,badgeSize)+1)%(fonts.Length-2)];
            else if (StyleTarget is PinTool.Text or PinTool.Watermark) fontSize=fonts[(Array.IndexOf(fonts,fontSize)+1)%fonts.Length];
            else thickness=sizes[(Array.IndexOf(sizes,thickness)+1)%sizes.Length];
            UpdateStyle(false);
        });
        ToolTip.SetTip(width,"切换线宽");
        var back=Add("撤销",()=>History(false));
        var forward=Add("重做",()=>History(true));
        if (!editingForSave) Add("完成",()=>EditInk(false));
        row=NewRow();
        panel.Children.Add(row);
        tools=[..tools,Add("马赛克",()=>ChooseTool(PinTool.Mosaic)),
            Add("聚光灯",()=>ChooseTool(PinTool.Spotlight)),Add("局部放大",()=>ChooseTool(PinTool.Magnify))];
        int[] blocks=[2,4,8,12,16,24,32,48,64,96,128];
        var setting=Add("",()=>{
            if (StyleTarget==PinTool.Mosaic) blockSize=blocks[(Array.IndexOf(blocks,blockSize)+1)%blocks.Length];
            else factor=factor==5 ? 2 : factor+1;
            UpdateStyle(false);
        });
        tools=[..tools,Add("文字",()=>ChooseTool(PinTool.Text)),Add("序号",()=>ChooseTool(PinTool.Number)),
            Add("水印",()=>ChooseTool(PinTool.Watermark)),Add("折线",()=>ChooseTool(PinTool.Polyline)),
            Add("曲线",()=>ChooseTool(PinTool.Curve))];
        ToolTip.SetTip(tools[(int)PinTool.Polyline],"L · 单击加点，双击、右键或 Enter 完成，退格撤点");
        ToolTip.SetTip(tools[(int)PinTool.Curve],"B · 单击加点，双击、右键或 Enter 完成，退格撤点");
        if (editingForSave) Add("忽略差异",()=>ChooseTool(PinTool.Ignore));
        var arrow=Add("",NextArrowStyle);
        ToolTip.SetTip(arrow,"切换实心、线形或双向箭头");
        var sequence=Add("",()=>{ numberStyle=(numberStyle+1)%3; UpdateStyle(false); });
        var shape=Add("",()=>{ numberShape=(numberShape+1)%3; UpdateStyle(false); });
        int[] opacities=[5,10,20,30,45,60,75,90,100];
        var alpha=Add("",()=>{ watermarkOpacity=opacities[(Array.IndexOf(opacities,watermarkOpacity)+1)%opacities.Length]; UpdateStyle(false); });
        var edit=Add("编辑文字",()=>EditLabel(marks[activeMark],activeMark));
        var style=Add("编辑样式",ShowInkStyle);
        refreshTools=()=>{
            arrow.IsVisible=StyleTarget==PinTool.Arrow;
            arrow.Content=arrowStyle switch { 1=>"线形箭头", 2=>"双向箭头", _=>"实心箭头" };
            sequence.IsVisible=shape.IsVisible=StyleTarget==PinTool.Number;
            sequence.Content=new[]{"1 2 3","A B C","a b c"}[numberStyle];
            shape.Content=new[]{"实心圆","描边圆","方形"}[numberShape];
            alpha.IsVisible=StyleTarget==PinTool.Watermark;
            alpha.Content=$"不透明度 {watermarkOpacity}%";
            edit.IsVisible=activeMark>=0 && StyleTarget is PinTool.Text or PinTool.Watermark;
            setting.IsVisible=StyleTarget is PinTool.Mosaic or PinTool.Magnify;
            setting.Content=StyleTarget==PinTool.Mosaic ? $"色块 {blockSize} px" : $"放大 {factor} 倍";
            style.IsEnabled=activeMark>=0 && StyleTarget is not (PinTool.Spotlight or PinTool.Ignore);
            color.IsEnabled=StyleTarget is not (PinTool.Mosaic or PinTool.Spotlight);
            width.IsEnabled=color.IsEnabled && StyleTarget is not (PinTool.Cover or PinTool.HighlightBox);
            for (int i=0;i<tools.Length;i++)
            {
                tools[i].Background=Brush.Parse(i==(int)tool ? "#146650" : "#EDF5F2");
                tools[i].Foreground=i==(int)tool ? Brushes.White : Brush.Parse("#123B31");
            }
            color.Foreground=new SolidColorBrush(Color.FromUInt32(inkColor));
            color.Background=inkColor==0xFFFFFFFF ? Brushes.Gray : Brushes.White;
            bool type=StyleTarget is PinTool.Text or PinTool.Number or PinTool.Watermark;
            ToolTip.SetTip(width,type ? "切换字号" : "切换线宽");
            width.Content=(StyleTarget==PinTool.Number ? badgeSize : type ? fontSize : thickness)+" px";
            back.IsEnabled=undo.Count!=0;
            forward.IsEnabled=redo.Count!=0;
        };
        refreshTools();
        if (editingForSave) return panel;
        return new Border { Background=Brushes.White,Padding=new Thickness(6),CornerRadius=new CornerRadius(8),
            BorderThickness=new Thickness(1),BorderBrush=Brush.Parse("#C7DAD4"),Child=panel };
    }

    private sealed class DraftView(PinWindow owner) : Control
    {
        public override void Render(DrawingContext context)
        {
            if (owner.eraser != null)
            {
                owner.DrawEraser(context);
                return;
            }
            if (owner.vertices.Count>0)
            {
                owner.DrawNodes(context,owner.vertices,owner.tool==PinTool.Curve,true);
                return;
            }
            var points=owner.draft;
            if (owner.activeMark>=0 && owner.Editing)
            {
                var mark=points.Count<2 ? owner.marks[owner.activeMark] : owner.MovedMark(points[^1]);
                if (mark.HasNodes)
                {
                    owner.DrawNodes(context,mark.Points,mark.Tool==PinTool.Curve,false);
                    return;
                }
                var area=owner.PictureBounds();
                var size=owner.SnapshotSize;
                var raw=owner.bitmap!.PixelSize;
                var corners=mark.SelectionPoints().Select(p=>owner.effects.ViewPoint(raw,p)).ToArray();
                double x=area.X+corners.Min(p=>p.X)*area.Width/size.Width;
                double y=area.Y+corners.Min(p=>p.Y)*area.Height/size.Height;
                double right=area.X+corners.Max(p=>p.X)*area.Width/size.Width;
                double bottom=area.Y+corners.Max(p=>p.Y)*area.Height/size.Height;
                var rect=new Rect(x-4,y-4,right-x+8,bottom-y+8);
                context.DrawRectangle(null,new Pen(Brushes.White,3),rect);
                context.DrawRectangle(null,new Pen(Brushes.Teal,1),rect);
                return;
            }
            if (points.Count<2 || owner.tool is PinTool.Text or PinTool.Number or PinTool.Watermark) return;
            var brush=new SolidColorBrush(Color.FromUInt32(owner.inkColor));
            var tool=owner.tool;
            if (tool==PinTool.Highlight) brush.Opacity=.38;
            var line=new Pen(brush,owner.thickness*owner.zoom*(tool==PinTool.Highlight ? 4 : 1));
            var bounds=new Rect(points[0],points[^1]).Normalize();
            using var clip=context.PushClip(owner.PictureBounds());
            if (tool==PinTool.Ellipse) context.DrawEllipse(null,line,bounds.Center,bounds.Width/2,bounds.Height/2);
            else if (tool is PinTool.Box or PinTool.Magnify or PinTool.Spotlight or PinTool.Mosaic or PinTool.Ignore) context.DrawRectangle(null,line,bounds);
            else if (tool == PinTool.HighlightBox) { brush.Opacity = .37; context.FillRectangle(brush,bounds); }
            else if (tool==PinTool.Cover) context.FillRectangle(brush,bounds);
            else if (tool==PinTool.Arrow)
            {
                var end=points[^1];
                if (end==points[0]) return;
                var arrow=PinMark.Arrow(points[0],end,line.Thickness,owner.arrowStyle);
                bool open=owner.arrowStyle==1;
                if (arrow.Shaft) context.DrawLine(line,arrow.From,arrow.To);
                void Head(Point tip, Vector direction)
                {
                    var triangle=new StreamGeometry();
                    using (var path=triangle.Open())
                    {
                        path.BeginFigure(tip-direction+arrow.Side,!open);
                        path.LineTo(tip);
                        path.LineTo(tip-direction-arrow.Side);
                        path.EndFigure(!open);
                    }
                    context.DrawGeometry(open ? null : brush,open ? line : null,triangle);
                }
                Head(end,arrow.Head);
                if (owner.arrowStyle==2) Head(points[0],-arrow.Head);
            }
            else for (int i=1;i<points.Count;i++) context.DrawLine(line,points[i-1],points[i]);
        }
    }
}
