using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

internal partial class Selector
{
    internal Preferences InkPreferences = new Preferences();
    Canvas inkCanvas;
    Review overlayInk;
    ContextMenuStrip inkMenu;
    SoftButton inkOptions, undoInk;
    bool HasInk { get { return overlayInk != null && overlayInk.Info.Marks.Count != 0; } }

    void BuildInkTools()
    {
        AddInkButton("box", "\uE739");
        AddInkButton("arrow", "\uE72A");
        AddInkButton("pen", "\uE70F");
        inkOptions = AddToolbarButton("inkOptions", "\uE790", "选择标注工具或调整选区",()=>{
            var owner=inkOptions.Visible ? inkOptions : toolbar.Controls["toolbarOptions"];
            inkMenu.Show(owner,new Point(0,owner.Height));
        });
        inkMenu = new ContextMenuStrip { ShowImageMargin=false, ShowCheckMargin=true, Font=Font,
            BackColor=Aurora.Panel, ForeColor=Aurora.Light, Renderer=new JadeMenuRenderer() };
        AddInkOption("调整选区", "");
        AddInkOption("选择标注", "select");
        var style = inkMenu.Items.Add("编辑选中样式", null, (s,e) => {
            var original = inkCanvas.Selected;
            var changed = Workbench.ChooseMarkStyle(this,original);
            if (changed == null) return;
            overlayInk.EditMarks(overlayInk.Info.Marks.IndexOf(original),1,changed);
            inkCanvas.SelectMark(changed);
            RefreshInkTools();
        });
        inkMenu.Items.Add(new ToolStripSeparator());
        AddInkOption("矩形", "box");
        AddInkOption("椭圆", "ellipse");
        AddInkOption("箭头", "arrow");
        AddInkOption("折线", "polyline");
        AddInkOption("画笔", "pen");
        AddInkOption("文字", "text");
        AddInkOption("序号", "number");
        AddInkOption("高亮", "highlight");
        AddInkOption("马赛克", "mosaic");
        AddInkOption("实色遮挡", "cover");
        inkMenu.Items.Add(new ToolStripSeparator());
        var redo = inkMenu.Items.Add("重做", null, (s,e) => InkKey(Keys.Control | Keys.Y));
        var clear = inkMenu.Items.Add("清空标注", null, (s,e) => InkKey(Keys.Control | Keys.Shift | Keys.Z));
        inkMenu.Opening += (s,e) => {
            foreach (ToolStripItem item in inkMenu.Items)
                if (item.Tag is string) ((ToolStripMenuItem)item).Checked = (string)item.Tag == CurrentInkTool;
            redo.Enabled = overlayInk != null && overlayInk.CanRedo;
            clear.Enabled = HasInk;
            style.Enabled = inkCanvas != null && inkCanvas.Selected != null;
        };
        inkOptions.ContextMenuStrip = inkMenu;
        undoInk = AddToolbarButton("undoInk", "\uE7A7", "撤销标注（Ctrl+Z）", () => InkKey(Keys.Control | Keys.Z));
        undoInk.Enabled = false;
    }
    string CurrentInkTool { get { return inkCanvas == null ? "" : inkCanvas.Tool; } }
    void AddInkButton(string tool, string glyph)
    {
        string id="ink-"+tool;
        AddToolbarButton(id, glyph, CaptureButton.Label(id) + "（再次点击可调整选区）",
                         () => SetInkTool(CurrentInkTool == tool ? "" : tool));
    }
    void AddInkOption(string label, string tool)
    {
        inkMenu.Items.Add(label, null, (s,e) => SetInkTool(tool)).Tag = tool;
    }
    void SetInkTool(string tool)
    {
        if (inkCanvas == null && tool.Length != 0)
        {
            // The selector owns the lifetime of the frozen desktop. The layer only borrows it.
            overlayInk = new Review { Before=frame };
            inkCanvas = new Canvas(true) { Model=overlayInk, Name="captureInkCanvas", AccessibleName="选区标注画布",
                Cursor=Cursors.Cross, TabStop=false, Visible=false };
            inkCanvas.PaintCaptureGuides += g=>PaintGuides(g,selected);
            inkCanvas.Added += mark => {
                InkPreferences.StyleMark(mark);
                overlayInk.EditMarks(overlayInk.Info.Marks.Count, 0, mark);
                RefreshInkTools();
            };
            inkCanvas.Moved += (old,next,duplicate) => {
                overlayInk.MoveMark(old,next,duplicate);
                RefreshInkTools();
            };
            Controls.Add(inkCanvas);
        }
        if (inkCanvas != null)
        {
            inkCanvas.ResetGesture();
            inkCanvas.Tool = tool;
            inkCanvas.Visible = tool.Length != 0;
            PositionInkCanvas();
            if (inkCanvas.Visible) { inkCanvas.BringToFront(); inkCanvas.Focus(); }
            else Focus();
        }
        toolbar.BringToFront();
        RefreshInkTools();
    }
    void PositionInkCanvas()
    {
        if (inkCanvas == null || !inkCanvas.Visible || selected.IsEmpty) return;
        inkCanvas.Bounds = selected;
        var previousRegion = inkCanvas.Region;
        using (var shape = Shape(selected))
        using (var local = new Matrix())
        {
            local.Translate(-selected.X, -selected.Y);
            shape.Transform(local);
            inkCanvas.Region = new Region(shape);
        }
        if (previousRegion != null) previousRegion.Dispose();
        inkCanvas.Invalidate();
    }
    void RefreshInkTools()
    {
        string tool = CurrentInkTool;
        bool direct = false;
        foreach (SoftButton button in toolbar.Controls)
            if (button.Name.StartsWith("ink-", StringComparison.Ordinal))
            {
                button.Selected = button.Name == "ink-" + tool;
                direct |= button.Selected;
                button.Invalidate();
            }
        inkOptions.Selected = !direct && tool.Length != 0;
        inkOptions.Invalidate();
        undoInk.Enabled = overlayInk != null && overlayInk.CanUndo;
        if (inkCanvas != null) inkCanvas.Invalidate();
        Invalidate();
    }
    bool InkKey(Keys key)
    {
        if (inkCanvas == null) return false;
        if (inkCanvas.Visible && inkCanvas.DraftKey(key)) return true;
        if (key == Keys.Escape && inkCanvas.Visible) { SetInkTool(""); return true; }
        if (key == (Keys.Control | Keys.Z)) overlayInk.UndoMark();
        else if (key == (Keys.Control | Keys.Y)) overlayInk.RedoMark();
        else if (key == (Keys.Control | Keys.Shift | Keys.Z))
        {
            if (HasInk) overlayInk.EditMarks(0, overlayInk.Info.Marks.Count);
        }
        else if ((key == Keys.Delete || key == Keys.Back) && inkCanvas.Selected != null)
            overlayInk.EditMarks(overlayInk.Info.Marks.IndexOf(inkCanvas.Selected), 1);
        else return false;
        inkCanvas.ResetGesture();
        RefreshInkTools();
        return true;
    }
    void ResetOverlayInk()
    {
        if (inkCanvas == null) return;
        inkCanvas.Dispose();
        inkCanvas = null;
        overlayInk.Before = null;
        overlayInk.Dispose();
        overlayInk = null;
        if (!Disposing && !IsDisposed) RefreshInkTools();
    }
    internal Review CaptureReview()
    {
        // Keep control points in image coordinates, including points clipped by a later resize.
        // Masked captures and direct outputs receive just the composited, clipped pixels.
        if ((ActionTaken != CaptureAction.Edit && ActionTaken != CaptureAction.Pin) || Masked || !HasInk)
            return new Review { Before=Cut() };
        var review = new Review { Before=Crop(false) };
        foreach (var originalMark in overlayInk.Info.Marks)
        {
            var mark = originalMark.Copy();
            mark.A.Offset(-selected.X, -selected.Y);
            mark.B.Offset(-selected.X, -selected.Y);
            if (mark.Stroke != null)
                for (int i=0; i<mark.Stroke.Length; i++) mark.Stroke[i].Offset(-selected.X,-selected.Y);
            review.EditMarks(review.Info.Marks.Count,0,mark);
        }
        return review;
    }
}
