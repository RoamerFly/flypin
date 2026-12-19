using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

internal sealed partial class Pin
{
    readonly Dictionary<string,Mark> inkStyles = new Dictionary<string,Mark>();
    readonly List<InkIcon> inkTools = new List<InkIcon>();
    Panel inkOptions;
    Mark optionSource;
    bool changingOption;

    Mark InkStyle(string kind)
    {
        Mark value;
        if (!inkStyles.TryGetValue(kind,out value))
        {
            value=new Mark { Kind=kind };
            InkPreferences.StyleMark(value);
            if (kind=="number") value.NumberSize=16;
            if (kind=="cover") value.ColorArgb=Color.Black.ToArgb();
            if (kind=="highlight") value.ColorArgb=Color.FromArgb(85,255,127).ToArgb();
            inkStyles.Add(kind,value);
        }
        return value;
    }

    internal void ApplyInkStyle(Mark mark)
    {
        var style=InkStyle(mark.Kind);
        mark.ColorArgb=style.ColorArgb;
        mark.CustomFill=style.CustomFill;
        mark.Width=style.Width;
        mark.TextSize=style.TextSize;
        mark.BlockSize=style.BlockSize;
        mark.ArrowStyle=style.ArrowStyle;
        mark.OpacityPercent=style.OpacityPercent;
        mark.Magnification=style.Magnification;
        mark.NumberStyle=style.NumberStyle;
        mark.NumberShape=style.NumberShape;
        mark.NumberSize=style.NumberSize;
        if (mark.Kind=="number") mark.NumberOrientation=rotation+(mirror ? 4 : 0);
    }

    InkIcon AddInkIcon(ref int x,string kind,string text,Action click,int width=36)
    {
        var button=new InkIcon { Kind=kind, Name="ink_"+kind, Text=text, AccessibleName=text,
            Bounds=new Rectangle(x,6,width,35) };
        inkBar.Hints.SetToolTip(button,text);
        inkBar.Controls.Add(button);
        if(click!=null) button.Click+=(s,e)=>Guard(()=>{ click(); FocusInkLayer(); });
        x+=width+1;
        return button;
    }

    void ChooseInk(InkIcon button,string kind,string text)
    {
        button.Kind=kind;
        button.Text=button.AccessibleName=text;
        inkBar.Hints.SetToolTip(button,text);
        inkLayer.Tool=kind;
        inkLayer.Cursor=kind=="select" ? Cursors.Hand : Cursors.Cross;
        foreach(var tool in inkTools) { tool.Active=tool==button; tool.Invalidate(); }
        inkLayer.ResetGesture();
        FocusInkLayer();
    }

    void InkGroup(ref int x,params string[] entries)
    {
        var button=AddInkIcon(ref x,entries[0],entries[1],null);
        inkTools.Add(button);
        button.Active=entries[0]==inkLayer.Tool;
        button.Click+=(s,e)=>ChooseInk(button,button.Kind,button.Text);
        if(entries.Length==2) return;
        var popup=new CapturePrivateMenu { ShowImageMargin=false,ShowCheckMargin=true,Renderer=new JadeMenuRenderer(),
            BackColor=Aurora.Panel,ForeColor=Aurora.Light,Font=AuroraWindow.UiFont };
        button.ContextMenuStrip=popup;
        button.Disposed+=(s,e)=>popup.Dispose();
        for(int i=0;i<entries.Length;i+=2)
        {
            string kind=entries[i], label=entries[i+1];
            var option=ActionItem(popup.Items,label,"",()=>ChooseInk(button,kind,label));
            option.Tag=kind;
        }
        popup.Opening+=(s,e)=>{
            foreach(ToolStripMenuItem item in popup.Items) item.Checked=(string)item.Tag==button.Kind;
        };
        var caret=AddInkIcon(ref x,"down",entries[1]+"选项",null,18);
        caret.Click+=(s,e)=>popup.Show(button,new Point(0,button.Height+4));
    }

    void BuildInkBar()
    {
        int x=5;
        var grip=AddInkIcon(ref x,"grip","拖动工具栏",null,21);
        grip.Cursor=Cursors.SizeAll;
        Point offset=Point.Empty;
        grip.MouseDown+=(s,e)=>{ offset=grip.PointToScreen(e.Location); offset.Offset(-inkBar.Left,-inkBar.Top); };
        grip.MouseMove+=(s,e)=>{
            if(!grip.Capture || e.Button!=MouseButtons.Left) return;
            var pt=grip.PointToScreen(e.Location);
            var work=Screen.FromPoint(pt).WorkingArea;
            inkBar.Detached=true;
            inkBar.Location=new Point(Math.Max(work.Left,Math.Min(work.Right-inkBar.Width,pt.X-offset.X)),
                Math.Max(work.Top,Math.Min(work.Bottom-inkBar.Height,pt.Y-offset.Y)));
        };
        InkGroup(ref x,"select","选择标注");
        InkGroup(ref x,"box","矩形","ellipse","椭圆","spotlight","聚光灯","magnify","局部放大");
        InkGroup(ref x,"pen","画笔","highlight","高亮");
        InkGroup(ref x,"arrow","箭头","polyline","折线","curve","曲线");
        InkGroup(ref x,"text","文字","watermark","水印");
        InkGroup(ref x,"number","序号");
        InkGroup(ref x,"mosaic","马赛克","cover","实色遮挡");
        InkGroup(ref x,"eraser","橡皮擦");
        x+=6;
        undoInk=AddInkIcon(ref x,"undo","撤销",()=>HandleInkKey(Keys.Control|Keys.Z));
        redoInk=AddInkIcon(ref x,"redo","重做",()=>HandleInkKey(Keys.Control|Keys.Y));
        styleInk=AddInkIcon(ref x,"style","样式",EditPinStyle);
        deleteInk=AddInkIcon(ref x,"delete","删除",()=>HandleInkKey(Keys.Delete));
        AddInkIcon(ref x,"done","完成",EndPinEditor).Active=true;
        inkBar.ClientSize=new Size(x+5,100);
        inkOptions=new Panel { Bounds=new Rectangle(6,51,x-7,42),BackColor=Aurora.Field };
        inkBar.Controls.Add(inkOptions);
    }

    void ChangeInkOption(Action<Mark> change)
    {
        if (inkLayer.Selected==null) change(optionSource);
        else
        {
            var next=inkLayer.Selected.Copy();
            change(next);
            ink.EditMarks(ink.Info.Marks.IndexOf(inkLayer.Selected),1,next);
            optionSource=next;
            changingOption=true;
            try { inkLayer.SelectMark(next); InkChanged(); }
            finally { changingOption=false; }
        }
        UpdateInkOptions();
        inkOptions.Invalidate(true);
    }

    void AddChoice(ref int x,string name,int width,string[] labels,int value,Action<Mark,int> update)
    {
        var choice=new JadeSelect(labels) { Name=name,AccessibleName=name,Bounds=new Rectangle(x,3,width,34),
            SelectedIndex=Math.Max(0,Math.Min(labels.Length-1,value)) };
        choice.SelectedIndexChanged+=(s,e)=>{ ChangeInkOption(m=>update(m,choice.SelectedIndex)); FocusInkLayer(); };
        inkOptions.Controls.Add(choice);
        x+=width+7;
    }

    void AddSize(ref int x,string name,int value,int min,int max,Action<Mark,int> update)
    {
        int width=TextRenderer.MeasureText(name,inkBar.Font).Width+3;
        var label=new Label { Text=name,Bounds=new Rectangle(x,0,width,40),TextAlign=ContentAlignment.MiddleLeft };
        var size=new NumericUpDown { Name=name,AccessibleName=name, Minimum=min,Maximum=max,
            Value=Math.Max(min,Math.Min(max,value)),TextAlign=HorizontalAlignment.Center,
            BorderStyle=BorderStyle.None,ForeColor=Aurora.Light,BackColor=Aurora.Panel,Width=57,Left=x+width };
        var stepper=new JadeStepper(size,name) { Bounds=new Rectangle(x+width,4,99,32) };
        size.ValueChanged+=(s,e)=>ChangeInkOption(m=>update(m,(int)size.Value));
        inkOptions.Controls.Add(label);
        inkOptions.Controls.Add(stepper);
        x=stepper.Right+7;
    }

    void ChangeInkColor(Color color)
    {
        ChangeInkOption(m=>{
            m.ColorArgb=color.ToArgb();
            m.CustomFill=m.Kind=="cover" || m.Kind=="highlight";
        });
        FocusInkLayer();
    }

    void AddColors(ref int x)
    {
        foreach(int rgb in new[]{-1,0xd84a2f,0xe8b937,0x4ba36a,0x4688ed,0x222426,0xffffff})
        {
            bool custom=rgb==-1;
            var color=Color.FromArgb(unchecked((int)0xff000000)|rgb);
            string name=custom ? "自定义颜色" : "#"+rgb.ToString("X6");
            var swatch=new InkIcon { Name=name,AccessibleName=name,Bounds=new Rectangle(x,3,32,34),
                Kind=custom ? "custom" : "color", Sample=color, Current=()=>optionSource.ColorArgb };
            swatch.Click+=(s,e)=>{
                if(!custom) { ChangeInkColor(color); return; }
                using(var picker=new ColorDialog { Color=Color.FromArgb(optionSource.ColorArgb),FullOpen=true })
                    if(picker.ShowDialog(inkBar)==DialogResult.OK) ChangeInkColor(picker.Color);
            };
            inkBar.Hints.SetToolTip(swatch,name);
            inkOptions.Controls.Add(swatch);
            x+=34;
        }
    }

    void UpdateInkOptions()
    {
        if (inkOptions==null || changingOption) return;
        var mark=inkLayer.Selected ?? InkStyle(inkLayer.Tool);
        foreach(var icon in inkTools)
            if(icon.Kind=="number")
            {
                icon.Badge=mark.Kind=="number" ? mark.Copy() : null;
                if(icon.Badge!=null && inkLayer.Selected==null)
                    icon.Badge.Text=(1+ink.Info.Marks.FindAll(m=>m.Kind=="number").Count).ToString();
                icon.Invalidate();
            }
        if(optionSource==mark) return;
        optionSource=mark;
        inkOptions.SuspendLayout();
        while(inkOptions.Controls.Count>0) inkOptions.Controls[0].Dispose();
        string kind=mark.Kind;
        int x=0;
        if(kind=="number")
        {
            AddChoice(ref x,"编号",104,new[]{"1.2.3","A.B.C","a.b.c"},mark.NumberStyle,(m,i)=>m.NumberStyle=i);
            AddChoice(ref x,"外形",95,new[]{"实心圆","描边圆","方形"},mark.NumberShape,(m,i)=>m.NumberShape=i);
            AddSize(ref x,"大小",mark.NumberSize,8,96,(m,i)=>m.NumberSize=i);
        }
        else if(kind=="text" || kind=="watermark")
        {
            AddSize(ref x,"字号",(int)Math.Round(mark.TextSize),8,128,(m,i)=>m.TextSize=i);
            if(kind=="watermark") AddSize(ref x,"不透明度 %",mark.OpacityPercent,5,100,(m,i)=>m.OpacityPercent=i);
        }
        else if(kind=="mosaic") AddSize(ref x,"块大小",mark.BlockSize,2,128,(m,i)=>m.BlockSize=i);
        else if(kind=="magnify") AddSize(ref x,"放大倍数",mark.Magnification,2,5,(m,i)=>m.Magnification=i);
        else if(kind=="select" || kind=="spotlight" || kind=="eraser")
        {
            string hint=kind=="select" ? "点击标注修改样式，拖动移动，按住 Alt 拖动复制" :
                kind=="spotlight" ? "拖出高亮区域，其他区域自动变暗" : "单击或拖动擦除标注，Ctrl+Z 撤销";
            inkOptions.Controls.Add(new Label { Text=hint,ForeColor=Aurora.Muted,Bounds=new Rectangle(0,0,inkOptions.Width,40),
                TextAlign=ContentAlignment.MiddleCenter });
        }
        else if(kind!="cover" && kind!="highlight")
        {
            if(kind=="arrow") AddChoice(ref x,"箭头样式",131,new[]{"实心箭头","空心箭头","双向箭头"},mark.ArrowStyle,(m,i)=>m.ArrowStyle=i);
            AddSize(ref x,"线宽",mark.Width>0 ? mark.Width : kind=="arrow"?8:5,1,128,(m,i)=>m.Width=i);
        }
        if(kind!="mosaic" && kind!="spotlight" && kind!="select" && kind!="eraser") AddColors(ref x);
        if(x>0)
        {
            int shift=(inkOptions.Width-x)/2;
            foreach(Control c in inkOptions.Controls) c.Left+=shift;
        }
        inkOptions.ResumeLayout();
    }

    sealed class InkIcon : Button
    {
        internal string Kind;
        internal bool Active;
        internal Color Sample;
        internal Mark Badge;
        internal Func<int> Current;
        bool hover;
        internal InkIcon()
        {
            FlatStyle=FlatStyle.Flat;
            FlatAppearance.BorderSize=0;
            Cursor=Cursors.Hand;
            TabStop=false;
            DoubleBuffered=true;
        }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover=true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover=false; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g=e.Graphics;
            g.Clear(Aurora.Field);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            if(Current!=null)
            {
                bool custom=Kind=="custom";
                var color=custom ? Color.FromArgb(Current()) : Sample;
                using(var path=Aurora.Rounded(new RectangleF(4,5,24,24),7))
                using(var fill=new SolidBrush(color))
                using(var edge=new Pen(Color.FromArgb(85,Aurora.Muted)))
                {
                    g.FillPath(fill,path);
                    g.DrawPath(edge,path);
                }
                if(hover || (!custom && color.ToArgb()==Current()))
                    using(var path=Aurora.Rounded(new RectangleF(1,2,30,30),9))
                    using(var pen=new Pen(Aurora.Mint,2)) g.DrawPath(pen,path);
                if(custom)
                    using(var pen=new Pen(color.GetBrightness()>.55 ? Color.Black : Color.White,1.8f))
                    { g.DrawLine(pen,11,17,21,17); g.DrawLine(pen,16,12,16,22); }
                return;
            }
            if(Active || (Enabled && hover))
                using(var path=Aurora.Rounded(new RectangleF(0,0,Width-1,Height-1),8))
                using(var fill=new SolidBrush(Kind=="done" ? Aurora.Mint : Active ? Aurora.ChatQuestion : Aurora.Panel))
                    g.FillPath(fill,path);
            Color tint=!Enabled ? Aurora.Mix(Aurora.Field,Aurora.Muted,.42f) :
                Kind=="done" ? Aurora.AccentText : Active ? Aurora.Mint : Aurora.Light;
            g.TranslateTransform(Width/2-10,Height/2-10);
            using(var p=new Pen(tint,1.85f) { LineJoin=LineJoin.Round, StartCap=LineCap.Round, EndCap=LineCap.Round })
            using(var b=new SolidBrush(tint))
            {
                Action<int[]> line=coords=>{
                    var points=new Point[coords.Length/2];
                    for(int i=0;i<points.Length;i++) points[i]=new Point(coords[2*i],coords[2*i+1]);
                    g.DrawLines(p,points);
                };
                switch(Kind)
                {
                    case "grip":
                        b.Color=Aurora.Edge;
                        for(int x=7;x<=13;x+=6) for(int y=4;y<=16;y+=6) g.FillEllipse(b,x-1.6f,y-1.6f,3.2f,3.2f);
                        break;
                    case "down": p.Color=Aurora.Muted; line(new[]{6,9,10,13,14,9});break;
                    case "select": line(new[]{3,2,17,9,11,11,8,17,3,2});g.DrawLine(p,11,11,17,17);break;
                    case "box": g.DrawRectangle(p,2,2,16,16);break;
                    case "ellipse": g.DrawEllipse(p,1,3,18,14);break;
                    case "spotlight": g.DrawEllipse(p,2,2,16,16);g.FillEllipse(b,6,6,8,8);break;
                    case "magnify": g.DrawEllipse(p,1,1,13,13);g.DrawLine(p,13,13,18,18);
                        g.DrawLine(p,5,7,10,7);g.DrawLine(p,7,5,7,10);break;
                    case "pen": line(new[]{2,18,3,13,14,2,18,6,7,17,2,18});g.DrawLine(p,11,5,15,9);break;
                    case "highlight": line(new[]{3,14,4,10,13,1,18,6,9,15,5,15,3,14});g.DrawLine(p,1,18,17,18);break;
                    case "arrow": line(new[]{3,17,17,3,17,13});g.DrawLine(p,7,3,17,3);break;
                    case "polyline": line(new[]{2,17,7,5,13,14,18,3});break;
                    case "curve": g.DrawBezier(p,2,16,5,-16,15,36,18,4);break;
                    case "text": case "watermark": line(new[]{3,6,3,3,17,3,17,6});g.DrawLine(p,10,3,10,17);
                        if(Kind=="watermark") { p.DashStyle=DashStyle.Dot;g.DrawLine(p,3,18,17,18); }break;
                    case "number":
                        if(Badge==null) { g.DrawEllipse(p,1,1,18,18);line(new[]{8,8,11,6,11,14}); }
                        else
                        {
                            Badge.A=new Point(10,10);
                            Badge.NumberSize=Badge.NumberLabel().Length>2 ? 8 : 11;
                            Badge.NumberOrientation=0;
                            Badge.PaintNumber(g);
                        }
                        break;
                    case "mosaic": for(int i=0;i<9;i+=2) g.FillRectangle(b,1+i%3*6,1+i/3*6,6,6);break;
                    case "cover": g.FillRectangle(b,1,4,18,12);break;
                    case "eraser": line(new[]{1,12,12,1,19,8,9,18,7,18,1,12});g.DrawLine(p,6,7,13,14);g.DrawLine(p,9,18,18,18);break;
                    case "undo": case "redo":
                        if(Kind=="redo") { g.TranslateTransform(20,0); g.ScaleTransform(-1,1); }
                        line(new[]{7,2,2,7,7,12});g.DrawLine(p,2,7,12,7);g.DrawArc(p,7,7,10,10,-90,180);g.DrawLine(p,12,17,6,17);break;
                    case "style": for(int i=0;i<3;i++) { int y=4+6*i;g.DrawLine(p,2,y,18,y);g.FillEllipse(b,i==1?11:4,y-2.5f,5,5); }break;
                    case "delete": line(new[]{4,6,5,18,15,18,16,6});g.DrawLine(p,2,5,18,5);g.DrawLine(p,8,2,12,2);
                        g.DrawLine(p,8,9,8,14);g.DrawLine(p,12,9,12,14);break;
                    case "done": line(new[]{3,11,8,16,18,4});break;
                }
            }
        }
    }
}
