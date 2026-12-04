using System;
using System.Drawing;
using System.Windows.Forms;

internal partial class Selector
{
    internal bool TextButtons;
    internal event Action<bool> ToolbarModeChanged;
    readonly ToolTip toolbarTips = new ToolTip { ShowAlways=true,InitialDelay=320,ReshowDelay=100 };
    ContextMenuStrip toolbarMenu;
    ToolStripMenuItem icons, labels;
    SoftButton AddToolbarButton(string text,string name,string glyph,string description,Action action)
    {
        var button=new SoftButton { Text=text,AccessibleName=text,AccessibleDescription=description,Name=name,
            Tag=glyph,Height=36,TabStop=false };
        StyleToolbarButton(button);
        button.Click+=(s,e)=>action();
        toolbarTips.SetToolTip(button,description);
        toolbar.Controls.Add(button);
        return button;
    }
    void StyleToolbarButton(SoftButton button)
    {
        button.CenterGlyph=TextButtons ? null : (string)button.Tag;
        button.Width=TextButtons ? Math.Max(58,TextRenderer.MeasureText(button.Text,Font).Width+20) : 37;
        button.Invalidate();
    }
    void BuildToolbarMenu(Button owner)
    {
        toolbarMenu=new ContextMenuStrip { ShowImageMargin=false,ShowCheckMargin=true,Font=Font,
            BackColor=Aurora.Panel,ForeColor=Aurora.Light,Renderer=new JadeMenuRenderer(),AccessibleName="选区工具栏样式" };
        icons=(ToolStripMenuItem)toolbarMenu.Items.Add("图标模式",null,(s,e)=>ChangeToolbarMode(false));
        labels=(ToolStripMenuItem)toolbarMenu.Items.Add("文本按钮模式",null,(s,e)=>ChangeToolbarMode(true));
        toolbarMenu.Items.Add(new ToolStripSeparator());
        cursorItem=(ToolStripMenuItem)toolbarMenu.Items.Add("在截图中显示鼠标指针",null,(s,e)=>ShowCapturedCursor(!includeCursor));
        toolbarMenu.Opening+=(s,e)=>{ icons.Checked=!TextButtons;labels.Checked=TextButtons;cursorItem.Checked=includeCursor; };
        owner.ContextMenuStrip=toolbarMenu;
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
    static readonly string[] BeforeKeys={"WASD","微移鼠标","Tab","切换选区形状","F2","切换元素吸附","M","显示放大镜","C","复制 HEX 色值","F5","刷新画面","Esc","取消截图"};
    static readonly string[] AfterKeys={"方向键","微移选区","Ctrl+C","复制截图","L / G","长截图 / 录屏","Ctrl+T","置顶贴图","F5","刷新画面","空格","显隐工具栏","Esc","取消截图"};
    static readonly string[] ShapeKeys={"方向键","微移选区","Ctrl+C","复制截图","Ctrl+S","导出截图","Ctrl+T","置顶贴图","F5","刷新画面","空格","显隐工具栏","Esc","取消截图"};
    static readonly string[] InkKeys={"Ctrl+Z","撤销标注","Ctrl+Y","重做标注","Ctrl+C","复制标注图","Ctrl+S","导出标注图","Esc","结束当前操作"};
    void PaintKeyGuide(Graphics g)
    {
        if(previous!=null || dragging || grip!=Grip.None) return;
        bool staged=!selected.IsEmpty;
        var point=staged ? PointToScreen(Desktop.Center(selected)) : Cursor.Position;
        var monitor=Rectangle.Intersect(ClientRectangle,RectangleToClient(Screen.FromPoint(point).Bounds));
        var rows=staged ? (CurrentInkTool.Length != 0 ? InkKeys : Masked ? ShapeKeys : AfterKeys) : BeforeKeys;
        int rowHeight=Math.Max(24,Font.Height+6),w=Math.Max(174,TextRenderer.MeasureText("Ctrl+T　　长截图 / 录屏",Font).Width+26),h=rowHeight*(rows.Length/2)+12;
        if(monitor.Width<w+24 || monitor.Height<h+24) return;
        int l=monitor.Left+12,r=monitor.Right-12-w,t=monitor.Top+12,b=monitor.Bottom-12-h;
        foreach(var corner in new[]{new Point(l,b),new Point(r,b),new Point(l,t),new Point(r,t)})
        {
            var box=new Rectangle(corner,new Size(w,h));
            if(staged && (selected.IntersectsWith(box) || (toolbar!=null && toolbar.Visible && toolbar.Bounds.IntersectsWith(box)))) continue;
            if(!staged && box.Contains(PointToClient(point))) continue;
            using(var path=Aurora.Rounded(box,11))
            using(var bg=new SolidBrush(Color.FromArgb(225,Aurora.Night))) g.FillPath(bg,path);
            for(int i=0;i<rows.Length;i+=2)
            {
                int y=box.Top+6+i/2*rowHeight;
                var cap=new Rectangle(box.Left+8,y+2,62,rowHeight-4);
                using(var path=Aurora.Rounded(cap,5))
                using(var ink=new SolidBrush(Aurora.Field)) g.FillPath(ink,path);
                TextRenderer.DrawText(g,rows[i],Font,cap,Aurora.Mint,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
                TextRenderer.DrawText(g,rows[i+1],Font,new Rectangle(cap.Right+5,y,w-81,rowHeight),Aurora.Light,TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix);
            }
            break;
        }
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing)
        {
            toolbarTips.Dispose();
            if (inkMenu!=null) inkMenu.Dispose();
            ResetOverlayInk();
            DisposeCaptureFrames();
            if(toolbarMenu!=null) toolbarMenu.Dispose();
        }
        base.Dispose(disposing);
    }
}
