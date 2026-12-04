using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

internal static partial class PinSmoke
{
    [System.Runtime.InteropServices.DllImport("user32")]
    static extern void mouse_event(uint flags,uint x,uint y,uint data,UIntPtr extra);
    static void DefaultCursorOption()
    {
        using(var timer=new Timer {Interval=70})
        {
            timer.Tick+=(s,e)=>{
                var dialog=OpenForm("SettingsWindow");
                if(dialog==null) return;
                timer.Stop();
                Children(dialog).OfType<Button>().Single(b=>b.Text=="截图").PerformClick();
                var toggle=Children(dialog).Single(c=>c.AccessibleName=="截图默认包含鼠标指针");
                toggle.GetType().GetProperty("Checked").SetValue(toggle,true,null);
                Children(dialog).OfType<Button>().Single(b=>b.Text=="应用设置").PerformClick();
            };
            timer.Start(); Call(app,"Settings");
        }
    }
    static void RefreshChecks(bool checkDefault)
    {
        var original=Cursor.Position;
        var work=Screen.PrimaryScreen.WorkingArea;
        var size=new Size(240,140);
        var origin=new Point(22,25);
        var hot=new Point(120,85);
        var colors=new[]{Color.FromArgb(23,44,88),Color.FromArgb(66,123,95),Color.FromArgb(87,55,102)};
        using(var target=new Form { FormBorderStyle=FormBorderStyle.None,TopMost=true,ShowInTaskbar=false,
            StartPosition=FormStartPosition.Manual,Bounds=new Rectangle(work.Right-365,work.Top+62,320,205),
            Cursor=Cursors.Arrow,BackColor=colors[0],AutoScaleMode=AutoScaleMode.None })
        using(var visit=new Timer { Interval=150 })
        try
        {
            target.Show();
            target.Refresh();
            var screen=target.PointToScreen(origin);
            Cursor.Position=target.PointToScreen(hot);
            Application.DoEvents();
            Exception failure=null;
            visit.Tick+=(s,e)=>{
                var f=OpenForm("Selector");
                if(f==null) return;
                visit.Stop();
                try
                {
                    var a=f.PointToClient(screen);
                    var start=Cursor.Position;
                    Key(f,Keys.W); Key(f,Keys.A);
                    Check(Cursor.Position==new Point(start.X-1,start.Y-1),"W/A cursor movement");
                    Key(f,Keys.S); Key(f,Keys.D);
                    Check(Cursor.Position==start,"S/D cursor movement");
                    Drag(f,0x201,1,a,new Point(a.X+size.Width,a.Y+size.Height));
                    Check((bool)Field(f,"includeCursor")==checkDefault,"initial cursor setting");
                    var region=new Rectangle(a,size);
                    var plain=(Bitmap)Field(f,"cleanFrame");
                    if(!checkDefault) Key(f,Keys.Oemtilde);
                    var withCursor=(Bitmap)Field(f,"frame");
                    int diff=0;
                    for(int y=0;y<size.Height;y++) for(int x=0;x<size.Width;x++)
                    {
                        if(plain.GetPixel(a.X+x,a.Y+y)==withCursor.GetPixel(a.X+x,a.Y+y)) continue;
                        Check(Math.Abs(x+origin.X-hot.X)<75 && Math.Abs(y+origin.Y-hot.Y)<75,"cursor at wrong location");
                        diff++;
                    }
                    Check(diff>=12,"captured cursor missing: "+diff);
                    Cursor.Position=target.PointToScreen(new Point(275,175));
                    if(!checkDefault)
                    {
                        Key(f,Keys.Oemtilde);
                        Check(object.ReferenceEquals(plain,Field(f,"frame")),"cursor toggle failed to restore original");
                        HitButton(f,"ink-box");
                        var layer=f.Controls.Find("captureInkCanvas",true).Single();
                        Drag(layer,0x201,1,new Point(70,42),new Point(153,103));
                        Key(f,Keys.Space);
                        var button=(Button)f.Controls.Find("refreshFrame",true).Single();
                        Check(!button.Parent.Visible && layer.Visible,"hiding toolbar lost drawing layer");
                        Key(f,Keys.Right); Key(f,Keys.Left);
                        Check(!button.Parent.Visible,"moving selection reopened toolbar");
                        target.BackColor=colors[1]; target.Refresh();
                        layer.Focus();
                        PostMessage(layer.Handle,0x100,(IntPtr)Keys.F5,(IntPtr)1);
                        Application.DoEvents();
                        Check(f.Opacity==0,"F5 hold");
                        using(var probe=new Bitmap(1,1))
                        {
                            using(var g=Graphics.FromImage(probe)) g.CopyFromScreen(screen,Point.Empty,probe.Size);
                            Check(probe.GetPixel(0,0).ToArgb()==colors[1].ToArgb(),"live desktop not visible");
                        }
                        PostMessage(layer.Handle,0x101,(IntPtr)Keys.F5,(IntPtr)1);
                        Application.DoEvents();
                        Check(f.Opacity==1 && ((Bitmap)Field(f,"frame")).GetPixel(a.X,a.Y).ToArgb()==colors[1].ToArgb(),"F5 release did not sample desktop");
                        Check((Rectangle)Field(f,"selected")==region && !button.Parent.Visible,"refresh changed selection or toolbar");
                        Key(f,Keys.Space);
                        target.BackColor=colors[2];target.Refresh();
                        var click=button.PointToScreen(new Point(11,12));
                        Cursor.Position=click;
                        Application.DoEvents();
                        Check(WindowFromPoint(click)==button.Handle,"refresh button occluded");
                        mouse_event(2,0,0,0,UIntPtr.Zero);
                        try
                        {
                            Application.DoEvents();
                            Check(f.Opacity==0,"hold refresh button");
                        }
                        finally { mouse_event(4,0,0,0,UIntPtr.Zero); Application.DoEvents(); }
                        Check(f.Opacity==1 && ((Bitmap)Field(f,"frame")).GetPixel(a.X,a.Y).ToArgb()==colors[2].ToArgb(),"button release did not refresh");
                        Check((Rectangle)Field(f,"selected")==region && layer.Visible,"drawing state after refresh");
                    }
                    HitButton(f,"actionSave");
                }
                catch(Exception ex) { failure=ex; f.DialogResult=DialogResult.Cancel; }
            };
            string name=checkDefault ? "cursor.png" : "refreshed.png";
            visit.Start();
            SaveWithPicker(()=>{Call(app,"CaptureNew");if(failure!=null) throw failure;},name);
            using(var png=new Bitmap(Path.Combine(output,name)))
            {
                Check(png.Size==size,"export dimensions");
                int changed=0;
                for(int y=0;y<size.Height;y++) for(int x=0;x<size.Width;x++)
                {
                    var pixel=png.GetPixel(x,y);
                    if(pixel.ToArgb()==colors[checkDefault?0:2].ToArgb()) continue;
                    if(checkDefault) Check(Math.Abs(x+origin.X-hot.X)<75 && Math.Abs(y+origin.Y-hot.Y)<75,"exported cursor moved");
                    else Check(new Rectangle(66,38,92,70).Contains(x,y) && !new Rectangle(75,47,73,51).Contains(x,y),"overlay leaked into export");
                    changed++;
                }
                Check(changed>(checkDefault?12:100),"export missing cursor or annotation");
            }
            if(!checkDefault) DefaultCursorOption();
            File.WriteAllText(Path.Combine(output,checkDefault?"refresh-default.txt":"refresh.txt"),checkDefault?
                "PASS: settings applied in first process; second process exported the captured cursor at its original screen position.":
                "PASS: F5 live desktop, keyboard and button release, toolbar hide/show while drawing, exact selected bounds, all 33,600 exported pixels checked for refreshed background and preserved annotation.");
        }
        finally { Cursor.Position=original; }
    }
}
