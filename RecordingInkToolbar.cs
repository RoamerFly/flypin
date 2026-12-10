using System;
using System.Drawing;
using System.Windows.Forms;

internal sealed class RecordingInkToolbar : Panel
{
    internal static readonly Size WindowSize = new Size(446,192);
    readonly Form controller;
    readonly RecordingInkSurface surface;
    readonly SoftButton undo,redo,clear,color,width;
    static readonly string[] Modes={"","pen","arrow","box","ellipse","number"};
    static readonly string[] Names={"操作桌面","画笔","箭头","矩形","椭圆","序号"};
    static readonly int[] Widths={0,3,6,12};
    readonly SoftButton[] buttons=new SoftButton[Modes.Length];
    readonly Color[] colors;
    int colorIndex, widthIndex;
    string suspendedTool="";

    internal RecordingInkToolbar(Form controller,Rectangle area,Preferences prefs)
    {
        this.controller=controller;
        surface=new RecordingInkSurface(area,prefs ?? new Preferences());
        colors=new[]{surface.InkColor,Aurora.OverlayMint,Color.Gold,Color.White,Color.DeepSkyBlue};
        Name="recordingInkTools";
        Bounds=new Rectangle(3,66,423,75);
        BackColor=Color.Transparent;
        int x=0;
        for(int i=0;i<Modes.Length;i++)
        {
            int index=i,w=i==0 ? 94 : 61;
            buttons[i]=Add(Names[i],"ink-"+Modes[i],x,0,w,()=>Select(index));
            x+=w+3;
        }
        color=Add("换色","inkColor",0,37,82,()=>{
            colorIndex=(colorIndex+1)%colors.Length;
            color.Swatch=surface.InkColor=colors[colorIndex];
            color.Invalidate();
        });
        color.Swatch=surface.InkColor;
        width=Add("默认粗细","inkWidth",85,37,92,()=>{
            widthIndex=(widthIndex+1)%Widths.Length;
            surface.WidthOverride=Widths[widthIndex];
            width.Text=widthIndex==0 ? "默认粗细" : Widths[widthIndex]+" px";
        });
        undo=Add("撤销","inkUndo",181,37,70,surface.Undo);
        redo=Add("重做","inkRedo",254,37,70,surface.Redo);
        clear=Add("清空","inkClear",327,37,76,surface.Clear);
        surface.Changed+=RefreshButtons;
        controller.Controls.Add(this);
        controller.KeyPreview=true;
        controller.KeyDown+=OnKey;
        RefreshButtons();
    }
    SoftButton Add(string text,string name,int x,int y,int w,Action action)
    {
        var b=new SoftButton {Text=text,Name=name,AccessibleName=text,Bounds=new Rectangle(x,y,w,33)};
        b.Click+=(s,e)=>action();
        Controls.Add(b);
        return b;
    }
    void Select(int index)
    {
        string next=Modes[index];
        surface.SelectTool(next==surface.Tool ? "" : next,controller);
        RefreshButtons();
    }
    void OnKey(object sender,KeyEventArgs e)
    {
        if(!Enabled) return;
        if(e.KeyData==Keys.Escape && surface.Tool!="") Select(0);
        else if(e.KeyData==(Keys.Control|Keys.Z)) surface.Undo();
        else if(e.KeyData==(Keys.Control|Keys.Y)) surface.Redo();
        else return;
        e.SuppressKeyPress=true;
    }
    void RefreshButtons()
    {
        for(int i=0;i<buttons.Length;i++)
        {
            buttons[i].Selected=Modes[i]==surface.Tool;
            buttons[i].Invalidate();
        }
        undo.Enabled=surface.CanUndo;
        redo.Enabled=surface.CanRedo;
        clear.Enabled=surface.HasMarks;
    }
    internal void ResetMarks() { surface.Reset(); }
    internal void SetInputCues(bool enabled) { surface.SetInputCues(enabled, controller); }
    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        if(surface==null || surface.IsDisposed || !controller.Visible) return;
        if(!Enabled)
        {
            suspendedTool=surface.Tool;
            if(suspendedTool!="") surface.SelectTool("",controller);
        }
        else if(suspendedTool!="")
        {
            surface.SelectTool(suspendedTool,controller);
            suspendedTool="";
        }
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing && !IsDisposed)
        {
            controller.KeyDown-=OnKey;
            surface.Dispose();
        }
        base.Dispose(disposing);
    }
}
