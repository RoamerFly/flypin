using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

internal enum CaptureAction
{
    Edit,
    Copy,
    Save,
    Pin,
    Record,
    Ask,
    Long,
    Translate,
    CopyText,
    QuickSave,
    Print
}

internal partial class Selector
{
    [Flags]
    enum Grip
    {
        None = 0,
        Left = 1,
        Right = 2,
        Top = 4,
        Bottom = 8,
        Move = 16
    }
    readonly bool immediate;
    readonly CaptureAction primary;
    internal CaptureAction ActionTaken { get; private set; }
    Rectangle selected, original, shapeBounds;
    Panel toolbar;
    Grip grip;
    double aspectRatio;

    GraphicsPath Shape(Rectangle destination)
    {
        var mask = new GraphicsPath(FillMode.Winding);
        if (mode == 0)
            mask.AddRectangle(destination);
        else if (mode == 1)
            mask.AddEllipse(destination);
        else
        {
            if (mode == 4)
                mask.AddRectangles(blocks.ToArray());
            else
                mask.AddPolygon(path.ToArray());
            using (var transform = new Matrix(shapeBounds, new[] { destination.Location,
                                                                   new Point(destination.Right, destination.Top),
                                                                   new Point(destination.Left, destination.Bottom) }))
                mask.Transform(transform);
        }
        return mask;
    }

    void Stage(Rectangle area)
    {
        dragging = false;
        Capture = false;
        selected = shapeBounds = area;
        if (immediate)
        {
            Complete(primary);
            return;
        }
        EnsureToolbar();
        SetPageActions();
        PlaceToolbar();
        Invalidate();
    }
    void EnsureToolbar()
    {
        if (toolbar == null)
        {
            toolbar = new Panel { BackColor = Aurora.Night, TabStop = false };
            toolbar.Paint += PaintToolbarDividers;
            toolbar.VisibleChanged += (s,e)=>{if(!toolbar.Visible && !Disposing) ClearToolbarTip();};
            StyleToolbarTips();
            BuildInkTools();
            AddAction(CaptureAction.Edit,"\uE8A7",primary==CaptureAction.Edit ? "Enter" : "");
            AddAction(CaptureAction.Copy,"\uE8C8","Ctrl+C");
            AddAction(CaptureAction.Save,"\uE896","Ctrl+S");
            AddAction(CaptureAction.Pin,"\uE718","Ctrl+T");
            AddAction(CaptureAction.Long,"\uEC8F","L");
            AddAction(CaptureAction.Record,"\uE714","G");
            AddAction(CaptureAction.Ask,"\uE8BD",primary==CaptureAction.Ask ? "Enter" : "");
            AddAction(CaptureAction.Translate,"\uF2B7","");
            AddAction(CaptureAction.CopyText,"\uE8C1","Shift+C");
            AddAction(CaptureAction.QuickSave,"\uE74E","Ctrl+Shift+S");
            AddAction(CaptureAction.Print,"\uE749","Ctrl+P");
            BuildRefreshButton();
            AddToolbarButton("cancel", "\uE711", "取消（Esc）", () => {if(Browsing) LeaveCaptureHistory();else FinishSelection(DialogResult.Cancel);});
            var more=AddToolbarButton("toolbarOptions", "\uE712", "更多", ShowToolbarMenu);
            BuildToolbarMenu(more);
            Controls.Add(toolbar);
        }
    }
    void SetPageActions()
    {
        toolbar.Controls["actionRecord"].Enabled = toolbar.Controls["actionLong"].Enabled = !Browsing && !Masked && !NestedLayer;
        toolbar.Controls["refreshFrame"].Enabled=!Browsing && !NestedLayer;
        cursorItem.Enabled=!Browsing;
        var cancel = toolbar.Controls["cancel"];
        cancel.AccessibleDescription = Browsing || NestedLayer ? "返回（Esc）" : "取消（Esc）";
    }

    void AddAction(CaptureAction action,string glyph,string shortcut)
    {
        string id="action"+action, title=CaptureButton.Label(id);
        var button=AddToolbarButton(id,glyph,
            shortcut.Length==0 ? title : title+"（"+shortcut+"）", () => Complete(action));
        button.Primary=action==CaptureAction.Ask;
    }
    bool StartsIconGroup(Control button)
    {
        return !TextButtons && (button.Name=="actionEdit" || button.Name=="toolbarOptions");
    }
    void PaintToolbarDividers(object sender,PaintEventArgs e)
    {
        using(var pen=new Pen(Aurora.Edge))
            foreach(Control button in primaryButtons)
                if(StartsIconGroup(button) && button.Left>5)
                    e.Graphics.DrawLine(pen,button.Left-5,button.Top+9,button.Left-5,button.Bottom-9);
    }
    void PlaceToolbar()
    {
        ClearToolbarTip();
        if(!Browsing) PositionInkCanvas();
        var at=Browsing ? historyPanel.Bounds : selected;
        var center = PointToScreen(Desktop.Center(at));
        var bounds = Rectangle.Intersect(ClientRectangle,RectangleToClient(Screen.FromPoint(center).Bounds));
        int available=Math.Max(96,bounds.Width-4), left=5, top=4, longest=0;
        for(int i=0;i<primaryButtons.Count;i++)
        {
            var button=primaryButtons[i];
            int gap=StartsIconGroup(button) ? 7 : 0;
            int together=i+1<primaryButtons.Count && button.Name=="actionCopy" && primaryButtons[i+1].Name=="cancel"
                ? primaryButtons[i+1].Width+2 : 0;
            if(left>5 && left+gap+button.Width+together+5>available){ left=5; top+=37; }
            else if(left>5) left+=gap;
            button.Location=new Point(left,top);
            left+=button.Width+2;
            longest=Math.Max(longest,left+2);
        }
        var size=new Size(longest,top+37);
        if(toolbar.Region==null || toolbar.Size!=size)
        {
            toolbar.Size=size;
            using(var shape=Aurora.Rounded(toolbar.ClientRectangle,12))
            {
                var previous=toolbar.Region;
                toolbar.Region=new Region(shape);
                if(previous!=null) previous.Dispose();
            }
        }
        int x = Math.Max(bounds.Left, Math.Min(at.Right - toolbar.Width, bounds.Right - toolbar.Width));
        int y = at.Bottom + 10;
        if (y + toolbar.Height > bounds.Bottom)
            y = at.Top - 10 - toolbar.Height >= bounds.Top ? at.Top - 10 - toolbar.Height
                                                                 : bounds.Bottom - toolbar.Height - 3;
        toolbar.Location = new Point(x, Math.Max(bounds.Top, y));
        toolbar.Visible=!toolbarHidden;
        toolbar.BringToFront();
        toolbar.Invalidate();
    }

    void Complete(CaptureAction action)
    {
        if(action==CaptureAction.CopyText && PreviewText!=null && !InkPreferences.OcrDirectCopy)
        {
            ClearToolbarTip();
            Result=selected;
            Result.Offset(desktop.Location);
            using(var source=Browsing ? historyPage.Image(true) : Cut()) PreviewText(source);
            return;
        }
        ActionTaken = action;
        if(Browsing)
        {
            Result=HistoryPinBounds();
            FinishSelection(DialogResult.OK);
            return;
        }
        Result = selected;
        Result.Offset(desktop.Location);
        Target = selected == ClientRectangle ? IntPtr.Zero : Find(Desktop.Center(selected));
        FinishSelection(DialogResult.OK);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys key)
    {
        if(LocalCaptureKey!=Keys.None && key==LocalCaptureKey)
        {
            if((msg.LParam.ToInt64() & (1L<<30))==0) RequestCaptureLayer();
            return true;
        }
        if(!liveView && previous==null && (key==Keys.Oemcomma || key==Keys.OemPeriod))
        { BrowseCapture(key==Keys.Oemcomma ? 1 : -1);return true; }
        if(Browsing && (key==Keys.R || key==(Keys.Shift|Keys.R))) LeaveCaptureHistory();
        if(Browsing && HistoryCommand(key)) return true;
        if(Browsing && (key==Keys.F5 || key==Keys.Oemtilde || key==Keys.L || key==Keys.G)) return true;
        if(previous==null && !NestedLayer && key==Keys.F5) { BeginLiveView(); return true; }
        if(liveView && key==Keys.Escape) { FinishLiveView(false); return true; }
        if(liveView) return true;
        if(key==Keys.Escape && !Browsing && selected.IsEmpty)
        { FinishSelection(DialogResult.Cancel); return true; }
        if(previous==null && (key==Keys.R || key==(Keys.Shift|Keys.R)))
        {
            RecallRegion(key==Keys.R ? 1 : -1);
            return true;
        }
        if(previous==null && key==Keys.M)
        {
            magnifier=!magnifier;
            Invalidate(true);
            return true;
        }
        if(previous==null && key==Keys.Oemtilde) { ShowCapturedCursor(!includeCursor); return true; }
        if(previous==null && (key==Keys.W || key==Keys.A || key==Keys.S || key==Keys.D))
        {
            Point mouse=Cursor.Position;
            if(key==Keys.W) mouse.Y--;
            if(key==Keys.S) mouse.Y++;
            if(key==Keys.A) mouse.X--;
            if(key==Keys.D) mouse.X++;
            Cursor.Position=new Point(Clamp(mouse.X,desktop.Left,desktop.Right-1),Clamp(mouse.Y,desktop.Top,desktop.Bottom-1));
            return true;
        }
        if (Browsing || !selected.IsEmpty)
        {
            if(key==(Keys.Shift|Keys.C)) { Complete(CaptureAction.CopyText); return true; }
            if(key==(Keys.Control|Keys.Shift|Keys.S)) { Complete(CaptureAction.QuickSave); return true; }
            if(key==(Keys.Control|Keys.P)) { Complete(CaptureAction.Print); return true; }
            if(key==Keys.Space && grip==Grip.None)
            {
                toolbarHidden=!toolbarHidden;
                PlaceToolbar(); Invalidate(); return true;
            }
            if (InkKey(key)) return true;
            if (!Browsing && grip == Grip.None && NudgeSelection(key))
            {
                PlaceToolbar();
                Invalidate();
                return true;
            }
            if (key == Keys.Enter)
            {
                Complete(primary);
                return true;
            }
            if (key == Keys.Escape)
            {
                FinishSelection(DialogResult.Cancel);
                return true;
            }
            if (key == (Keys.Control | Keys.T))
            {
                Complete(CaptureAction.Pin);
                return true;
            }
            if (key == Keys.Apps || key == (Keys.Shift | Keys.F10))
            {
                ShowToolbarMenu();
                return true;
            }
            if (key == Keys.G && !Masked && !NestedLayer)
            {
                Complete(CaptureAction.Record);
                return true;
            }
            if (key == Keys.L && !Masked && !NestedLayer)
            {
                Complete(CaptureAction.Long);
                return true;
            }
            if (key == (Keys.Control | Keys.C))
            {
                Complete(CaptureAction.Copy);
                return true;
            }
            if (key == (Keys.Control | Keys.S))
            {
                Complete(CaptureAction.Save);
                return true;
            }
        }
        return base.ProcessCmdKey(ref msg, key);
    }
    bool NudgeSelection(Keys key)
    {
        var modifiers = key & Keys.Modifiers;
        if (modifiers != Keys.None && modifiers != Keys.Control && modifiers != Keys.Shift) return false;
        int dx = 0, dy = 0;
        switch (key & Keys.KeyCode)
        {
            case Keys.Left: dx = -1; break;
            case Keys.Right: dx = 1; break;
            case Keys.Up: dy = -1; break;
            case Keys.Down: dy = 1; break;
            default: return false;
        }
        if (modifiers == Keys.None)
        {
            selected.Location = new Point(Clamp(selected.X + dx,0,Width-selected.Width),
                                          Clamp(selected.Y + dy,0,Height-selected.Height));
            return true;
        }
        int sign = modifiers == Keys.Control ? 1 : -1;
        int l = selected.Left, r = selected.Right, t = selected.Top, b = selected.Bottom;
        if (dx < 0) l = Clamp(l - sign,0,r-2);
        if (dx > 0) r = Clamp(r + sign,l+2,Width);
        if (dy < 0) t = Clamp(t - sign,0,b-2);
        if (dy > 0) b = Clamp(b + sign,t+2,Height);
        var edge=dx<0 ? Grip.Left : dx>0 ? Grip.Right : dy<0 ? Grip.Top : Grip.Bottom;
        selected = WithAspectRatio(selected,Rectangle.FromLTRB(l,t,r,b),edge);
        return true;
    }

    Grip Hit(Point p)
    {
        var edge = selected;
        edge.Inflate(6, 6);
        if (!edge.Contains(p))
            return Grip.None;
        var h = Grip.None;
        if (Math.Abs(p.X - selected.Left) <= 5)
            h |= Grip.Left;
        else if (Math.Abs(p.X - selected.Right) <= 5)
            h |= Grip.Right;
        if (Math.Abs(p.Y - selected.Top) <= 5)
            h |= Grip.Top;
        else if (Math.Abs(p.Y - selected.Bottom) <= 5)
            h |= Grip.Bottom;
        return h != Grip.None ? h : selected.Contains(p) ? Grip.Move : Grip.None;
    }

    static Cursor GripCursor(Grip h)
    {
        switch (h)
        {
        case Grip.Left:
        case Grip.Right:
            return SelectionCursor.Horizontal;
        case Grip.Top:
        case Grip.Bottom:
            return SelectionCursor.Vertical;
        case Grip.Left | Grip.Top:
        case Grip.Right | Grip.Bottom:
            return SelectionCursor.Away;
        case Grip.Right | Grip.Top:
        case Grip.Left | Grip.Bottom:
            return SelectionCursor.Across;
        case Grip.Move:
            return SelectionCursor.Move;
        default:
            return Cursors.Cross;
        }
    }
    static int Clamp(int value, int low, int high)
    {
        return Math.Max(low, Math.Min(high, value));
    }
    void Adjust(Point p)
    {
        int dx = p.X - start.X, dy = p.Y - start.Y;
        if (grip == Grip.Move)
            selected =
                new Rectangle(Clamp(original.X + dx, 0, Width - original.Width),
                              Clamp(original.Y + dy, 0, Height - original.Height), original.Width, original.Height);
        else
        {
            int l = original.Left, t = original.Top, r = original.Right, b = original.Bottom;
            if ((grip & Grip.Left) != 0)
                l = Clamp(l + dx, 0, r - 2);
            if ((grip & Grip.Right) != 0)
                r = Clamp(r + dx, l + 2, ClientSize.Width);
            if ((grip & Grip.Top) != 0)
                t = Clamp(t + dy, 0, b - 2);
            if ((grip & Grip.Bottom) != 0)
                b = Clamp(b + dy, t + 2, ClientSize.Height);
            selected = WithAspectRatio(original,Rectangle.FromLTRB(l,t,r,b),grip);
        }
        Invalidate();
    }

    Rectangle WithAspectRatio(Rectangle before,Rectangle candidate,Grip edges)
    {
        if(aspectRatio<=0 || Masked) return candidate;
        bool left=(edges&Grip.Left)!=0, right=(edges&Grip.Right)!=0;
        bool top=(edges&Grip.Top)!=0, bottom=(edges&Grip.Bottom)!=0;
        bool changesWidth=left || right, changesHeight=top || bottom;
        var center=Desktop.Center(before);
        int availableWidth=left ? before.Right : right ? Width-before.Left : 2*Math.Min(center.X,Width-center.X);
        int availableHeight=top ? before.Bottom : bottom ? Height-before.Top : 2*Math.Min(center.Y,Height-center.Y);
        double widthChange=Math.Abs(candidate.Width/(double)before.Width-1);
        double heightChange=Math.Abs(candidate.Height/(double)before.Height-1);
        bool useWidth=changesWidth && (!changesHeight || widthChange>=heightChange);
        int min=(int)Math.Ceiling(Math.Max(2,2*aspectRatio));
        int max=Math.Min(availableWidth,(int)Math.Floor(availableHeight*aspectRatio));
        if(max<min) return before;
        int w=Clamp((int)Math.Round(useWidth ? candidate.Width : candidate.Height*aspectRatio),min,max);
        int h=Clamp((int)Math.Round(w/aspectRatio),2,availableHeight);
        int x=left ? before.Right-w : right ? before.Left : center.X-w/2;
        int y=top ? before.Bottom-h : bottom ? before.Top : center.Y-h/2;
        return new Rectangle(x,y,w,h);
    }

    void PaintSelection(Graphics g)
    {
        using (var mask = Shape(selected))
        {
            var state = g.Save();
            g.SetClip(mask);
            if (HasInk && !inkCanvas.Visible)
            {
                overlayInk.DrawSource(g,frame,new Rectangle(Point.Empty,frame.Size));
                using (var sourceMask = Masked ? new Region(mask) : null)
                    overlayInk.DrawMarks(g,frame,sampleBounds:selected,sourceMask:sourceMask);
            }
            else g.DrawImageUnscaled(frame, 0, 0);
            g.Restore(state);
        }
        using (var pen = new Pen(Aurora.Mint, 2)) g.DrawRectangle(pen, selected);
        foreach (int x in new[] { selected.Left, selected.Left + selected.Width / 2, selected.Right })
            foreach (int y in new[] { selected.Top, selected.Top + selected.Height / 2, selected.Bottom })
            {
                if (x == selected.Left + selected.Width / 2 && y == selected.Top + selected.Height / 2)
                    continue;
                using (var shape = Aurora.Rounded(new RectangleF(x-3.5f,y-3.5f,7,7),2))
                using (var fill = new SolidBrush(Aurora.Light))
                using (var border = new Pen(Aurora.Edge))
                {
                    g.FillPath(fill,shape);
                    g.DrawPath(border,shape);
                }
            }
        string label = (desktop.X + selected.X) + ", " + (desktop.Y + selected.Y) + "   ·   " +
                       selected.Width + " × " + selected.Height + " px";
        var size = TextRenderer.MeasureText(label, Font);
        var badge = new Rectangle(Clamp(selected.Left,0,Width-size.Width-12),
                                  selected.Top >= size.Height + 6 ? selected.Top - size.Height - 6 : selected.Top + 5,
                                  size.Width + 12, size.Height + 4);
        using (var shape = Aurora.Rounded(badge, 6)) using (var fill = new SolidBrush(Aurora.Night)) g.FillPath(fill, shape);
        TextRenderer.DrawText(g, label, Font, badge, Aurora.Light,
                              TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }
}
