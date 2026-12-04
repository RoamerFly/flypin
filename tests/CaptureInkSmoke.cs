using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;

internal static partial class PinSmoke
{
    static void ExerciseInkTools(Form f)
    {
        ((Button)f.Controls.Find("ink-arrow",true).Single()).PerformClick();
        var layer=f.Controls.Find("captureInkCanvas",true).Single();
        layer.Refresh();
        Drag(layer,0x201,1,new Point(270,139),new Point(196,93));
        InkOption(f,"矩形");
        Drag(layer,0x201,1,new Point(12,61),new Point(189,112));
        InkOption(f,"序号");
        Drag(layer,0x201,1,new Point(262,136),new Point(262,136));
        WindowImage(f,"inline-annotations.png");
          var modeButton=(Button)f.Controls.Find("toolbarOptions",true).Single();
          var selection=Field(f,"selected");
          using(var before=new Bitmap(layer.Width,layer.Height))
          {
              layer.DrawToBitmap(before,layer.ClientRectangle);
              foreach(int index in new[]{1,0})
              {
                  modeButton.PerformClick();
                  modeButton.ContextMenuStrip.Items[index==1 ? "labels" : "icons"].PerformClick();
                  modeButton.ContextMenuStrip.Close();
                  Check(selection.Equals(Field(f,"selected")),"changing mode moved the selection");
                  using(var after=new Bitmap(layer.Width,layer.Height))
                  {
                      layer.DrawToBitmap(after,layer.ClientRectangle);
                      Match(before,after,"mode switch changed annotated pixels");
                  }
              }
          }
        foreach(string tool in new[]{"椭圆","高亮","马赛克","画笔","实色遮挡"})
        {
            InkOption(f,tool);
            Drag(layer,0x201,1,new Point(30,180),new Point(140,230));
        }
        InkOption(f,"折线");
        foreach(var p in new[]{new Point(35,250),new Point(90,274),new Point(143,250)})
            Drag(layer,0x201,1,p,p);
        Key(f,Keys.Enter);
        InkOption(f,"文字");
        using(var timer=new Timer {Interval=60})
        {
            timer.Tick+=(s,e)=>{
                var dialog=Application.OpenForms.Cast<Form>().FirstOrDefault(w=>w.Text=="添加文字");
                if(dialog==null) return;
                timer.Stop();
                Children(dialog).OfType<TextBox>().Single().Text="检查";
                ((Button)dialog.AcceptButton).PerformClick();
            };
            timer.Start();
            Drag(layer,0x201,1,new Point(210,202),new Point(210,202));
        }
        var marks=(System.Collections.IList)Field(Field(Field(f,"overlayInk"),"Info"),"Marks");
        var kinds=marks.Cast<object>().Select(m=>(string)Field(m,"Kind")).ToArray();
        Check(kinds.SequenceEqual(new[]{"arrow","box","number","ellipse","highlight","mosaic","pen","cover","polyline","text"}),"inline tools");
        Check((int)Field(marks[5],"BlockSize")==28 && (int)Field(marks[6],"Width")==62,"inline mark preferences");
        InkOption(f,"选择标注");
        Drag(layer,0x201,1,new Point(215,209),new Point(227,215));
        Check((Point)Field(marks[9],"A")==new Point(layer.Left+222,layer.Top+208),"selected text move");
        using(var timer=new Timer {Interval=60})
        {
            timer.Tick+=(s,e)=>{
                var dialog=Application.OpenForms.Cast<Form>().FirstOrDefault(w=>w.Text=="编辑标注");
                if(dialog==null) return;
                timer.Stop();
                Children(dialog).OfType<TextBox>().Single(b=>b.Multiline).Text="已检查";
                ((Button)dialog.AcceptButton).PerformClick();
            };
            timer.Start();
            InkOption(f,"编辑选中样式");
        }
        Check((string)Field(marks[9],"Text")=="已检查","inline style dialog");
        Key(f,Keys.Delete);
        Check(marks.Count==9,"delete selected mark");
        Key(f,Keys.Control | Keys.Shift | Keys.Z);
        Check(marks.Count==0,"clear overlay");
        Key(f,Keys.Control | Keys.Z);
        Check(marks.Count==9,"restore cleared overlay");
        Key(f,Keys.Control | Keys.Y);
        InkOption(f,"调整选区");
    }
    static void InkOption(Form selector,string label)
    {
        var options=(Button)selector.Controls.Find("inkOptions",true).Single();
        options.PerformClick();
        var item=Find(options.ContextMenuStrip.Items,label);
        Check(item!=null && item.Enabled,"ink menu item "+label);
        item.PerformClick();
        options.ContextMenuStrip.Close();
    }
    static void CaptureMarkedFixture(Form target,string action,bool ellipse,bool trimMosaic=false)
    {
        Exception failure=null;
        bool finished=false;
        target.Activate();
        target.Refresh();
        Application.DoEvents();
        using(var timer=new Timer {Interval=90})
        {
            timer.Tick+=(s,e)=>{
                var f=Application.OpenForms.Cast<Form>().FirstOrDefault(w=>w.GetType().Name=="Selector");
                if(f==null) return;
                timer.Stop();
                try
                {
                    if(ellipse) SendMessage(f.Handle,0x100,(IntPtr)Keys.Tab,IntPtr.Zero);
                    var a=f.PointToClient(target.PointToScreen(new Point(500,40)));
                    Drag(f,0x201,1,a,new Point(a.X+200,a.Y+120));
                    var box=(Button)f.Controls.Find("ink-box",true).Single();
                    box.PerformClick();
                    var layer=f.Controls.Find("captureInkCanvas",true).Single();
                    layer.Refresh();
                    Drag(layer,0x201,1,new Point(34,30),new Point(85,75));
                    InkOption(f,"实色遮挡");
                    Drag(layer,0x201,1,new Point(3,3),new Point(70,38));
                    Key(f,Keys.Control | Keys.Z);
                    Check(((System.Collections.IList)Field(Field(Field(f,"overlayInk"),"Info"),"Marks")).Count==1,"overlay undo");
                    Key(f,Keys.Control | Keys.Y);
                    if(trimMosaic)
                    {
                        InkOption(f,"马赛克");
                        Drag(layer,0x201,1,new Point(0,78),new Point(60,112));
                    }
                    InkOption(f,"调整选区");
                    Drag(f,0x201,1,new Point(a.X,a.Y+60), new Point(a.X+(trimMosaic ? 18 : -4),a.Y+60));
                    if(action=="Edit") RenderFixtureArea(f,target,"inline-toolbar.png");
                    ((Button)f.Controls.Find("action"+action,true).Single()).PerformClick();
                    finished=true;
                }
                catch(Exception ex) { failure=ex; f.DialogResult=DialogResult.Cancel; }
            };
            timer.Start();
            Call(app,"CaptureNew");
        }
        if(failure!=null) throw failure;
        Check(finished,"annotated capture did not finish");
    }
    static object Field(object owner,string name)
    {
        return owner.GetType().GetField(name,Members).GetValue(owner);
    }
    static void RenderFixtureArea(Form selector,Form target,string file)
    {
        selector.Refresh();
        var rect=target.RectangleToScreen(target.ClientRectangle);
        using(var scene=new Bitmap(rect.Width,rect.Height))
        using(var g=Graphics.FromImage(scene))
        {
            g.CopyFromScreen(rect.Location,Point.Empty,rect.Size);
            scene.Save(Path.Combine(output,file),ImageFormat.Png);
        }
    }
    static void CaptureInkChecks()
    {
        var work=Screen.PrimaryScreen.WorkingArea;
        var paper=Color.FromArgb(43,106,109);
        using(var target=new Form { FormBorderStyle=FormBorderStyle.None,StartPosition=FormStartPosition.Manual,
            AutoScaleMode=AutoScaleMode.None,TopMost=true,BackColor=paper,Bounds=new Rectangle(work.Left+40,work.Top+80,800,280) })
        {
            target.Paint+=(s,e)=>e.Graphics.FillRectangle(Brushes.Gold,518,118,4,33);
            target.Show();
            SaveWithPicker(()=>CaptureMarkedFixture(target,"Save",false),"inline-export.png");
            using(var png=new Bitmap(Path.Combine(output,"inline-export.png")))
            {
                Check(png.Size==new Size(204,120),"resized export "+png.Size);
                Check(png.GetPixel(47,21).ToArgb()==Color.Black.ToArgb(),"cover not baked into PNG");
                Check(png.GetPixel(89,62).ToArgb()!=paper.ToArgb(),"box not drawn at original desktop position");
                Check(png.GetPixel(100,70).ToArgb()==paper.ToArgb(),"unexpected background pixel");
                CaptureMarkedFixture(target,"Edit",false);
                var model=Field(app,"review");
                var marks=(System.Collections.IList)Field(Field(model,"Info"),"Marks");
                Check(marks.Count==2 && (Point)Field(marks[0],"A")==new Point(38,30),"editable mark coordinates");
                using(var image=(Bitmap)Call(model,"Image",false)) Match(png,image,"editable capture vs exported pixels");
                Call(app,"Undo");
                using(var image=(Bitmap)Call(model,"Image",false))
                    Check(image.GetPixel(47,21).ToArgb()==paper.ToArgb(),"editable capture undo");
                Call(app,"Redo");
                using(var image=(Bitmap)Call(model,"Image",false)) Match(png,image,"workbench redo");
            }
            var existing=Pins();
            CaptureMarkedFixture(target,"Pin",true);
            var pin=Pins().Except(existing).Single();
            using(var pixels=Shot(pin))
            {
                Check(pixels.GetPixel(8,4).A==0 && pixels.GetPixel(55,30).ToArgb()==Color.Black.ToArgb(),"ellipse clip and visible cover");
                pixels.Save(Path.Combine(output,"inline-masked-pin.png"),ImageFormat.Png);
            }
            pin.Close();
            CaptureMarkedFixture(target,"Pin",false);
            var rectangular=Pins().Except(existing).Single();
            var inherited=PinMarks(rectangular);
            Check(inherited.Count==2,"capture mark layers transferred to pin");
            Key(rectangular,Keys.Space);
            Key(rectangular,Keys.Control | Keys.Z);
            using(var pixels=Shot(rectangular))
                Check(pixels.GetPixel(47,21).ToArgb()==paper.ToArgb(),"remove capture cover on pinned image");
            rectangular.Close();
            SaveWithPicker(()=>CaptureMarkedFixture(target,"Save",false,true),"cropped-mosaic.png");
            CaptureMarkedFixture(target,"Edit",false,true);
            var cropped=Field(app,"review");
            var kept=(System.Collections.IList)Field(Field(cropped,"Info"),"Marks");
            Check(kept.Count==3 && ((Point)Field(kept[2],"A")).X==-18,"partly cropped mosaic not editable");
            using(var png=new Bitmap(Path.Combine(output,"cropped-mosaic.png")))
            using(var image=(Bitmap)Call(cropped,"Image",false))
            {
                Check(image.Size==new Size(182,120) && image.GetPixel(1,86).ToArgb()==Color.Gold.ToArgb(),"mosaic edge sample");
                Match(png,image,"partially clipped marks across edit and export");
            }
        }
        File.WriteAllText(Path.Combine(output,"capture-ink.txt"),
            "PASS: desktop selection, direct rectangle and menu cover, undo and redo, resize left edge, native PNG Save As, " +
            "full pixel comparison with editable workbench output, editing undo and redo, ellipse mask and marked pin, " +
            "cropped mosaic retaining editable geometry and sampling inside the final crop.");
    }
}
