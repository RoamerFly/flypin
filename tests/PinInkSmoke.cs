using System;
using System.Collections;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal static partial class PinSmoke
{
    static IList PinMarks(Form pin)
    {
        return (IList)Field(Field(Field(pin,"ink"),"Info"),"Marks");
    }
    [DllImport("user32")] static extern bool GetKeyboardState(byte[] keys);
    [DllImport("user32")] static extern bool SetKeyboardState(byte[] keys);
    static void DuplicateAlongAxis(Control layer,Point from,Point to)
    {
        var initial=new byte[256];
        Check(GetKeyboardState(initial),"read test thread modifiers");
        var held=(byte[])initial.Clone();
        held[(int)Keys.Menu]=held[(int)Keys.LMenu]=128;
        held[(int)Keys.ShiftKey]=held[(int)Keys.LShiftKey]=128;
        try
        {
            Check(SetKeyboardState(held),"set test thread modifiers");
            Drag(layer,0x201,1,from,to);
        }
        finally { Check(SetKeyboardState(initial),"restore test thread modifiers"); }
    }
    static Form Palette(Form pin)
    {
        return pin.OwnedForms.Single(w=>w.Name=="pinInkPalette" && w.Visible);
    }
    static Control PinTool(Form pin, string tool)
    {
        var buttons=Palette(pin).Controls.OfType<Button>().ToArray();
        var direct=buttons.FirstOrDefault(b=>b.Text==tool);
        if(direct!=null) direct.PerformClick();
        else
        {
            var button=buttons.First(b=>b.ContextMenuStrip!=null && Find(b.ContextMenuStrip.Items,tool)!=null);
            buttons.Single(b=>b.Left==button.Right+1).PerformClick();
            Check(button.ContextMenuStrip.Visible,"group popup "+tool);
            Find(button.ContextMenuStrip.Items,tool).PerformClick();
            button.ContextMenuStrip.Close();
        }
        return pin.Controls.Find("pinInkCanvas",true).Single();
    }
    static Bitmap PinInkSource()
    {
        var bmp=new Bitmap(220,140);
        using(var g=Graphics.FromImage(bmp))
        using(var title=new Font("Microsoft YaHei UI",13,FontStyle.Bold))
        using(var body=new Font("Microsoft YaHei UI",9))
        {
            g.Clear(Color.FromArgb(15,44,48));
            g.DrawString("捕捉色彩",title,Brushes.White,12,6);
            var colors=new[]{Color.FromArgb(87,194,151),Color.FromArgb(68,137,155),Color.FromArgb(212,168,111)};
            for(int i=0;i<colors.Length;i++)
            {
                using(var brush=new SolidBrush(colors[i])) g.FillRectangle(brush,15+i*65,42,55,46);
                g.DrawString(new[]{"翡翠","深海","琥珀"}[i],body,Brushes.White,21+i*65,96);
            }
        }
        return bmp;
    }
    static void NumberOptions(Form pin)
    {
        var bar=Palette(pin);
        foreach(var tool in new[]{"选择标注","矩形","椭圆","局部放大","画笔","高亮","箭头","折线","曲线","文字",
                                   "水印","马赛克","实色遮挡","聚光灯","橡皮擦","序号"})
        {
            PinTool(pin,tool);
            var panel=bar.Controls.OfType<Panel>().Single();
            Check(panel.Controls.Cast<Control>().All(c=>panel.ClientRectangle.Contains(c.Bounds)), "clipped options: "+tool);
        }
        var layer=PinTool(pin,"序号");
        var code=bar.Controls.Find("编号",true).Single();
        var shape=bar.Controls.Find("外形",true).Single();
        code.GetType().GetProperty("SelectedIndex").SetValue(code,1,null);
        shape.GetType().GetProperty("SelectedIndex").SetValue(shape,2,null);
        ((NumericUpDown)bar.Controls.Find("大小",true).Single()).Value=20;
        ((Button)bar.Controls.Find("#4688ED",true).Single()).PerformClick();
        Drag(layer,0x201,1,new Point(45,62),new Point(45,62));
        Drag(layer,0x201,1,new Point(143,62),new Point(143,62));
        var marks=PinMarks(pin);
        Check(marks.Count==2 && (string)Call(marks[0],"NumberLabel")=="A" && (string)Call(marks[1],"NumberLabel")=="B" &&
              (int)Field(marks[1],"NumberShape")==2 && (int)Field(marks[1],"NumberSize")==20 &&
              (int)Field(marks[1],"ColorArgb")==Color.FromArgb(70,136,237).ToArgb(),"pin numbering options");
        using(var b=new Bitmap(bar.Width,bar.Height))
        {
            bar.DrawToBitmap(b,bar.ClientRectangle);
            b.Save(Path.Combine(output,"number-toolbar.png"));
        }
        using(var snap=Shot(pin)) snap.Save(Path.Combine(output,"numbers.png"));
        PinTool(pin,"选择标注");
        Drag(layer,0x201,1,new Point(45,62),new Point(45,62));
        ((Button)bar.Controls.Find("#D84A2F",true).Single()).PerformClick();
        Check((int)Field(marks[0],"ColorArgb")!=(int)Field(marks[1],"ColorArgb"),"edit only selected label");
        Key(pin,Keys.Control|Keys.Z);
        Check((int)Field(marks[0],"ColorArgb")== (int)Field(marks[1],"ColorArgb"),"undo label recolor");
        Key(pin,Keys.Control|Keys.Z);
        Key(pin,Keys.Control|Keys.Z);
        Check(marks.Count==0,"undo pin labels");
    }
    static void WritePinInk()
    {
        using(var source=PinInkSource())
        {
            var pin=(Form)Call(app,"PinImage",new Bitmap(source));
            var work=Screen.FromControl(pin).WorkingArea;
            pin.Location=new Point(work.Left+110,work.Top+90);
            Key(pin,Keys.Space);
            var numberLayer=PinTool(pin,"序号");
            for(int i=0;i<3;i++)
            {
                var location=new Point(42+i*65,65);
                Drag(numberLayer,0x201,1,location,location);
            }
            var numberBar=Palette(pin);
            using(var sample=new Bitmap(numberBar.Width+20,pin.Height+numberBar.Height+32))
            using(var g=Graphics.FromImage(sample))
            using(var view=Shot(pin))
            {
                g.Clear(Color.FromArgb(230,238,236));
                g.DrawImageUnscaled(view,sample.Width-10-view.Width,10);
                numberBar.DrawToBitmap(sample,new Rectangle(10,pin.Height+20,numberBar.Width,numberBar.Height));
                sample.Save(Path.Combine(output,"number-example.png"));
            }
            Key(pin,Keys.Control|Keys.Shift|Keys.Z);
            Check(PinMarks(pin).Count==0,"clear all numbers");
            Key(pin,Keys.Space);
            Key(pin,Keys.D1);
            Key(pin,Keys.D3); // A clockwise quarter turn then a horizontal mirror transposes the image.
            Drag(pin,0x204,2,new Point(20,32),new Point(108,163));
            var mouse=pin.PointToScreen(new Point(20,20));
            SendMessage(pin.Handle,0x20A,(IntPtr)(1200<<16),(IntPtr)((mouse.Y<<16)|(mouse.X&65535)));
            Check(pin.ClientSize==new Size(176,262),"wheel zoom of rotated cropped pin: "+pin.ClientSize);
            Key(pin,Keys.Space);
            Check(!pin.Bounds.IntersectsWith(Palette(pin).Bounds),"palette covers pin");
            NumberOptions(pin);
            var layer=PinTool(pin,"实色遮挡");
            SendMessage(layer.Handle,0x20A,(IntPtr)(120<<16),(IntPtr)((mouse.Y<<16)|(mouse.X&65535)));
            Check(pin.ClientSize.Width==185,"wheel inside annotation canvas");
            SendMessage(layer.Handle,0x20A,(IntPtr)unchecked(-120<<16),(IntPtr)((mouse.Y<<16)|(mouse.X&65535)));
            Check(pin.ClientSize==new Size(176,262),"restore editor zoom");
            Drag(layer,0x201,1,new Point(27,51),new Point(83,115));
            var mark=PinMarks(pin)[0];
            Check((Point)Field(mark,"A")==new Point(57,33) && (Point)Field(mark,"B")==new Point(89,61),
                  "transposed, cropped and scaled pen coordinates");
            using(var snap=Shot(pin)) Check(snap.GetPixel(40,66).ToArgb()==Color.Black.ToArgb(),"cover on transformed view");
            Key(pin,Keys.Control | Keys.Z);
            Check(PinMarks(pin).Count==0,"pin undo");
            Key(pin,Keys.Control | Keys.Y);
            Check(PinMarks(pin).Count==1,"pin redo");
            Key(pin,Keys.Space);
            Key(pin,Keys.D0);
            Menu(pin,"原始大小");
            using(var expected=new Bitmap(source))
            {
                using(var g=Graphics.FromImage(expected))
                {
                    g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    g.FillRectangle(Brushes.Black,57,33,32,28);
                }
                using(var snap=Shot(pin)) Match(expected,snap,"full image with source-space mark");
                SaveWithPicker(pin,"当前图像另存为…","pin-annotated.png");
                SaveWithPicker(pin,"原图另存为…","pin-original.png");
                using(var file=new Bitmap(Path.Combine(output,"pin-annotated.png"))) Match(expected,file,"marked native save");
                using(var file=new Bitmap(Path.Combine(output,"pin-original.png"))) Match(source,file,"unmarked native save");
            }
            Menu(pin,"标注");
            var actor=PinTool(pin,"箭头");
            Drag(actor,0x201,1,new Point(143,116),new Point(95,77));
            var bar=Palette(pin);
            using(var scene=new Bitmap(Math.Max(pin.Width,bar.Width)+16,pin.Height+bar.Height+22))
            using(var g=Graphics.FromImage(scene))
            {
                g.Clear(Color.FromArgb(12,29,33));
                pin.DrawToBitmap(scene,new Rectangle(8,8,pin.Width,pin.Height));
                bar.DrawToBitmap(scene,new Rectangle(8,14+pin.Height,bar.Width,bar.Height));
                scene.Save(Path.Combine(output,"pin-editor.png"),ImageFormat.Png);
            }
            var selectLayer=PinTool(pin,"选择标注");
            Drag(selectLayer,0x201,1,new Point(119,96),new Point(119,96));
            var style=bar.Controls.OfType<Button>().Single(b=>b.Text=="样式");
            Check(style.Enabled,"select arrow for style");
            using(var edit=new Timer {Interval=60})
            {
                edit.Tick+=(s,e)=>{
                    var dialog=Application.OpenForms.Cast<Form>().FirstOrDefault(f=>f.Text=="编辑标注");
                    if(dialog==null) return;
                    edit.Stop();
                    Children(dialog).OfType<NumericUpDown>().Single().Value=12;
                    ((Button)dialog.AcceptButton).PerformClick();
                };
                edit.Start();
                style.PerformClick();
            }
            Check((int)Field(PinMarks(pin)[1],"Width")==12,"edit pin arrow style");
            var undo=bar.Controls.OfType<Button>().Single(b=>b.Text=="撤销");
            using (var unlit=Shot(pin))
            {
                var spotlight=PinTool(pin,"聚光灯");
                Drag(spotlight,0x201,1,new Point(9,10),new Point(47,38));
                Check((string)Field(PinMarks(pin)[2],"Kind")=="spotlight","missing pin spotlight geometry");
                using (var lit=Shot(pin))
                {
                    Check(lit.GetPixel(20,20).ToArgb()==unlit.GetPixel(20,20).ToArgb(),"pin bright area altered");
                    Check(lit.GetPixel(170,25).GetBrightness()<unlit.GetPixel(170,25).GetBrightness(),"pin dim area unchanged");
                }
                undo.PerformClick();
                using (var restoredPixels=Shot(pin)) Match(unlit,restoredPixels,"undo pin spotlight pixels");
            }
            var eraser=PinTool(pin,"橡皮擦");
            Drag(eraser,0x201,1,new Point(119,96),new Point(119,96));
            Check(PinMarks(pin).Count==1 && (string)Field(PinMarks(pin)[0],"Kind")=="cover","erase pinned arrow");
            undo.PerformClick();
            Check(PinMarks(pin).Count==2 && (int)Field(PinMarks(pin)[1],"Width")==12,"undo pinned erasure");
            undo.PerformClick();
            undo.PerformClick();
            bar.Controls.OfType<Button>().Single(b=>b.Text=="完成").PerformClick();
            Check(!pin.OwnedForms.Any(w=>w.Name=="pinInkPalette"),"finish editing");
            Key(pin,Keys.H);
            using(var snap=Shot(pin)) Match(source,snap,"hide annotation");
            pin.Close();
            Tray("恢复上次关闭的贴图");
            var restored=Pins().Last();
            Check(PinMarks(restored).Count==1,"reopen closed pin retained geometry");
            using(var snap=Shot(restored)) Match(source,snap,"reopened hidden layer");
        }
    }
    static void ReadPinInk()
    {
        var pin=Pins().Single(w=>((Bitmap)Field(w,"original")).Size==new Size(220,140) && PinMarks(w).Count==1);
        using(var source=PinInkSource())
        {
            using(var hidden=Shot(pin)) Match(source,hidden,"hidden state after relocation");
            Key(pin,Keys.H);
            using(var file=new Bitmap(Path.Combine(output,"pin-annotated.png")))
            using(var snap=Shot(pin)) Match(file,snap,"restored annotation after relocation");
            Key(pin,Keys.Space);
            var layer=PinTool(pin,"选择标注");
            pin.Hide();
            Check(!pin.OwnedForms.Any(w=>w.Visible),"orphaned annotation palette");
            pin.Show();
            Check(Palette(pin).Visible && layer.Visible,"restore editing after temporarily hiding pin");
            DuplicateAlongAxis(layer,new Point(69,43),new Point(95,51));
            Check(PinMarks(pin).Count==2 && (Point)Field(PinMarks(pin)[1],"A")==new Point(83,33) &&
                  (Point)Field(PinMarks(pin)[0],"A")==new Point(57,33),"Alt+Shift drag copy");
            Key(pin,Keys.Control|Keys.Z);
            Drag(layer,0x201,1,new Point(69,43),new Point(77,50));
            Check((Point)Field(PinMarks(pin)[0],"A")==new Point(65,40),"move restored mark");
            Key(pin,Keys.Delete);
            using(var snap=Shot(pin)) Match(source,snap,"delete restored mark");
            Key(pin,Keys.Control|Keys.Z);
            Check(PinMarks(pin).Count==1,"undo restored edit");
        }
        File.WriteAllText(Path.Combine(output,"pin-ink.txt"),
            "PASS: all 16 tools, number formatting, selected label recolor and undo; Space and context menu; tool picker and mouse input; rotated, mirrored, cropped, 200% view to original " +
            "pixel coordinates; native marked/original PNGs; hidden layer, undo/redo, closed-pin recovery, relocated " +
            "second process, editable restored object, constrained Alt+Shift drag-copy, move/delete and undo.");
    }
}
