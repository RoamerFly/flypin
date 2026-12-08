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
    static void CaptureEraserChecks(Form target, Color paper)
    {
        target.Activate();
        target.Refresh();
        Application.DoEvents();
        SaveWithPicker(() => {
            OnLayoutWindow(f => f.GetType().Name == "Selector", f => {
                var origin = f.PointToClient(target.PointToScreen(new Point(350,40)));
                Drag(f,0x201,1,origin,new Point(origin.X+300,origin.Y+140));
                Check((Rectangle)Field(f,"selected")==new Rectangle(origin,new Size(300,140)),"eraser selection size");
                InkOption(f,"实色遮挡");
                var canvas = f.Controls.Find("captureInkCanvas",true).Single();
                var model = Field(f,"overlayInk");
                var marks = BrowseMarks(model);
                Drag(canvas,0x201,1,new Point(30,40),new Point(80,74));
                InkOption(f,"序号");
                Drag(canvas,0x201,1,new Point(144,56),new Point(144,56));
                Drag(canvas,0x201,1,new Point(144,112),new Point(144,112));
                InkOption(f,"实色遮挡");
                Drag(canvas,0x201,1,new Point(204,33),new Point(237,76));
                InkOption(f,"高亮");
                Drag(canvas,0x201,1,new Point(31,41),new Point(77,72));
                HitButton(f,"ink-eraser");
                var first = new Point(55,56);
                Drag(canvas,0x201,1,first,first);
                Check(marks.Count==4 && (string)Field(marks[0],"Kind")=="cover","eraser did not target only the top layer");
                Key(f,Keys.Control|Keys.Z);
                Check(marks.Count==5 && (string)Field(marks[4],"Kind")=="highlight","single erasure did not undo");
                Key(f,Keys.Control|Keys.Y);
                SendMessage(canvas.Handle,0x201,(IntPtr)1,(IntPtr)((56<<16)|55));
                SendMessage(canvas.Handle,0x200,(IntPtr)1,(IntPtr)((56<<16)|223));
                Key(f,Keys.Escape);
                Check(marks.Count==4 && !canvas.Capture,"Esc committed or did not cancel the sweep");
                var last = new Point(223,56);
                Drag(canvas,0x201,1,first,last);
                Check(marks.Count==1 && (string)Field(marks[0],"Text")=="1","sweep missed marks or did not renumber");
                Key(f,Keys.Control|Keys.Z);
                Check(marks.Count==4 && (string)Field(marks[2],"Text")=="2","sweep did not undo as one action");
                var empty = new Point(285,115);
                Drag(canvas,0x201,1,empty,empty);
                Key(f,Keys.Control|Keys.Y);
                Check(marks.Count==1,"clicking blank space cleared redo");
                RenderFixtureArea(f,target,"eraser-toolbar.png");
                HitButton(f,"actionSave");
            });
            Call(app,"CaptureNew");
        },"erased.png",100,false,"FlyPin-");
        using (var png = new Bitmap(Path.Combine(output,"erased.png")))
        {
            Check(png.Size==new Size(300,140),"eraser export dimensions "+png.Size);
            Check(png.GetPixel(55,56).ToArgb()==paper.ToArgb() && png.GetPixel(223,56).ToArgb()==paper.ToArgb(),
                "erased cover pixels remained in PNG");
            Check(png.GetPixel(144,112).ToArgb()!=paper.ToArgb(),"retained number missing from PNG");
        }
    }
    static void CaptureSpotlightChecks(Form target, Color paper)
    {
        target.Activate();
        target.Refresh();
        Application.DoEvents();
        SaveWithPicker(() => {
            OnLayoutWindow(f => f.GetType().Name == "Selector", f => {
                var origin = f.PointToClient(target.PointToScreen(new Point(350,40)));
                var size = new Size(300,140);
                Drag(f,0x201,1,origin,origin+size);
                Check((Rectangle)Field(f,"selected")==new Rectangle(origin,size),"spotlight selection size");
                InkOption(f,"聚光灯");
                var canvas = f.Controls.Find("captureInkCanvas",true).Single();
                var marks = BrowseMarks(Field(f,"overlayInk"));
                Drag(canvas,0x201,1,new Point(25,22),new Point(100,99));
                Drag(canvas,0x201,1,new Point(84,50),new Point(185,119));
                Check(marks.Count==2,"spotlight regions missing");
                Key(f,Keys.Control|Keys.Z);
                Check(marks.Count==1,"undo second spotlight");
                Key(f,Keys.Control|Keys.Y);
                Check(marks.Count==2,"redo second spotlight");
                using (var preview = new Bitmap(canvas.Width,canvas.Height))
                {
                    canvas.DrawToBitmap(preview,canvas.ClientRectangle);
                    Check(preview.GetPixel(90,72).ToArgb()==paper.ToArgb() && preview.GetPixel(14,110).G<paper.G,
                        "overlapping spotlights did not preview as one bright area");
                }
                InkOption(f,"调整选区");
                RenderFixtureArea(f,target,"spotlight-selector.png");
                HitButton(f,"actionSave");
            });
            Call(app,"CaptureNew");
        },"spotlight.png",100,false,"FlyPin-");
        using (var png = new Bitmap(Path.Combine(output,"spotlight.png")))
        {
            Check(png.Size==new Size(300,140),"spotlight PNG dimensions");
            foreach (var p in new[] { new Point(63,70),new Point(90,72),new Point(145,100) })
                Check(png.GetPixel(p.X,p.Y).ToArgb()==paper.ToArgb(),"spotlight altered bright pixel " + p);
            Check(png.GetPixel(169,88).ToArgb()==Color.Gold.ToArgb(),"spotlight changed the target stripe");
            var dark = png.GetPixel(14,110);
            Check(dark.A==255 && dark.G>=43 && dark.G<=45 && dark.ToArgb()==png.GetPixel(234,45).ToArgb(),
                "spotlight dim pixels " + dark);
        }
    }
    static void CaptureWatermarkAndLens(Form target, Color paper)
    {
        target.Activate();
        target.Refresh();
        Application.DoEvents();
        SaveWithPicker(() => {
            OnLayoutWindow(f => f.GetType().Name == "Selector", f => {
                var origin = f.PointToClient(target.PointToScreen(new Point(350,40)));
                var size = new Size(300,140);
                Drag(f,0x201,1,origin,origin+size);
                InkOption(f,"实色遮挡");
                var layer = f.Controls.Find("captureInkCanvas",true).Single();
                Drag(layer,0x201,1,new Point(168,88),new Point(172,100));
                InkOption(f,"局部放大");
                Drag(layer,0x201,1,new Point(120,49),new Point(220,129));
                InkOption(f,"水印");
                using (var timer = new Timer {Interval=55})
                {
                    timer.Tick += (s,e) => {
                        var dialog = Application.OpenForms.Cast<Form>().FirstOrDefault(w => w.Text=="添加水印");
                        if (dialog==null) return;
                        timer.Stop();
                        Children(dialog).OfType<TextBox>().Single().Text="FlyPin";
                        ((Button)dialog.AcceptButton).PerformClick();
                    };
                    timer.Start();
                    Drag(layer,0x201,1,new Point(22,27),new Point(22,27));
                }
                var marks = BrowseMarks(Field(f,"overlayInk"));
                Check(marks.Count==3 && (string)Field(marks[2],"Text")=="FlyPin","watermark dialog did not place text");
                Key(f,Keys.Control|Keys.Z);
                Check(marks.Count==2,"undo watermark");
                Key(f,Keys.Control|Keys.Y);
                Check(marks.Count==3,"redo watermark");
                using (var preview = new Bitmap(layer.Width,layer.Height))
                {
                    layer.DrawToBitmap(preview,layer.ClientRectangle);
                    preview.Save(Path.Combine(output,"watermark-and-lens-preview.png"),ImageFormat.Png);
                    Check(preview.GetPixel(166,72).ToArgb()==Color.Gold.ToArgb(),"lens preview did not enlarge the stripe");
                }
                HitButton(f,"actionSave");
            });
            Call(app,"CaptureNew");
        },"watermark-and-lens.png",100,false,"FlyPin-");
        using (var png = new Bitmap(Path.Combine(output,"watermark-and-lens.png")))
        using (var preview = new Bitmap(Path.Combine(output,"watermark-and-lens-preview.png")))
        {
            Check(png.Size==new Size(300,140),"watermark/lens PNG dimensions");
            for (int x=166; x<174; x++)
                Check(png.GetPixel(x,73).ToArgb()==Color.Gold.ToArgb(),"magnification did not double the 4-pixel stripe: "+x);
            Check(png.GetPixel(165,73).ToArgb()==paper.ToArgb() && png.GetPixel(174,73).ToArgb()==paper.ToArgb(),
                "magnified neighboring pixels changed");
            Check(png.GetPixel(166,96).ToArgb()==Color.Black.ToArgb(),"magnification exposed a covered pixel");
            bool textFound = false;
            for (int y=27; y<60; y++)
                for (int x=22; x<85; x++)
                {
                    var pixel = png.GetPixel(x,y);
                    if (pixel.ToArgb()==paper.ToArgb()) continue;
                    Check(pixel.G>=paper.G && pixel.G<200 && pixel.ToArgb()==preview.GetPixel(x,y).ToArgb(),
                        "watermark did not match the translucent preview");
                    textFound |= pixel.G>paper.G+30;
                }
            Check(textFound,"watermark missing in PNG");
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
            SaveWithPicker(()=>CaptureMarkedFixture(target,"Save",false),"inline-export.png",100,false,"FlyPin-");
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
            SaveWithPicker(()=>CaptureMarkedFixture(target,"Save",false,true),"cropped-mosaic.png",100,false,"FlyPin-");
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
            CaptureEraserChecks(target,paper);
            CaptureSpotlightChecks(target,paper);
            CaptureWatermarkAndLens(target,paper);
        }
        File.WriteAllText(Path.Combine(output,"capture-ink.txt"),
            "PASS: desktop selection, direct rectangle and menu cover, undo and redo, resize left edge, native PNG Save As, " +
            "full pixel comparison with editable workbench output, editing undo and redo, ellipse mask and marked pin, " +
            "cropped mosaic retaining editable geometry, topmost erasure, drag across multiple marks, Esc cancellation, " +
            "single-step undo/redo, numbering and restored original PNG pixels; live overlap of two spotlights, " +
            "undo/redo and exact original and dimmed pixels in native PNG output; watermark preview and PNG opacity, " +
            "pixel doubling of a 4-pixel stripe, with cover preserved inside the magnifier.");
    }
}
