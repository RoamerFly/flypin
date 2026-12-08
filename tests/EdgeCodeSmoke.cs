using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

internal static partial class PinSmoke
{
    static void PinEdgeChecks()
    {
        var pin=(Form)Call(app,"PinImage",new Bitmap(200,100));
        var initial=new Rectangle(250,220,200,100);
        for(int x=-1;x<=1;x++) for(int y=-1;y<=1;y++)
        {
            if(x==0 && y==0)continue;
            pin.Bounds=initial;
            Point start=new Point(x==0?100:x<0?1:198,y==0?50:y<0?1:98);
            Drag(pin,0x201,1,start,new Point(start.X+x*40,start.Y+y*20));
            var expected=new Rectangle(initial.X+(x<0?-40:x==0?-20:0),initial.Y+(y<0?-20:y==0?-10:0),240,120);
            Check(pin.Bounds==expected,"resize "+x+","+y+" "+pin.Bounds+" expected "+expected);
        }
        pin.Bounds=initial;
        Drag(pin,0x201,1,new Point(44,33),new Point(65,56));
        Check(pin.Bounds==new Rectangle(271,243,200,100),"interior move");
        Key(pin,Keys.L);
        var locked=pin.Bounds;
        Drag(pin,0x201,1,new Point(1,1),new Point(21,11));
        Check(pin.Bounds==locked,"locked edge");
        Key(pin,Keys.L);
        var pointer=Cursor.Position;
        pin.Location=new Point(pointer.X-28,pointer.Y-21);
        Call(pin,"SetThrough",true);
        var bar=(Form)Field(pin,"exitBar");
        Check(bar!=null && bar.Visible,"through recovery bar");
        var grip=bar.Controls.Find("moveThroughPin",true).Single();
        var pos=pin.Location;
        Drag(grip,0x201,1,new Point(12,12),new Point(42,32));
        Check(pin.Location==new Point(pos.X+30,pos.Y+20) && (bool)Field(pin,"through"),"passthrough drag");
        ((Button)bar.Controls.OfType<Button>().Single()).PerformClick();
        Check(!(bool)Field(pin,"through"),"exit passthrough");
        pin.Close();
        File.WriteAllText(Path.Combine(output,"edges.txt"),"PASS: native mouse events on all four edges and all four corners; aspect ratio and opposite anchor, interior move, locked pin, move through recovery handle and exit passthrough.");
    }
    static void BarcodeChecks()
    {
        var zxing=Assembly.LoadFrom(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"env/lib/zxing.dll"));
        Type writerType=zxing.GetType("ZXing.BarcodeWriter");
        foreach(var item in new[]{new[]{"CODE_128","FLYPIN-2026"},new[]{"EAN_13","5901234123457"},
                                 new[]{"DATA_MATRIX","FlyPin-42"},new[]{"QR_CODE","FlyPin-42"},
                                 new[]{"AZTEC","FLYPIN-AZTEC"},new[]{"PDF_417","FLYPIN-PDF417"},
                                 new[]{"MSI","1234566"},new[]{"MSI","1234567"}})
        {
            bool linear=item[0]=="CODE_128" || item[0]=="EAN_13" || item[0]=="MSI";
            var writer=Activator.CreateInstance(writerType);
            var format=writerType.GetProperty("Format");
            format.SetValue(writer,Enum.Parse(format.PropertyType,item[0]),null);
            var options=writerType.GetProperty("Options").GetValue(writer,null);
            options.GetType().GetProperty("Width").SetValue(options,linear?450:240,null);
            options.GetType().GetProperty("Height").SetValue(options,linear?145:240,null);
            var method=writerType.GetMethod("Write",new[]{typeof(string)});
            using(var image=(Bitmap)method.Invoke(writer,new object[]{item[1]}))
            {
                image.RotateFlip(RotateFlipType.Rotate90FlipNone);
                using(var padded=new Bitmap(image.Width+60,image.Height+60))
                {
                    using(var g=Graphics.FromImage(padded)){g.Clear(Color.White);g.DrawImageUnscaled(image,30,30);}
                    var review=Activator.CreateInstance(app.GetType().Assembly.GetType("Review"));
                    review.GetType().GetField("Before").SetValue(review,new Bitmap(padded));
                    Call(app,"Replace",review,true);
                    OnLayoutWindow(f=>f.Text=="条码内容",f=>{
                        var field=Children(f).OfType<TextBox>().Single();
                        if(item[0]=="MSI")
                        {
                            var mode=f.Controls.Find("barcodeMode",true).Single();
                            var selected=mode.GetType().GetProperty("SelectedIndex");
                            selected.SetValue(mode,1,null);
                            Check(field.Text==item[1],"decoded MSI including check digit");
                            selected.SetValue(mode,2,null);
                            Check(field.Text==(item[1]=="1234566" ? item[1] : ""),"MSI verification result for "+item[1]);
                            if(item[1]=="1234567"){f.Close();return;}
                        }
                        else Check(field.Text==item[1],"decoded "+item[0]+" as "+field.Text);
                        Check(f.Controls.Find("barcodeFormat",true).Single().Text==item[0],"displayed incorrect barcode type");
                        f.Close();
                    });
                    Call(app,"ReadCode");
                    padded.Save(Path.Combine(output,item[0]+".png"),System.Drawing.Imaging.ImageFormat.Png);
                }
            }
        }
        File.WriteAllText(Path.Combine(output,"codes.txt"),"PASS: format and text from rotated Code 128, EAN-13, Data Matrix, QR, Aztec, PDF417 and MSI, including MSI raw and verified Mod 10 modes.");
    }
}
