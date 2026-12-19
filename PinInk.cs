using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

internal sealed partial class Pin
{
    readonly Review ink = new Review();
    internal Preferences InkPreferences = new Preferences();
    Canvas inkLayer;
    PinPalette inkBar;
    InkIcon undoInk, redoInk, styleInk, deleteInk;
    bool marksHidden;

    bool CanAnnotate { get { return live == null && animation == null && files == null && colorText == null && plainText == null && !through; } }
    bool EditingPin { get { return inkBar != null; } }

    internal void LoadMarks(IEnumerable<Mark> marks)
    {
        ink.Before = original; // Borrowed from the pin. Photo and geometry are stored separately.
        if (marks != null)
            foreach (var mark in marks) ink.Info.Marks.Add(mark.Copy());
        RefreshOrientation();
        Invalidate();
    }

    // Map the edges of original image pixels to the pin client area. RotateFlip rotates
    // clockwise before flipping horizontally; cropping is in the resulting coordinates.
    internal Matrix InkTransform()
    {
        int w = original.Width, h = original.Height;
        Matrix m;
        switch (rotation)
        {
        case 1: m = new Matrix(0,1,-1,0,h,0); break;
        case 2: m = new Matrix(-1,0,0,-1,w,h); break;
        case 3: m = new Matrix(0,-1,1,0,0,w); break;
        default: m = new Matrix(); break;
        }
        if (mirror)
        {
            m.Scale(-1,1,MatrixOrder.Append);
            m.Translate(Source.Width,0,MatrixOrder.Append);
        }
        var view = View;
        m.Translate(-view.X,-view.Y,MatrixOrder.Append);
        m.Scale((float)ClientSize.Width/view.Width,(float)ClientSize.Height/view.Height,MatrixOrder.Append);
        return m;
    }
    internal Point InkPoint(Point p)
    {
        var pixel = new[] { new PointF(Math.Max(0,Math.Min(ClientSize.Width-1,p.X))+.5f,
                                       Math.Max(0,Math.Min(ClientSize.Height-1,p.Y))+.5f) };
        using (var m = InkTransform()) { m.Invert(); m.TransformPoints(pixel); }
        return new Point(Math.Max(0,Math.Min(original.Width-1,(int)Math.Floor(pixel[0].X))),
                         Math.Max(0,Math.Min(original.Height-1,(int)Math.Floor(pixel[0].Y))));
    }
    internal void PaintInkBackground(Graphics g)
    {
        g.Clear(BackColor);
        Draw(g,ClientRectangle,1);
    }
    readonly Review inkDraft = new Review();
    internal void PaintInkDraft(Graphics g,Mark mark)
    {
        inkDraft.DrawMarkPreview(g,original,null,mark,null,true);
    }
    void InkChanged()
    {
        RefreshOrientation();
        UpdateInkButtons();
        if (inkLayer != null) inkLayer.Invalidate();
        Invalidate();
    }
    void ToggleMarkVisibility()
    {
        if (!CanAnnotate || ink.Info.Marks.Count == 0) return;
        EndPinEditor();
        marksHidden = !marksHidden;
        InkChanged();
    }
    void TogglePinEditor()
    {
        if (!CanAnnotate) return;
        if (EditingPin) { EndPinEditor(); return; }
        if (marksHidden) { marksHidden=false; RefreshOrientation(); }
        ink.Before = original;
        inkLayer = new Canvas(this) { Dock=DockStyle.Fill, Model=ink, Name="pinInkCanvas",
            Tool="box", Cursor=Cursors.Cross, AccessibleName="贴图标注画布" };
        inkLayer.Added += mark => {
            ApplyInkStyle(mark);
            ink.EditMarks(ink.Info.Marks.Count,0,mark);
            InkChanged();
        };
        inkLayer.Moved += (old,next,duplicate) => {
            ink.MoveMark(old,next,duplicate);
            InkChanged();
        };
        inkLayer.SelectionChanged += UpdateInkButtons;
        inkLayer.Erased += InkChanged;
        Controls.Add(inkLayer);
        inkLayer.BringToFront();
        inkBar = new PinPalette(this);
        BuildInkBar();
        using(var shape=Aurora.Rounded(inkBar.ClientRectangle,11)) inkBar.Region=new Region(shape);
        UpdateInkButtons();
        PositionInkBar();
        inkBar.Show(this);
        FocusInkLayer();
    }
    void FocusInkLayer()
    {
        if (inkLayer != null) { Activate(); inkLayer.Focus(); }
    }
    void UpdateInkButtons()
    {
        if (inkBar == null || deleteInk == null) return;
        undoInk.Enabled=ink.CanUndo;
        redoInk.Enabled=ink.CanRedo;
        styleInk.Enabled=inkLayer.Selected!=null && inkLayer.Selected.CanEditStyle;
        deleteInk.Enabled=inkLayer.Selected!=null;
        UpdateInkOptions();
    }
    void EditPinStyle()
    {
        var old = inkLayer.Selected;
        if (old == null) return;
        var next = Workbench.ChooseMarkStyle(this,old);
        if (next == null) return;
        ink.EditMarks(ink.Info.Marks.IndexOf(old),1,next);
        inkLayer.SelectMark(next);
        InkChanged();
    }
    void PositionInkBar()
    {
        if (inkBar==null) return;
        var work=Screen.FromControl(this).WorkingArea;
        if (inkBar.Detached) return;
        int y=Bottom+9;
        if (y+inkBar.Height>work.Bottom) y=Top-9-inkBar.Height;
        if (y<work.Top && (Right+9+inkBar.Width<=work.Right || Left-9-inkBar.Width>=work.Left))
        {
            int side=Right+9+inkBar.Width<=work.Right ? Right+9 : Left-9-inkBar.Width;
            inkBar.Location=new Point(side,Math.Max(work.Top,Math.Min(Top,work.Bottom-inkBar.Height)));
            return;
        }
        inkBar.Location=new Point(Math.Max(work.Left,Math.Min(Right-inkBar.Width,work.Right-inkBar.Width)),
                                  Math.Max(work.Top,Math.Min(y,work.Bottom-inkBar.Height)));
    }
    void EndPinEditor()
    {
        if (inkBar==null) return;
        var bar=inkBar;
        inkBar=null;
        inkOptions=null;
        optionSource=null;
        inkTools.Clear();
        bar.Dispose();
        inkLayer.Dispose();
        inkLayer=null;
        undoInk=redoInk=styleInk=deleteInk=null;
        Invalidate();
    }
    bool HandleInkKey(Keys key)
    {
        if (!CanAnnotate) return false;
        if (key==Keys.Space) { TogglePinEditor(); return true; }
        if (key==Keys.H) { ToggleMarkVisibility(); return true; }
        if (!EditingPin) return false;
        if (inkLayer.DraftKey(key)) return true;
        if (key==Keys.Escape) { EndPinEditor(); return true; }
        var selected=inkLayer.Selected;
        if (key==(Keys.Control|Keys.Z)) ink.UndoMark();
        else if (key==(Keys.Control|Keys.Y)) ink.RedoMark();
        else if (key==(Keys.Control|Keys.Shift|Keys.Z))
        {
            if (ink.Info.Marks.Count!=0) ink.EditMarks(0,ink.Info.Marks.Count);
        }
        else if ((key==Keys.Delete || key==Keys.Back) && selected!=null)
            ink.EditMarks(ink.Info.Marks.IndexOf(selected),1);
        else return false;
        inkLayer.ResetGesture();
        InkChanged();
        return true;
    }
    sealed class PinPalette : AuroraWindow
    {
        readonly Pin pin;
        internal bool Detached;
        internal readonly ToolTip Hints = new ToolTip { InitialDelay=300, ReshowDelay=80, ShowAlways=true };
        protected override void Dispose(bool disposing)
        {
            if (disposing) Hints.Dispose();
            base.Dispose(disposing);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g=e.Graphics;
            g.SmoothingMode=SmoothingMode.AntiAlias;
            using(var border=new Pen(Aurora.Edge))
            using(var round=Aurora.Rounded(new RectangleF(.5f,.5f,Width-1,Height-1),11))
            {
                g.DrawPath(border,round);
                if(Height>48) g.DrawLine(border,12,47,Width-12,47);
            }
        }
        protected override bool ShowWithoutActivation { get { return true; } }
        internal PinPalette(Pin pin)
        {
            this.pin=pin;
            BackColor=Aurora.Field;
            Name="pinInkPalette";
            Text="贴图标注";
            FormBorderStyle=FormBorderStyle.None;
            AutoScaleMode=AutoScaleMode.None;
            StartPosition=FormStartPosition.Manual;
            ShowInTaskbar=false;
        }
        protected override bool ProcessCmdKey(ref Message msg, Keys key)
        {
            if (ActiveControl is NumericUpDown && (key==Keys.Back || key==Keys.Delete || key==Keys.Up || key==Keys.Down))
                return base.ProcessCmdKey(ref msg,key);
            if (key==(Keys.Control|Keys.S) || key==(Keys.Control|Keys.C))
                return pin.ProcessCmdKey(ref msg,key);
            return pin.HandleInkKey(key) || base.ProcessCmdKey(ref msg,key);
        }
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason==CloseReason.UserClosing && pin.EditingPin)
            {
                e.Cancel=true;
                pin.BeginInvoke((Action)pin.EndPinEditor);
            }
            base.OnFormClosing(e);
        }
    }
}
