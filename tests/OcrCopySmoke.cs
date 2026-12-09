using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

internal static partial class PinSmoke
{
    const string ReadableText = "FLYPIN 6789";
    [DllImport("user32")] static extern bool OpenClipboard(IntPtr h);
    [DllImport("user32")] static extern bool CloseClipboard();
    [DllImport("user32")] static extern bool EmptyClipboard();
    [DllImport("user32")] static extern IntPtr GetClipboardData(uint id);

    static int ClipboardPeer(string mode)
    {
        using(var owner = new Form())
        {
            if(mode=="clip-paste" || mode=="clip-paste-table")
            {
                string expected=mode=="clip-paste" ? ReadableText : "NEW YORK\t125\r\n上海,南站\t240";
                using(var field=new TextBox {Multiline=true,AcceptsTab=true})
                {
                    owner.Controls.Add(field);
                    field.CreateControl();
                    SendMessage(field.Handle,0x0302,IntPtr.Zero,IntPtr.Zero); // WM_PASTE in the receiving process.
                    if(field.Text!=expected) return 1;
                    File.WriteAllText(Path.Combine(output,mode+".txt"),field.Text);
                    return 0;
                }
            }
            var deadline = Stopwatch.StartNew();
            while(deadline.ElapsedMilliseconds < 18000)
            {
                if(OpenClipboard(owner.Handle))
                {
                    try
                    {
                        if(mode=="clip-hold")
                        {
                            File.WriteAllText(Path.Combine(output,"hold.ready"),"locked");
                            while(!File.Exists(Path.Combine(output,"release")) && deadline.ElapsedMilliseconds<18000)
                                Thread.Sleep(5);
                            return 0;
                        }
                        IntPtr h = GetClipboardData(13);
                        IntPtr ptr = h == IntPtr.Zero ? IntPtr.Zero : GlobalLock(h);
                        if(ptr != IntPtr.Zero)
                        {
                            bool matches;
                            try {matches=Marshal.PtrToStringUni(ptr)==ReadableText;} finally {GlobalUnlock(h);}
                            if(matches) return mode=="clip-clear" && !EmptyClipboard() ? 1 : 0;
                        }
                    }
                    finally {CloseClipboard();}
                }
                Thread.Sleep(5);
            }
            return 2;
        }
    }
    static Process Peer(string mode)
    {
        return Process.Start(Application.ExecutablePath,mode+" \""+output+"\"");
    }
    static void DeniedOcrChecks()
    {
        using(var image=new Bitmap(350,100))
        using(var font=new Font("Arial",30,FontStyle.Bold))
        {
            using(var g=Graphics.FromImage(image))
            {
                g.Clear(Color.White);
                g.DrawString(ReadableText,font,Brushes.Black,8,18);
            }
            image.RotateFlip(RotateFlipType.Rotate270FlipNone);
            OnLayoutWindow(f=>f.Controls.Find("ocrRight",true).Any(b=>b.Enabled),f=>{
                HitButton(f,"ocrRight");
                OnLayoutWindow(w=>w==f && f.Text.Contains("可编辑") &&
                               Children(w).OfType<TextBox>().Single().Text.Trim()==ReadableText,w=>{
                    HitButton(w,"copyOcr");
                    OnLayoutWindow(v=>v==f && v.Text.Contains("剪贴板正忙"),v=>{
                        Check(Children(v).OfType<TextBox>().Single().Text.Trim()==ReadableText,"result lost");
                        Check(v.Controls.Find("copyOcr",true).Single().Enabled,"retry disabled");
                        WindowImage(v,"ocr-retry.png");
                        v.Close();
                    });
                });
            });
            Call(app,"RecognizeImage",image,false,false);
            image.RotateFlip(RotateFlipType.Rotate90FlipNone);
            OnLayoutWindow(f=>f.Text.Contains("剪贴板正忙"),f=>{
                var field=Children(f).OfType<TextBox>().Single();
                Check(field.Text.Trim()==ReadableText && !field.ReadOnly,"automatic copy lost text");
                f.Close();
            });
            Call(app,"RecognizeImage",image,false,true);
            using(var g=Graphics.FromImage(image))g.Clear(Color.White);
            OnLayoutWindow(f=>f.Text.Contains("未识别到文字"),f=>{
                Check(!f.Controls.Find("copyOcr",true).Single().Enabled,"blank copy enabled");
                f.Close();
            });
            Call(app,"RecognizeImage",image,false,true);
            File.WriteAllText(Path.Combine(output,"ocr-denied.txt"),"PASS: Windows denied desktop clipboard access. Right rotation corrected sideways image; bundled OCR recognized exact text. Manual and automatic copy each retained editable recognition with an enabled retry button. Blank input disabled copy.");
        }
    }
    static void OcrCopyChecks(bool baseline)
    {
        string release=Path.Combine(output,"release");
        using(var source=new Bitmap(350,100))
        using(var font=new Font("Arial",30,FontStyle.Bold))
        {
            using(var g=Graphics.FromImage(source))
            {
                g.Clear(Color.White);
                g.DrawString(ReadableText,font,Brushes.Black,8,18);
            }
            Action<bool> recognize=autoCopy=>Call(app,"RecognizeImage",source,false,autoCopy);
            Clipboard.SetText("start");
            using(var clearer=Peer("clip-clear"))
            {
                if (!baseline)
                    OnLayoutWindow(f=>f.Text.Contains("剪贴板内容已变化"),f=>{
                        Check(Children(f).OfType<TextBox>().Single().Text.Trim()==ReadableText,"lost result after clear");
                        HitButton(f,"copyOcr");
                    });
                recognize(true);
                Check(clearer.WaitForExit(3500) && clearer.ExitCode==0,"peer did not clear expected OCR text");
                Check(((Control)Field(app,"status")).Text.Contains("已将识别文字复制"),"copy status missing");
                if(baseline)
                {
                    Check(Clipboard.GetText()=="","0.21 did not reproduce");
                    File.WriteAllText(Path.Combine(output,"ocr-legacy.txt"),"Reproduced on 0.21: another process observed the exact OCR string and cleared it. The dialog closed with success; consumer read zero characters.");
                    return;
                }
            }
            using(var reader=Peer("clip-read"))
                Check(reader.WaitForExit(3500) && reader.ExitCode==0,"independent read after retry");
            using(var receiver=Peer("clip-paste"))
                Check(receiver.WaitForExit(3500) && receiver.ExitCode==0,"independent text box paste after retry");
            Clipboard.SetText("before contention");
            using(var holder=Peer("clip-hold"))
            {
                HistoryPump(()=>File.Exists(Path.Combine(output,"hold.ready")));
                OnLayoutWindow(f=>f.Text.Contains("剪贴板正忙"),f=>{
                    Check(Children(f).OfType<TextBox>().Single().Text.Trim()==ReadableText,"lost result under lock");
                    HitButton(f,"copyOcr");
                    var timer=new System.Windows.Forms.Timer{Interval=320};
                    timer.Tick+=(s,e)=>{timer.Stop();timer.Dispose();File.WriteAllText(release,"release");};
                    timer.Start();
                });
                recognize(true);
                Check(holder.WaitForExit(3000) && Clipboard.GetText()==ReadableText,"transient/persistent lock retry");
            }
            source.RotateFlip(RotateFlipType.Rotate90FlipNone);
            OnLayoutWindow(f=>f.Controls.Find("ocrLeft",true).Any(b=>b.Enabled),f=>{
                HitButton(f,"ocrLeft");
                OnLayoutWindow(w=>w==f && Children(f).OfType<TextBox>().Single().Text.Trim()==ReadableText &&
                               f.Controls.Find("ocrLeft",true).Single().Enabled,w=>{
                    var field=Children(f).OfType<TextBox>().Single();
                    field.Text="中文第一行\r\n第二行🚀结束";
                    field.Select(2,10);
                    var selected=field.SelectedText;
                    HitButton(f,"copyOcr");
                    OnLayoutWindow(v=>v==f && v.Text=="已复制识别文字",v=>{
                        Check(Clipboard.GetText()==selected,"Unicode multiline selection");
                        v.Close();
                    });
                });
            });
            recognize(false);
            // Use the verified OCR payload rather than seed the blank-image test with an unchecked OLE write.
            var beforeBlank=Clipboard.GetText();
            Check(!string.IsNullOrWhiteSpace(beforeBlank),"precondition: selected clipboard text unavailable");
            bool blankDialog=false;
            OnLayoutWindow(f=>f.Text.Contains("未识别到文字"),f=>{
                Check(!f.Controls.Find("copyOcr",true).Single().Enabled,"blank copy enabled");
                blankDialog=true;
                f.Close();
            });
            using(var blank=new Bitmap(100,350))
            {
                using(var g=Graphics.FromImage(blank)) g.Clear(Color.White);
                Call(app,"RecognizeImage",blank,false,true);
            }
            string afterBlank=Clipboard.GetText();
            Check(blankDialog && afterBlank==beforeBlank,"blank dialog="+blankDialog+"; clipboard before="+beforeBlank+"; after="+afterBlank);
            CheckCaptureOcrPreview(beforeBlank);
            File.WriteAllText(Path.Combine(output,"ocr-copy.txt"),"PASS: real portable OCR, independent process cleared just-written text, retry retained result, independent CF_UNICODETEXT readback, long lock with recoverable error and short lock with successful retry, sideways image corrected and recognized, Unicode multiline partial copy, blank image preserved prior clipboard.");
        }
    }
    static void CheckCaptureOcrPreview(string before)
    {
        var region=new Rectangle(100,100,350,100);
        Action<Form> stage=f=>{
            using(var graphics=Graphics.FromImage((Bitmap)Field(f,"frame")))
            using(var font=new Font("Arial",30,FontStyle.Bold))
            {
                graphics.FillRectangle(Brushes.White,region);
                graphics.DrawString(ReadableText,font,Brushes.Black,region.X+8,region.Y+18);
            }
            Call(f,"Stage",region);
        };
        OnLayoutWindow(f=>f.GetType().Name=="Selector",selector=>{
            stage(selector);
            OnLayoutWindow(f=>f.Name=="captureOcrPreview" && FindOcr(f).Enabled,dialog=>{
                var text=(TextBox)dialog.Controls.Find("ocrText",true).Single();
                Check(dialog.Owner==selector && selector.Visible && text.Text.Trim()==ReadableText && Clipboard.GetText()==before,
                    "preview OCR should retain the selection and wait before copying");
                WindowImage(dialog,"capture-ocr-preview.png");
                ((CheckBox)dialog.Controls.Find("ocrDirectNext",true).Single()).Checked=true;
                HitButton(dialog,"copyOcr");
                OnLayoutWindow(f=>f==dialog && f.Text=="已复制识别文字",w=>w.Close());
            });
            Key(selector,Keys.Shift|Keys.C);
            Check((Rectangle)Field(selector,"selected")==region && Clipboard.GetText()==ReadableText,"OCR preview lost result or selection");
            Key(selector,Keys.Escape);
        });
        Call(app,"CaptureNew");
        Check((bool)Field(Field(app,"prefs"),"OcrDirectCopy"),"direct-copy preference was not recorded");
        Clipboard.SetText(before);
        OnLayoutWindow(f=>f.GetType().Name=="Selector",selector=>{stage(selector);Key(selector,Keys.Shift|Keys.C);});
        Call(app,"CaptureNew");
        Check(Clipboard.GetText()==ReadableText,"opt-in direct OCR copy failed");
        File.WriteAllText(Path.Combine(output,"ocr-preview.txt"),"PASS: selected capture stays visible behind editable OCR; clipboard waits for Copy; opt-in remembered and the next capture copies directly.");
    }
    static Control FindOcr(Form dialog) { return dialog.Controls.Find("copyOcr",true).Single(); }
}
