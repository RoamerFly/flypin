using System;
using System.Collections;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;

internal static partial class PinSmoke
{
    static IList BrowseMarks(object review)
    {
        return (IList)Field(Field(review,"Info"),"Marks");
    }
    static void PageKey(Control focused,Keys key)
    {
        focused.Focus();
        PostMessage(focused.Handle,0x100,(IntPtr)key,(IntPtr)1);
        PostMessage(focused.Handle,0x101,(IntPtr)key,IntPtr.Zero);
        Application.DoEvents();
    }
    static void BrowseChecks(bool relocated)
    {
        string data=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"env/data");
        string folder=Path.Combine(data,"history"),regions=Path.Combine(data,"capture-regions.txt");
        var sample=new Rectangle(99,133,196,112);
        var current=new Rectangle(355,201,250,143);
        string legacy=Directory.GetFiles(folder,"2026-11-20*.flypin").Single();
        byte[] legacyBytes=File.ReadAllBytes(legacy);
        Action<Form> blank=f=>{
            using(var g=Graphics.FromImage((Bitmap)Field(f,"frame"))) g.Clear(Color.DarkSlateGray);
        };
        Action<Action<Form>> capture=step=>{
            OnLayoutWindow(f=>f.GetType().Name=="Selector",f=>{blank(f);step(f);});
            Call(app,"CaptureNew");
        };
        Func<int> count=()=>Directory.GetFiles(folder,"*.flypin").Length;
        if(!relocated)
        {
            HistoryCapture(sample,true);
            string originalRegions=File.ReadAllText(regions);
            File.WriteAllText(Path.Combine(folder,"9999-broken.flypin"),"broken test fixture");
            SaveWithPicker(()=>capture(f=>{
                Drag(f,0x201,1,current.Location,new Point(current.Right,current.Bottom));
                HitButton(f,"ink-box");
                var live=f.Controls.Find("captureInkCanvas",true).Single();
                Drag(live,0x201,1,new Point(21,15),new Point(89,69));
                PageKey(live,Keys.Oemcomma);
                var page=Field(f,"historyPage");
                Check(((Bitmap)Field(page,"Before")).Size==sample.Size,"did not skip corrupt record");
                Check(!live.Visible && !f.Controls.Find("actionRecord",true).Single().Enabled,"live tools active");
                Check(BrowseMarks(page).Count==1,"stored mark missing");
                HitButton(f,"older");
                page=Field(f,"historyPage");
                Check(((Bitmap)Field(page,"Before")).Size==new Size(640,280),"legacy page");
                HitButton(f,"ink-box");
                var canvas=f.Controls.Find("historyCanvas",true).Single();
                canvas.Refresh();
                var area=(Rectangle)Field(canvas,"area");
                Drag(canvas,0x201,1,new Point(area.Left+area.Width/8,area.Top+area.Height/4),
                    new Point(area.Left+area.Width/3,area.Top+area.Height/2));
                Check(BrowseMarks(page).Count==2,"draw on history page");
                Key(f,Keys.Control|Keys.Z);Check(BrowseMarks(page).Count==1,"undo history ink");
                Key(f,Keys.Control|Keys.Y);Check(BrowseMarks(page).Count==2,"redo history ink");
                HitButton(f,"ink-eraser");
                var edge=new Point(area.Left+area.Width/8,area.Top+area.Height/4);
                Drag(canvas,0x201,1,edge,edge);
                Check(BrowseMarks(page).Count==1,"erase history annotation");
                Key(f,Keys.Control|Keys.Z);Check(BrowseMarks(page).Count==2,"undo historical erasure");
                PageKey(canvas,Keys.OemPeriod);Check(BrowseMarks(Field(f,"historyPage")).Count==1,"draft contaminated neighbor");
                Key(f,Keys.Oemcomma);Check(BrowseMarks(Field(f,"historyPage")).Count==2,"draft lost across paging");
                var panel=f.Controls.Find("historyPage",true).Single();
                var toolbar=f.Controls.Find("toolbarOptions",true).Single().Parent;
                using(var screen=new Bitmap(f.Width,f.Height))
                {
                    f.DrawToBitmap(screen,f.ClientRectangle);
                    using(var image=screen.Clone(Rectangle.Union(panel.Bounds,toolbar.Bounds),screen.PixelFormat))
                        image.Save(Path.Combine(output,"inline-history.png"),ImageFormat.Png);
                }
                HitButton(f,"return");
                Check(live.Visible && (Rectangle)Field(f,"selected")==current && BrowseMarks(Field(f,"overlayInk")).Count==1,"current selection/ink lost");
                Key(f,Keys.Oemcomma);Key(f,Keys.Oemcomma);
                page=Field(f,"historyPage");Check(BrowseMarks(page).Count==2,"draft lost after return");
                using(var expected=(Bitmap)Call(page,"Image",true)) expected.Save(Path.Combine(output,"expected-edited.png"),ImageFormat.Png);
                HitButton(f,"actionSave");
            }),"history-edited.png");
            using(var expected=new Bitmap(Path.Combine(output,"expected-edited.png")))
            using(var saved=new Bitmap(Path.Combine(output,"history-edited.png"))) Match(expected,saved,"history edit output");
            Check(File.ReadAllText(regions)==originalRegions && count()==4,"output polluted ranges or wrong history count");
            Check(File.ReadAllBytes(legacy).SequenceEqual(legacyBytes),"source page overwritten");
            File.WriteAllText(Path.Combine(output,"browse-write.txt"),"PASS: comma and period, older/newer and return buttons; skipped damaged page, retained live selection and mark, edited 0.19 layers in the history overlay, undo/redo, drafts across navigation, full-resolution PNG matches every pixel, original file unchanged and independent region history.");
            return;
        }
        int before=count();
        SaveWithPicker(()=>capture(f=>{
            Key(f,Keys.Oemcomma);
            Check(BrowseMarks(Field(f,"historyPage")).Count==2,"saved edit did not relocate");
            HitButton(f,"actionSave");
        }),"relocated-edit.png");
        using(var expected=new Bitmap(Path.Combine(output,"history-edited.png")))
        using(var actual=new Bitmap(Path.Combine(output,"relocated-edit.png"))) Match(expected,actual,"moved history output");
        capture(f=>{Key(f,Keys.Oemcomma);HitButton(f,"actionPin");});
        var pin=Pins().Single();
        using(var expected=new Bitmap(Path.Combine(output,"history-edited.png")))
        using(var actual=Shot(pin)) {actual.Save(Path.Combine(output,"history-pin.png"));Match(expected,actual,"historical pin");}
        pin.Close();
        HistoryPump(()=>File.Exists(Path.Combine(output,"port.txt")));
        string endpoint="http://127.0.0.1:"+File.ReadAllText(Path.Combine(output,"port.txt")).Trim()+"/v1/chat/completions";
        Call(app,"SaveChatSettings",endpoint,"history-vision","只核对截图");
        capture(f=>{Key(f,Keys.Oemcomma);HitButton(f,"actionAsk");});
        var chat=(Form)Field(app,"chat");
        HitButton(chat,"send");
        HistoryPump(()=>chat.Controls.Find("conversation",true).Single().Text.Contains("已收到历史截图"));
        using(var expected=new Bitmap(Path.Combine(output,"history-edited.png")))
        using(var actual=new Bitmap(Path.Combine(output,"history-vision.png"))) Match(expected,actual,"history Q&A image");
        chat.Close();
        Check(count()==before,"read-only history actions duplicated files");
        SaveWithPicker(()=>capture(f=>{
            Key(f,Keys.Oemcomma);Key(f,Keys.R);
            Check(Field(f,"historyPage")==null && (Rectangle)Field(f,"selected")==sample,"R did not switch source");
            HitButton(f,"actionSave");
        }),"live-after-history.png");
        using(var live=new Bitmap(Path.Combine(output,"live-after-history.png")))
        {
            Check(live.Size==sample.Size,"live crop size");
            for(int y=0;y<live.Height;y++) for(int x=0;x<live.Width;x++)
                Check(live.GetPixel(x,y).ToArgb()==Color.DarkSlateGray.ToArgb(),"old pixels leaked into live capture");
        }
        using(var large=(IDisposable)Activator.CreateInstance(app.GetType().Assembly.GetType("Review")))
        {
            var image=new Bitmap(1800,850);
            using(var g=Graphics.FromImage(image))
            {
                g.Clear(Color.Transparent);
                g.FillRectangle(Brushes.Coral,200,183,785,315);
            }
            large.GetType().GetField("Before").SetValue(large,image);
            Call(large,"Save",Path.Combine(folder,"9999-z-large.flypin"));
            SaveWithPicker(()=>capture(f=>{
                PageKey(f,Keys.Oemcomma);
                var layer=f.Controls.Find("historyCanvas",true).Single();
                layer.Refresh();
                var fit=(Rectangle)Field(layer,"area");
                Check(fit.Width<image.Width && fit.Height<image.Height,"large image was not fit into preview");
                HitButton(f,"actionSave");
            }),"large-alpha.png");
            using(var saved=new Bitmap(Path.Combine(output,"large-alpha.png"))) Match(image,saved,"unscaled transparent source");
        }
        SetHistoryLimits(0,100);
        capture(f=>{Key(f,Keys.Oemcomma);Check(Field(f,"historyPage")==null,"disabled history loaded");f.DialogResult=DialogResult.Cancel;});
        File.WriteAllText(Path.Combine(output,"browse-read.txt"),"PASS: relocated portable app reopens edited layers; read-only save/pin and local Q&A preserve count and exact image; R returns to current frame at recorded location with all pixels verified; a downscaled preview exports all 1800 x 850 original RGBA pixels; disabled history does not browse.");
    }
}
