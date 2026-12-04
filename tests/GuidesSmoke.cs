using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal static partial class PinSmoke
{
    [DllImport("user32")] static extern void keybd_event(byte key,byte scan,uint flags,UIntPtr extra);
    static void GuidePaintWait()
    {
        var watch=Stopwatch.StartNew();
        while(watch.ElapsedMilliseconds<170) {Application.DoEvents();System.Threading.Thread.Sleep(5);}
    }
    static Bitmap GuideScreen(Form selector, Rectangle area)
    {
        GuidePaintWait();
        using(var bmp=new Bitmap(selector.Width,selector.Height))
        {
            selector.DrawToBitmap(bmp,selector.ClientRectangle);
            return bmp.Clone(area,bmp.PixelFormat);
        }
    }
    static int ChangedColumn(Bitmap a,Bitmap b,int x,int y)
    {
        int count=0;
        for(int i=0;i<32;i++)
            if(a.GetPixel(x,y+i).ToArgb()!=b.GetPixel(x,y+i).ToArgb()) count++;
        return count;
    }
    static void GuideSettings(int mode,bool thirds)
    {
        OnLayoutWindow(f=>f.GetType().Name=="SettingsWindow",w=>{
            Children(w).OfType<Button>().Single(b=>b.Text=="截图").PerformClick();
            var choice=Children(w).Single(c=>c.AccessibleName=="显示辅助线");
            choice.GetType().GetProperty("SelectedIndex").SetValue(choice,mode,null);
            var grid=Children(w).Single(c=>c.AccessibleName=="三分构图网格");
            grid.GetType().GetProperty("Checked").SetValue(grid,thirds,null);
            Children(w).OfType<Button>().Single(b=>b.Text=="应用设置").PerformClick();
        });
        Call(app,"Settings");
    }
    static void GuideChecks()
    {
        var working=Screen.PrimaryScreen.WorkingArea;
        var oldCursor=Cursor.Position;
        var region=new Rectangle(145,95,330,180);
        var sample=new Rectangle(working.Right-760,working.Top+75,690,415);
        using(var clean=new Bitmap(sample.Width,sample.Height))
        {
            using(var g=Graphics.FromImage(clean))
            {
                g.Clear(Color.FromArgb(36,62,87));
                g.FillRectangle(Brushes.Coral,386,135,25,25);
            }
            Action<Form> select=f=>{
                var local=f.RectangleToClient(sample);
                // Supply repeatable source pixels, including when the desktop is covered by another app.
                using(var g=Graphics.FromImage((Bitmap)Field(f,"frame"))) g.DrawImageUnscaled(clean,local.Location);
                var start=new Point(local.X+region.X,local.Y+region.Y);
                Drag(f,0x201,1,start,new Point(start.X+region.Width,start.Y+region.Height));
                Cursor.Position=new Point(sample.X+410,sample.Y+173);
                f.Activate();GuidePaintWait();
            };
            try
            {
                using(var expected=clean.Clone(region,clean.PixelFormat))
                {
                    OnLayoutWindow(f=>f.GetType().Name=="Selector",f=>{
                        select(f);
                        using(var before=GuideScreen(f,f.RectangleToClient(sample)))
                        {
                            keybd_event(0x12,0,0,UIntPtr.Zero);
                            try
                            {
                                using(var alt=GuideScreen(f,f.RectangleToClient(sample)))
                                {
                                    Check(ChangedColumn(before,alt,310,103)>8,"Alt center guide: modifiers="+Control.ModifierKeys+
                                        ", selector active="+(Form.ActiveForm==f)+", focus="+f.ContainsFocus);
                                    Check(ChangedColumn(before,alt,145,40)>8,"Alt edge extension");
                                    Check(ChangedColumn(before,alt,410,102)>8,"Alt pointer guide");
                                    Check(ChangedColumn(before,alt,255,103)==0,"unexpected default grid");
                                    Check(ChangedColumn(before,alt,428,70)>20,"default magnifier");
                                }
                            }
                            finally {keybd_event(0x12,0,2,UIntPtr.Zero);}
                            using(var released=GuideScreen(f,f.RectangleToClient(sample)))
                                Check(ChangedColumn(before,released,310,103)==0,"Alt release");
                        }
                        f.DialogResult=DialogResult.Cancel;
                    });
                    Call(app,"CaptureNew");
                    GuideSettings(1,true);
                    OnLayoutWindow(f=>f.GetType().Name=="Selector",f=>{
                        select(f);
                        HitButton(f,"ink-box");
                        using(var overlay=GuideScreen(f,f.RectangleToClient(sample)))
                        {
                            Check(ChangedColumn(clean,overlay,255,103)>8,"grid over annotation canvas");
                            overlay.Save(Path.Combine(output,"guides.png"),ImageFormat.Png);
                        }
                        HitButton(f,"actionSave");
                    });
                    string filename=Path.Combine(output,"clean.png");
                    SaveWithPicker(()=>Call(app,"CaptureNew"),filename);
                    using(var png=new Bitmap(filename)) Match(expected,png,"guides excluded from PNG");
                    OnLayoutWindow(f=>f.GetType().Name=="Selector",f=>{
                        select(f);
                        HitButton(f,"ink-box");
                        var canvas=f.Controls.Find("captureInkCanvas",true).Single();
                        Drag(canvas,0x201,1,new Point(40,30),new Point(125,85));
                        foreach(var mode in new[]{"labels","icons"})
                        {
                            var menu=LayoutMenu(f);
                            menu.Items[mode].PerformClick();
                            menu.Close();
                            var edit=f.Controls.Find("actionEdit",true).Single();
                            Check((Field(edit,"CenterGlyph")==null)==(mode=="labels"),"live toolbar mode");
                            Check(canvas.Visible,"switch interrupted annotation");
                        }
                        HitButton(f,"actionSave");
                    });
                    string marked=Path.Combine(output,"marked.png");
                    SaveWithPicker(()=>Call(app,"CaptureNew"),marked);
                    using(var png=new Bitmap(marked))
                    {
                        Check(png.Size==expected.Size,"mode switch moved selection");
                        Check(ChangedColumn(expected,png,40,40)>25,"mode switch lost rectangle");
                        Check(ChangedColumn(expected,png,110,105)==0,"guide leaked into annotated PNG");
                    }
                    GuideSettings(2,true);
                    OnLayoutWindow(f=>f.GetType().Name=="Selector",f=>{
                        select(f);
                        keybd_event(0x12,0,0,UIntPtr.Zero);
                        try
                        {
                            using(var disabled=GuideScreen(f,f.RectangleToClient(sample)))
                                Check(ChangedColumn(clean,disabled,255,103)==0 && ChangedColumn(clean,disabled,310,103)==0,"disabled guides");
                        }
                        finally {keybd_event(0x12,0,2,UIntPtr.Zero);}
                        f.DialogResult=DialogResult.Cancel;
                    });
                    Call(app,"CaptureNew");
                }
            }
            finally {Cursor.Position=oldCursor;}
        }
        File.WriteAllText(Path.Combine(output,"guides.txt"),"PASS: Alt hold/release, default cursor/center/edge guides and magnifier, optional thirds over the active annotation canvas, always/off modes, all pixels of the clean 330 x 180 exported PNG, and annotation retained after switching to text buttons and back to icons.");
    }
}
