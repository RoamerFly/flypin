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
        AddInkButton("eraser", "\uE75C");
        inkOptions = AddToolbarButton("inkOptions", "\uE790", "标注工具",()=>{
            var owner=inkOptions.Visible ? inkOptions : toolbar.Controls["toolbarOptions"];
            inkMenu.Show(owner,new Point(0,owner.Height));
        });
        inkMenu = new CapturePrivateMenu { ShowImageMargin=false, ShowCheckMargin=true, Font=Font,
            BackColor=Aurora.Panel, ForeColor=Aurora.Light, Renderer=new JadeMenuRenderer() };
        AddInkOption("调整选区", "");
        AddInkOption("选择标注", "select");
        var style = inkMenu.Items.Add("编辑选中样式", null, (s,e) => {
            var original = ActiveCanvas.Selected;
            var changed = Workbench.ChooseMarkStyle(this,original);
            if (changed == null) return;
            ActiveReview.EditMarks(ActiveReview.Info.Marks.IndexOf(original),1,changed);
            ActiveCanvas.SelectMark(changed);
            RefreshInkTools();
        });
        inkMenu.Items.Add(new ToolStripSeparator());
        AddInkOption("矩形", "box");
        AddInkOption("椭圆", "ellipse");
        AddInkOption("箭头", "arrow");
        AddInkOption("折线", "polyline");
        AddInkOption("曲线", "curve");
        AddInkOption("画笔", "pen");
        AddInkOption("文字", "text");
        AddInkOption("序号", "number");
        AddInkOption("高亮", "highlight");
        AddInkOption("马赛克", "mosaic");
        AddInkOption("实色遮挡", "cover");
        AddInkOption("聚光灯", "spotlight");
        AddInkOption("水印", "watermark");
        AddInkOption("局部放大", "magnify");
        AddInkOption("橡皮擦", "eraser");
        inkMenu.Items.Add(new ToolStripSeparator());
        var redo = inkMenu.Items.Add("重做", null, (s,e) => InkKey(Keys.Control | Keys.Y));
        var clear = inkMenu.Items.Add("清空标注", null, (s,e) => InkKey(Keys.Control | Keys.Shift | Keys.Z));
        inkMenu.Opening += (s,e) => {
            foreach (ToolStripItem item in inkMenu.Items)
                if (item.Tag is string) ((ToolStripMenuItem)item).Checked = (string)item.Tag == CurrentInkTool;
            redo.Enabled = ActiveReview != null && ActiveReview.CanRedo;
            clear.Enabled = ActiveReview!=null && ActiveReview.Info.Marks.Count!=0;
            style.Enabled = ActiveCanvas != null && ActiveCanvas.Selected != null && ActiveCanvas.Selected.CanEditStyle;
        };
        inkOptions.ContextMenuStrip = inkMenu;
        undoInk = AddToolbarButton("undoInk", "\uE7A7", "撤销标注（Ctrl+Z）", () => InkKey(Keys.Control | Keys.Z));
        undoInk.Enabled = false;
    }
    Canvas ActiveCanvas {get {return Browsing ? historyCanvas : inkCanvas;}}
    Review ActiveReview {get {return Browsing ? historyPage : overlayInk;}}
    string CurrentInkTool {get {return ActiveCanvas==null ? "" : ActiveCanvas.Tool;}}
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
        if(Browsing)
        {
            historyCanvas.ResetGesture();
            historyCanvas.Tool=tool;
            if(!Passive) historyCanvas.Focus();
            RefreshInkTools();
            return;
        }
        if (inkCanvas == null && tool.Length != 0)
        {
            // The selector owns the lifetime of the frozen desktop. The layer only borrows it.
            overlayInk = new Review { Before=frame };
            inkCanvas = new Canvas(true) { Model=overlayInk, Name="captureInkCanvas", AccessibleName="选区标注画布",
                Cursor=Cursors.Cross, TabStop=false, Visible=false };
            if(Passive) inkCanvas.PassiveCapture();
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
            inkCanvas.Erased += RefreshInkTools;
            Controls.Add(inkCanvas);
        }
        if (inkCanvas != null)
        {
            inkCanvas.ResetGesture();
            inkCanvas.Tool = tool;
            inkCanvas.Visible = tool.Length != 0;
            PositionInkCanvas();
            if (inkCanvas.Visible) { inkCanvas.BringToFront(); if(!Passive) inkCanvas.Focus(); }
            else if(!Passive) Focus();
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
        undoInk.Enabled = ActiveReview != null && ActiveReview.CanUndo;
        if (ActiveCanvas != null) ActiveCanvas.Invalidate();
        Invalidate();
    }
    bool InkKey(Keys key)
    {
        var layer=ActiveCanvas;
        var document=ActiveReview;
        if (layer == null) return false;
        if (layer.Visible && layer.DraftKey(key)) return true;
        if (key == Keys.Escape && CurrentInkTool.Length!=0) { SetInkTool(""); return true; }
        if (key == (Keys.Control | Keys.Z)) document.UndoMark();
        else if (key == (Keys.Control | Keys.Y)) document.RedoMark();
        else if (key == (Keys.Control | Keys.Shift | Keys.Z))
        {
            if (document.Info.Marks.Count!=0) document.EditMarks(0, document.Info.Marks.Count);
        }
        else if ((key == Keys.Delete || key == Keys.Back) && layer.Selected != null)
            document.EditMarks(document.Info.Marks.IndexOf(layer.Selected), 1);
        else return false;
        layer.ResetGesture();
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
        if(Browsing) return TakeHistoryPage();
        // Keep control points in image coordinates, including points clipped by a later resize.
        // A shaped capture keeps its clipped, composited pixels. Rectangles keep editable marks in history.
        if (Masked || !HasInk)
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
