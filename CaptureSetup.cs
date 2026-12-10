using System;
using System.Drawing;
using System.Windows.Forms;

public sealed class CaptureSetup
{
    public int Placement;
    public int X,Y,Width=640,Height=480;
    public bool LockRatio;
    public decimal? DelaySeconds;

    internal Rectangle Region(Point pointer)
    {
        if(Placement==0) return Rectangle.Empty;
        var monitor=Screen.FromPoint(pointer).Bounds;
        if(Width<2 || Height<2 || (Placement==1 && (Width>monitor.Width || Height>monitor.Height)))
            throw new InvalidOperationException("所填尺寸超出可截图范围。请缩小尺寸或指定屏幕坐标。");
        var at=Placement==2 ? new Point(X,Y) : new Point(
            Math.Max(monitor.Left,Math.Min(pointer.X-Width/2,monitor.Right-Width)),
            Math.Max(monitor.Top,Math.Min(pointer.Y-Height/2,monitor.Bottom-Height)));
        var region=new Rectangle(at,new Size(Width,Height));
        if(!Desktop.VisibleArea(region)) throw new InvalidOperationException("所填区域包含屏幕外的位置。请核对坐标和尺寸。");
        return region;
    }
}

internal sealed class CaptureSetupWindow : AuroraWindow
{
    static readonly Size[] sizes={new Size(500,500),new Size(640,480),new Size(1280,720),new Size(1920,1080)};
    readonly JadeSelect placement;
    readonly NumericUpDown x,y,width,height,delay;
    readonly JadeCheck ratio;
    internal bool CopyImmediately {get;private set;}

    internal CaptureSetupWindow(Preferences prefs)
    {
        var last=prefs.CaptureSetup ?? new CaptureSetup();
        Text=Banner="自定义截图";
        ClientSize=new Size(512,276);
        FormBorderStyle=FormBorderStyle.FixedDialog;
        StartPosition=FormStartPosition.CenterScreen;
        MaximizeBox=MinimizeBox=false;

        var layout=new TableLayoutPanel {Dock=DockStyle.Fill,Padding=new Padding(16,8,16,8),ColumnCount=3,RowCount=6};
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,142));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
        for(int i=0;i<5;i++) layout.RowStyles.Add(new RowStyle(SizeType.Absolute,41));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        Controls.Add(layout);

        placement=new JadeSelect("自由框选","鼠标附近的指定尺寸","指定坐标与尺寸") {
            Name="capturePlacement",AccessibleName="初始选区",Dock=DockStyle.Fill,SelectedIndex=Math.Max(0,Math.Min(2,last.Placement))
        };
        AddLabel(layout,"初始选区",0);
        layout.Controls.Add(placement,1,0);layout.SetColumnSpan(placement,2);
        AddLabel(layout,"左上角 X / Y",1);
        x=Number(layout,1,1,"captureX","屏幕 X 坐标",last.X,-32768,32768);
        y=Number(layout,2,1,"captureY","屏幕 Y 坐标",last.Y,-32768,32768);
        AddLabel(layout,"宽 / 高（像素）",2);
        width=Number(layout,1,2,"captureWidth","宽度",last.Width,2,32768);
        height=Number(layout,2,2,"captureHeight","高度",last.Height,2,32768);
        ratio=new JadeCheck {Name="captureRatio",Text="锁定宽高比",Checked=last.LockRatio,Dock=DockStyle.Fill};
        layout.Controls.Add(ratio,0,3);
        var presets=new JadeSelect("尺寸预设…","500 × 500","640 × 480","1280 × 720","1920 × 1080") {
            AccessibleName="尺寸预设",Dock=DockStyle.Fill
        };
        layout.Controls.Add(presets,1,3);
        var swap=new SoftButton {Name="swapDimensions",Text="交换宽高",Dock=DockStyle.Fill};
        layout.Controls.Add(swap,2,3);
        presets.SelectedIndexChanged+=(s,e)=>{
            if(presets.SelectedIndex==0) return;
            var size=sizes[presets.SelectedIndex-1];
            width.Value=size.Width;height.Value=size.Height;
            if(placement.SelectedIndex==0) placement.SelectedIndex=1;
            presets.SelectedIndex=0;
        };
        swap.Click+=(s,e)=>{var old=width.Value;width.Value=height.Value;height.Value=old;};
        var direct=new SoftButton {Name="copyCustomCapture",Text="直接复制",Width=100,Height=37};
        Action fields=()=>{
            x.Parent.Parent.Enabled=y.Parent.Parent.Enabled=placement.SelectedIndex==2;
            width.Parent.Parent.Enabled=height.Parent.Parent.Enabled=ratio.Enabled=swap.Enabled=placement.SelectedIndex!=0;
            direct.Enabled=placement.SelectedIndex!=0;
        };
        placement.SelectedIndexChanged+=(s,e)=>fields();
        fields();

        AddLabel(layout,"延时（秒）",4);
        delay=Number(layout,1,4,"captureDelay","延时秒数",last.DelaySeconds ?? prefs.Delay,0,60,1);
        var footer=new FlowLayoutPanel {Dock=DockStyle.Fill,FlowDirection=FlowDirection.RightToLeft};
        var start=new SoftButton {Name="beginCustomCapture",Text="开始截图",Primary=true,Width=116,Height=37};
        var cancel=new SoftButton {Text="取消",DialogResult=DialogResult.Cancel,Width=88,Height=37};
        footer.Controls.AddRange(new Control[]{start,direct,cancel});
        layout.Controls.Add(footer,0,5);layout.SetColumnSpan(footer,3);
        AcceptButton=start;CancelButton=cancel;
        start.Click+=(s,e)=>Accept(false);
        direct.Click+=(s,e)=>Accept(true);
    }

    void Accept(bool copy)
    {
        try
        {
            Setup.Region(Cursor.Position);
            CopyImmediately=copy;
            DialogResult=DialogResult.OK;
        }
        catch(InvalidOperationException error) { JadeDialog.Show(this,error.Message,"自定义截图"); }
    }

    internal CaptureSetup Setup
    {
        get { return new CaptureSetup {Placement=placement.SelectedIndex,X=(int)x.Value,Y=(int)y.Value,
            Width=(int)width.Value,Height=(int)height.Value,LockRatio=ratio.Checked,DelaySeconds=delay.Value}; }
    }

    static void AddLabel(TableLayoutPanel layout,string title,int row)
    {
        layout.Controls.Add(new Label {Text=title,TextAlign=ContentAlignment.MiddleLeft,Dock=DockStyle.Fill},0,row);
    }

    static NumericUpDown Number(TableLayoutPanel layout,int column,int row,string name,string label,decimal value,
                                int minimum,int maximum,int decimals=0)
    {
        var field=new NumericUpDown {Name=name,Minimum=minimum,Maximum=maximum,DecimalPlaces=decimals,
            Increment=decimals==0 ? 1m : .1m,Value=Math.Max(minimum,Math.Min(value,maximum)) };
        layout.Controls.Add(new JadeStepper(field,label) {Dock=DockStyle.Fill},column,row);
        return field;
    }
}
