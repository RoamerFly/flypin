using System;
using System.Collections.Generic;
using System.Linq;
using System.Drawing;
using System.Windows.Forms;

internal partial class Selector
{
    internal bool TextButtons;
    internal event Action<bool> ToolbarModeChanged;
    internal string LayoutSetting;
    internal event Action<string> ToolbarLayoutChanged;
    readonly Dictionary<string,Action> toolbarActions=new Dictionary<string,Action>();
    readonly List<Control> primaryButtons=new List<Control>();
    readonly ToolTip toolbarTips = new ToolTip { ShowAlways=true, OwnerDraw=true, InitialDelay=280, ReshowDelay=80 };
    void StyleToolbarTips()
    {
        toolbarTips.Popup += (s,e) => {
            var text = toolbarTips.GetToolTip(e.AssociatedControl);
            var label = TextRenderer.MeasureText(text,Font,Size.Empty,TextFormatFlags.NoPadding);
            e.ToolTipSize = new Size(label.Width + 22,label.Height + 12);
        };
        toolbarTips.Draw += (s,e) => {
            e.Graphics.Clear(Aurora.Night);
            using (var edge = new Pen(Aurora.Edge))
                e.Graphics.DrawRectangle(edge,0,0,e.Bounds.Width-1,e.Bounds.Height-1);
            TextRenderer.DrawText(e.Graphics,e.ToolTipText,Font,e.Bounds,Aurora.Light,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        };
    }
    ContextMenuStrip toolbarMenu;
    ToolStripMenuItem icons, labels;
    SoftButton AddToolbarButton(string name,string glyph,string description,Action action)
    {
        string text=CaptureButton.Label(name);
        var button=new SoftButton { Text=text,AccessibleName=text,AccessibleDescription=description,Name=name,
            Tag=glyph,Height=34,TabStop=false,TextScanGlyph=name=="actionCopyText" };
        StyleToolbarButton(button);
        button.Click+=(s,e)=>action();
        toolbarActions[name]=action;
        toolbarTips.SetToolTip(button,description);
        toolbar.Controls.Add(button);
        return button;
    }
    void StyleToolbarButton(SoftButton button)
    {
        button.CenterGlyph=TextButtons ? null : (string)button.Tag;
        button.Width=TextButtons ? Math.Max(58,TextRenderer.MeasureText(button.Text,Font).Width+20) : 34;
        button.Invalidate();
    }
    void BuildToolbarMenu(Button owner)
    {
        if(toolbarMenu!=null) {owner.ContextMenuStrip=null;toolbarMenu.Dispose();}
        toolbarMenu=new ContextMenuStrip { ShowImageMargin=false,ShowCheckMargin=true,Font=Font,
            BackColor=Aurora.Panel,ForeColor=Aurora.Light,Renderer=new JadeMenuRenderer(),AccessibleName="更多截图操作" };
        primaryButtons.Clear();
        foreach(var item in CaptureButton.Read(LayoutSetting))
        {
            var button=(SoftButton)toolbar.Controls[item.Id];
            button.Visible=item.Place==ButtonPlace.Toolbar;
            if(item.Place==ButtonPlace.Toolbar) primaryButtons.Add(button);
            if(item.Place!=ButtonPlace.Menu) continue;
            var entry=(ToolStripMenuItem)toolbarMenu.Items.Add(button.Text,null,(s,e)=>{
                BeginInvoke((Action)(()=>{if(!IsDisposed && Visible && button.Enabled) toolbarActions[button.Name]();}));
            });
            entry.Name=button.Name; entry.Tag=button;
            entry.ToolTipText=button.AccessibleDescription;
        }
        primaryButtons.Add(owner);
        if(toolbarMenu.Items.Count>0) toolbarMenu.Items.Add(new ToolStripSeparator());
        icons=(ToolStripMenuItem)toolbarMenu.Items.Add("图标模式",null,(s,e)=>ChangeToolbarMode(false));
        labels=(ToolStripMenuItem)toolbarMenu.Items.Add("文本按钮模式",null,(s,e)=>ChangeToolbarMode(true));
        icons.Name="icons"; labels.Name="labels";
        toolbarMenu.Items.Add(new ToolStripSeparator());
        cursorItem=(ToolStripMenuItem)toolbarMenu.Items.Add("在截图中显示鼠标指针",null,(s,e)=>ShowCapturedCursor(!includeCursor));
        toolbarMenu.Items.Add("自定义工具栏…",null,(s,e)=>BeginInvoke((Action)EditToolbarLayout)).Name="customize";
        toolbarMenu.Opening+=(s,e)=>{
            icons.Checked=!TextButtons;labels.Checked=TextButtons;cursorItem.Checked=includeCursor;
            foreach(var entry in toolbarMenu.Items.OfType<ToolStripMenuItem>())
            {
                var source=entry.Tag as SoftButton;
                if(source!=null){entry.Enabled=source.Enabled;entry.Checked=source.Selected;}
            }
        };
        owner.ContextMenuStrip=toolbarMenu;
    }
    void EditToolbarLayout()
    {
        var saved=CaptureLayoutEditor.Choose(this,LayoutSetting);
        if(saved==null) return;
        try {if(ToolbarLayoutChanged!=null) ToolbarLayoutChanged(saved);}
        catch(Exception ex) {JadeDialog.Show(this,ex.Message,"保存工具栏设置"); return;}
        LayoutSetting=saved;
        BuildToolbarMenu((Button)toolbar.Controls["toolbarOptions"]);
        SetPageActions();
        PlaceToolbar(); Invalidate();
    }
    void ShowToolbarMenu()
    {
        var more=toolbar.Controls["toolbarOptions"];
        toolbarMenu.Show(more,new Point(0,more.Height));
    }
    void ChangeToolbarMode(bool text)
    {
        if(TextButtons==text) return;
        try { if(ToolbarModeChanged!=null) ToolbarModeChanged(text); }
        catch(Exception ex) { JadeDialog.Show(this,"工具栏样式未能保存。\n"+ex.Message,"截图设置");return; }
        TextButtons=text;
        foreach(SoftButton button in toolbar.Controls) StyleToolbarButton(button);
        PlaceToolbar();
        Invalidate();
    }
    static readonly string[] BeforeKeys={"WASD","微移鼠标","Tab","切换选区形状","F2","切换元素吸附",", / .","翻阅历史截图","R / ⇧R","切换历史选区","Alt","显示辅助线","M","切换放大镜","C","复制 HEX 色值","F5","刷新画面","Esc","取消截图"};
    static readonly string[] AfterKeys={", / .","翻阅历史截图","方向键","微移选区","Shift+C","识字并复制","Alt","显示辅助线","L / G","长截图 / 录屏","Ctrl+T","置顶贴图","F5","刷新画面","空格","显隐工具栏","Esc","取消截图"};
    static readonly string[] ShapeKeys={"方向键","微移选区","Ctrl+C","复制截图","Ctrl+S","导出截图","Ctrl+T","置顶贴图","F5","刷新画面","空格","显隐工具栏","Esc","取消截图"};
    static readonly string[] InkKeys={"Ctrl+Z","撤销标注","Ctrl+Y","重做标注","Ctrl+Shift+Z","清除所有标注","Ctrl+C","复制标注图","Ctrl+S","导出标注图","Esc","结束当前操作"};
    void PaintKeyGuide(Graphics g)
    {
        if(previous!=null || dragging || grip!=Grip.None) return;
        bool staged=!selected.IsEmpty;
        var point=staged ? PointToScreen(Desktop.Center(selected)) : Cursor.Position;
        var monitor=Rectangle.Intersect(ClientRectangle,RectangleToClient(Screen.FromPoint(point).Bounds));
        var rows=staged ? (CurrentInkTool.Length != 0 ? InkKeys : Masked ? ShapeKeys : AfterKeys) : BeforeKeys;
        int rowHeight=Math.Max(24,Font.Height+6),capWidth=62,labelWidth=0,visibleRows=0;
        for(int i=0;i<rows.Length;i+=2)
        {
            if(rows[i]=="Alt" && InkPreferences.GuideMode!=0) continue;
            visibleRows++;
            capWidth=Math.Max(capWidth,TextRenderer.MeasureText(rows[i],Font).Width+8);
            labelWidth=Math.Max(labelWidth,TextRenderer.MeasureText(rows[i+1],Font).Width);
        }
        int w=capWidth+labelWidth+24,h=rowHeight*visibleRows+12;
        if(monitor.Width<w+24 || monitor.Height<h+24) return;
        int l=monitor.Left+12,r=monitor.Right-12-w,t=monitor.Top+12,b=monitor.Bottom-12-h;
        foreach(var corner in new[]{new Point(l,b),new Point(r,b),new Point(l,t),new Point(r,t)})
        {
            var box=new Rectangle(corner,new Size(w,h));
            if(staged && (selected.IntersectsWith(box) || (toolbar!=null && toolbar.Visible && toolbar.Bounds.IntersectsWith(box)))) continue;
            if(!staged && box.Contains(PointToClient(point))) continue;
            using(var path=Aurora.Rounded(box,11))
            using(var bg=new SolidBrush(Color.FromArgb(225,Aurora.Night))) g.FillPath(bg,path);
            int y=box.Top+6;
            for(int i=0;i<rows.Length;i+=2)
            {
                if(rows[i]=="Alt" && InkPreferences.GuideMode!=0) continue;
                var cap=new Rectangle(box.Left+8,y+2,capWidth,rowHeight-4);
                using(var path=Aurora.Rounded(cap,5))
                using(var ink=new SolidBrush(Aurora.Field)) g.FillPath(ink,path);
                TextRenderer.DrawText(g,rows[i],Font,cap,Aurora.Mint,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
                TextRenderer.DrawText(g,rows[i+1],Font,new Rectangle(cap.Right+5,y,labelWidth+2,rowHeight),Aurora.Light,TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix);
                y+=rowHeight;
            }
            break;
        }
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing)
        {
            if(guideTimer!=null) guideTimer.Dispose();
            toolbarTips.Dispose();
            if (inkMenu!=null) inkMenu.Dispose();
            DisposeHistoryPage();
            ResetOverlayInk();
            DisposeCaptureFrames();
            if(toolbarMenu!=null) toolbarMenu.Dispose();
        }
        base.Dispose(disposing);
    }
}
