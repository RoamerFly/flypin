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
    readonly Timer toolbarTipTimer = new Timer { Interval=280 };
    readonly Timer captionExpiry = new Timer { Interval=1500 };
    readonly HoverCaption toolbarTip=new HoverCaption();
    Control toolbarTipTarget;
    void StyleToolbarTips()
    {
        Controls.Add(toolbarTip);
        captionExpiry.Tick+=(s,e)=>ClearToolbarTip();
        toolbarTipTimer.Tick += (s,e) => {
            toolbarTipTimer.Stop();
            var target=toolbarTipTarget;
            if(target==null || !target.Visible || !toolbar.Visible || liveView ||
                !target.ClientRectangle.Contains(target.PointToClient(Cursor.Position))) return;
            var button=RectangleToClient(target.RectangleToScreen(target.ClientRectangle));
            ShowCaptureCaption(target.AccessibleDescription,toolbar.Bounds,button);
        };
    }
    void ShowCaptureCaption(string caption, Rectangle avoid, Rectangle anchor)
    {
        var monitor=Screen.FromPoint(PointToScreen(Desktop.Center(anchor))).Bounds;
        var limit=Rectangle.Intersect(ClientRectangle,RectangleToClient(monitor));
        var size=TextRenderer.MeasureText(caption,Font,Size.Empty,TextFormatFlags.NoPadding);
        var bounds=ToolbarTipPosition(avoid,anchor,limit,new Size(size.Width+22,size.Height+12));
        if(bounds.IsEmpty) return;
        toolbarTip.Text=caption;
        toolbarTip.Bounds=bounds;
        toolbarTip.BringToFront();
        toolbarTip.Show();
        toolbarTip.Invalidate();
    }
    internal static Rectangle ToolbarTipPosition(Rectangle bar,Rectangle button,Rectangle limit,Size size)
    {
        const int gap=6;
        if(size.Width>limit.Width || size.Height>limit.Height) return Rectangle.Empty;
        int x=Math.Max(limit.Left,Math.Min(button.Left+(button.Width-size.Width)/2,limit.Right-size.Width));
        if(bar.Bottom+gap+size.Height<=limit.Bottom) return new Rectangle(x,bar.Bottom+gap,size.Width,size.Height);
        if(bar.Top-gap-size.Height>=limit.Top) return new Rectangle(x,bar.Top-gap-size.Height,size.Width,size.Height);
        return Rectangle.Empty;
    }
    void ClearToolbarTip()
    {
        toolbarTipTimer.Stop();
        captionExpiry.Stop();
        toolbarTipTarget=null;
        toolbarTip.Hide();
    }
    sealed class HoverCaption : Control
    {
        internal HoverCaption()
        {
            Visible=false;
            TabStop=false;
            BackColor=Aurora.Night;
            SetStyle(ControlStyles.Selectable,false);
        }
        protected override void WndProc(ref Message message)
        {
            if(message.Msg==0x84) message.Result=new IntPtr(-1); // HTTRANSPARENT passes the hit to the control below.
            else base.WndProc(ref message);
        }
        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if(Width<2 || Height<2) return;
            using(var shape=Aurora.Rounded(ClientRectangle,7))
            {
                var previous=Region;
                Region=new Region(shape);
                if(previous!=null) previous.Dispose();
            }
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            using(var path=Aurora.Rounded(new Rectangle(0,0,Width-1,Height-1),7))
            using(var edge=new Pen(Aurora.Edge)) e.Graphics.DrawPath(edge,path);
            TextRenderer.DrawText(e.Graphics,Text,Font,ClientRectangle,Aurora.Light,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
    }
    ContextMenuStrip toolbarMenu;
    ToolStripMenuItem icons, labels;
    SoftButton AddToolbarButton(string name,string glyph,string description,Action action)
    {
        string text=CaptureButton.Label(name);
        var button=new SoftButton { Text=text,AccessibleName=text,AccessibleDescription=description,Name=name,
            Tag=glyph,Height=34,TabStop=false,TextScanGlyph=name=="actionCopyText" };
        if (Passive) button.KeepMouseFocus();
        StyleToolbarButton(button);
        button.Click+=(s,e)=>action();
        toolbarActions[name]=action;
        button.MouseEnter+=(s,e)=>{ClearToolbarTip(); toolbarTipTarget=button; toolbarTipTimer.Start();};
        button.MouseLeave+=(s,e)=>ClearToolbarTip();
        button.MouseDown+=(s,e)=>ClearToolbarTip();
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
        toolbarMenu=new CapturePrivateMenu { ShowImageMargin=false,ShowCheckMargin=true,Font=Font,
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
        ClearToolbarTip();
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
    static readonly string[] AfterKeys={", / .","翻阅历史截图","方向键","微移选区","Shift+C","识字","Alt","显示辅助线","L / G","长截图 / 录屏","Ctrl+T","置顶贴图","F5","刷新画面","空格","显隐工具栏","Esc","取消截图"};
    static readonly string[] ShapeKeys={"方向键","微移选区","Ctrl+C","复制截图","Ctrl+S","导出截图","Ctrl+T","置顶贴图","F5","刷新画面","空格","显隐工具栏","Esc","取消截图"};
    static readonly string[] InkKeys={"Ctrl+Z","撤销标注","Ctrl+Y","重做标注","Ctrl+Shift+Z","清除所有标注","Ctrl+C","复制标注图","Ctrl+S","导出标注图","Esc","结束当前操作"};
    void PaintKeyGuide(Graphics g)
    {
        if(previous!=null || dragging || grip!=Grip.None) return;
        bool staged=!selected.IsEmpty;
        var point=staged ? PointToScreen(Desktop.Center(selected)) : Cursor.Position;
        var monitor=Rectangle.Intersect(ClientRectangle,RectangleToClient(Screen.FromPoint(point).Bounds));
        var baseRows=staged ? (CurrentInkTool.Length != 0 ? InkKeys : Masked ? ShapeKeys : AfterKeys) : BeforeKeys;
        var rows=new List<string>();
        if(!string.IsNullOrEmpty(CaptureKeyLabel)) rows.AddRange(new[]{CaptureKeyLabel,"截取当前层"});
        for(int i=0;i<baseRows.Length;i+=2)
        {
            if(NestedLayer && (baseRows[i]=="F5" || baseRows[i]=="L / G")) continue;
            rows.Add(baseRows[i]);
            rows.Add(NestedLayer && baseRows[i]=="Esc" && baseRows[i+1]=="取消截图" ? "返回上一层" : baseRows[i+1]);
        }
        int rowHeight=Math.Max(24,Font.Height+6),capWidth=62,labelWidth=0,visibleRows=0;
        for(int i=0;i<rows.Count;i+=2)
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
            for(int i=0;i<rows.Count;i+=2)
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
            toolbarTipTimer.Dispose();
            captionExpiry.Dispose();
            if (inkMenu!=null) inkMenu.Dispose();
            DisposeHistoryPage();
            ResetOverlayInk();
            DisposeCaptureFrames();
            if(toolbarMenu!=null) toolbarMenu.Dispose();
        }
        base.Dispose(disposing);
    }
}
