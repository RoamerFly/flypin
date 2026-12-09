using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

internal enum ButtonPlace { Toolbar, Menu, Hidden }

internal sealed class CaptureButton
{
    public readonly string Id, Title;
    public ButtonPlace Place;
    CaptureButton(string id,string title,ButtonPlace place=ButtonPlace.Toolbar) { Id=id; Title=title; Place=place; }
    public override string ToString() { return Title; }

    // Keep the installed capture actions in their familiar relative order.
    static readonly CaptureButton[] defaults={
        new CaptureButton("ink-box","矩形"), new CaptureButton("ink-arrow","箭头"), new CaptureButton("ink-pen","画笔"),
        new CaptureButton("ink-eraser","橡皮擦"),
        new CaptureButton("inkOptions","标注工具"), new CaptureButton("undoInk","撤销"), new CaptureButton("actionEdit","送到工作台"),
        new CaptureButton("actionLong","长截图"), new CaptureButton("actionRecord","录屏"), new CaptureButton("actionPin","贴图"),
        new CaptureButton("actionSave","保存"), new CaptureButton("actionTranslate","翻译"), new CaptureButton("actionCopyText","识字并复制"),
        new CaptureButton("actionCopy","复制"), new CaptureButton("actionAsk","问答"), new CaptureButton("refreshFrame","刷新"),
        new CaptureButton("cancel","取消"), new CaptureButton("actionQuickSave","快速保存",ButtonPlace.Menu),
        new CaptureButton("actionPrint","打印",ButtonPlace.Hidden)
    };
    public static string Label(string id) { return id=="toolbarOptions" ? "更多" : defaults.First(item=>item.Id==id).Title; }
    public static List<CaptureButton> Read(string saved)
    {
        var remaining=defaults.ToDictionary(item=>item.Id,item=>new CaptureButton(item.Id,item.Title,item.Place));
        var items=new List<CaptureButton>();
        foreach(string token in (saved ?? "").Split(','))
        {
            var parts=token.Split(':');
            CaptureButton item;
            if(!remaining.TryGetValue(parts[0],out item)) continue;
            item.Place=ButtonPlace.Toolbar;
            if(parts.Length==2 && parts[1]=="menu") item.Place=ButtonPlace.Menu;
            if(parts.Length==2 && parts[1]=="hide") item.Place=ButtonPlace.Hidden;
            items.Add(item); remaining.Remove(item.Id);
        }
        foreach(var item in defaults) if(remaining.ContainsKey(item.Id)) items.Add(remaining[item.Id]);
        return items;
    }
    public static string Save(IEnumerable<CaptureButton> items)
    {
        if(items.Select(i=>i.Id).SequenceEqual(defaults.Select(i=>i.Id)) && items.Select(i=>i.Place).SequenceEqual(defaults.Select(i=>i.Place))) return "";
        return string.Join(",",items.Select(item=>item.Id+(item.Place==ButtonPlace.Menu ? ":menu" : item.Place==ButtonPlace.Hidden ? ":hide" : "")));
    }
}

internal sealed class CaptureLayoutEditor : AuroraWindow
{
    static readonly string[] places={"工具栏","更多菜单","隐藏"};
    // The native ListBox tracks the mouse inside its own message loop. Own the left
    // drag so rows can move while the button is still down; keyboard navigation stays native.
    sealed class ActionList : ListBox
    {
        protected override void WndProc(ref Message m)
        {
            if(m.Msg!=0x201 && !(Capture && (m.Msg==0x202 || m.Msg==0x200))) {base.WndProc(ref m);return;}
            int xy=(int)m.LParam.ToInt64();
            var point=new Point((short)xy,(short)(xy>>16));
            var args=new MouseEventArgs(MouseButtons.Left,1,point.X,point.Y,0);
            if(m.Msg==0x201)
            {
                int i=IndexFromPoint(point);
                if(i>=0) {Focus(); SelectedIndex=i; Capture=true; OnMouseDown(args);}
                return;
            }
            if(m.Msg==0x200 && Capture && ((int)m.WParam&1)!=0) {OnMouseMove(args); return;}
            if(m.Msg==0x202 && Capture) {OnMouseUp(args); Capture=false; return;}
            base.WndProc(ref m);
        }
    }
    readonly ListBox list=new ActionList {Name="actions",AccessibleName="截图操作顺序",BorderStyle=BorderStyle.None,
        BackColor=Aurora.Panel,ForeColor=Aurora.Light,DrawMode=DrawMode.OwnerDrawFixed,ItemHeight=33,IntegralHeight=false};
    readonly JadeSelect placement=new JadeSelect(places) {Name="placement",AccessibleName="显示位置"};
    readonly SoftButton up,down;
    readonly Label title;
    int dragFrom=-1;
    Point press;
    public static string Choose(Form owner,string saved)
    {
        using(var dialog=new CaptureLayoutEditor(saved))
            return dialog.ShowDialog(owner)==DialogResult.OK ? CaptureButton.Save(dialog.list.Items.Cast<CaptureButton>()) : null;
    }
    CaptureLayoutEditor(string saved)
    {
        Text=Banner="自定义截图工具栏";
        StartPosition=FormStartPosition.CenterParent;
        FormBorderStyle=FormBorderStyle.FixedDialog;
        MaximizeBox=MinimizeBox=false;
        ClientSize=new Size(540,414);
        Controls.Add(new Label {Text="拖动操作调整顺序",Bounds=new Rectangle(16,10,290,24),ForeColor=Aurora.Muted});
        list.Bounds=new Rectangle(16,40,305,303);
        DarkScrollbars(list);
        Controls.Add(list);
        title=new Label {Bounds=new Rectangle(342,46,184,29),Font=new Font(Font,FontStyle.Bold)};
        Controls.Add(title);
        Controls.Add(new Label {Text="显示位置",Bounds=new Rectangle(342,88,180,22),ForeColor=Aurora.Muted});
        placement.Bounds=new Rectangle(342,114,182,36);
        Controls.Add(placement);
        up=Button("上移","up",342,170,86);
        down=Button("下移","down",438,170,86);
        var reset=Button("恢复默认","defaults",16,362,104);
        var cancel=Button("取消","cancel",336,362,86);
        var ok=Button("确定","apply",434,362,90);
        ok.Primary=true; ok.DialogResult=DialogResult.OK; AcceptButton=ok;
        cancel.DialogResult=DialogResult.Cancel; CancelButton=cancel;
        up.Click+=(s,e)=>MoveItem(list.SelectedIndex,list.SelectedIndex-1);
        down.Click+=(s,e)=>MoveItem(list.SelectedIndex,list.SelectedIndex+1);
        reset.Click+=(s,e)=>LoadItems(null);
        list.DrawItem+=DrawItem;
        list.SelectedIndexChanged+=(s,e)=>UpdateSelection();
        placement.SelectedIndexChanged+=(s,e)=>{
            var item=list.SelectedItem as CaptureButton;
            if(item!=null) { item.Place=(ButtonPlace)placement.SelectedIndex; list.Invalidate(); }
        };
        list.MouseDown+=(s,e)=>{ if(e.Button==MouseButtons.Left) {dragFrom=list.IndexFromPoint(e.Location);press=e.Location;} };
        list.MouseMove+=(s,e)=>{
            if(dragFrom<0 || e.Button!=MouseButtons.Left || Math.Abs(e.Y-press.Y)<SystemInformation.DragSize.Height/2) return;
            int top=list.TopIndex;
            if(e.Y<0) list.TopIndex=Math.Max(0,top-1);
            if(e.Y>=list.Height) list.TopIndex=Math.Min(list.Items.Count-1,top+1);
            int target=list.IndexFromPoint(10,Math.Max(0,Math.Min(list.Height-1,e.Y)));
            if(target<0 && e.Y>=list.GetItemRectangle(list.Items.Count-1).Top) target=list.Items.Count-1;
            if(target>=0 && target!=dragFrom) { MoveItem(dragFrom,target); dragFrom=target; press=e.Location; }
        };
        list.MouseUp+=(s,e)=>dragFrom=-1;
        list.MouseCaptureChanged+=(s,e)=>{if(!list.Capture) dragFrom=-1;};
        LoadItems(saved);
    }
    SoftButton Button(string text,string id,int x,int y,int width)
    {
        var button=new SoftButton {Text=text,Name=id,Bounds=new Rectangle(x,y,width,36)};
        Controls.Add(button); return button;
    }
    void LoadItems(string saved)
    {
        list.BeginUpdate();
        list.Items.Clear();
        list.Items.AddRange(CaptureButton.Read(saved).ToArray());
        list.SelectedIndex=0;
        list.EndUpdate();
    }
    void UpdateSelection()
    {
        var item=list.SelectedItem as CaptureButton;
        if(item==null) return;
        title.Text=item.Title; placement.SelectedIndex=(int)item.Place;
        up.Enabled=list.SelectedIndex>0;
        down.Enabled=list.SelectedIndex<list.Items.Count-1;
    }
    void MoveItem(int from,int to)
    {
        if(from<0 || to<0 || to>=list.Items.Count || from==to) return;
        var item=list.Items[from];
        list.BeginUpdate();
        list.Items.RemoveAt(from); list.Items.Insert(to,item); list.SelectedIndex=to;
        list.EndUpdate();
    }
    void DrawItem(object sender,DrawItemEventArgs e)
    {
        if(e.Index<0) return;
        var item=(CaptureButton)list.Items[e.Index];
        bool active=(e.State&DrawItemState.Selected)!=0;
        var rect=e.Bounds;
        using(var brush=new SolidBrush(active ? Aurora.Edge : list.BackColor)) e.Graphics.FillRectangle(brush,rect);
        TextRenderer.DrawText(e.Graphics,"⠿",Font,new Point(rect.Left+5,rect.Top+6),Aurora.Muted);
        TextRenderer.DrawText(e.Graphics,item.Title,Font,new Rectangle(rect.Left+27,rect.Top,rect.Width-115,rect.Height),Aurora.Light,TextFormatFlags.VerticalCenter);
        TextRenderer.DrawText(e.Graphics,places[(int)item.Place],Font,new Rectangle(rect.Right-83,rect.Top,74,rect.Height),
            active ? Aurora.Mint : Aurora.Muted,TextFormatFlags.Right|TextFormatFlags.VerticalCenter);
    }
}
