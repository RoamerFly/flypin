using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using FlyPin.Core;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // Never submit to any real spooler, open a system file picker or publish
    // to the desktop clipboard from the isolated test executable.
    internal static Func<Window,SKBitmap,PrintLayout?,bool>? TestPrintConfirmation;
    private string? testPrintPdfPath;
    internal async Task CheckReviewOutputs(IClassicDesktopStyleApplicationLifetime app)
    {
        if (canReactivate || tray!=null || source!=null || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Requires detached workbench with clean profile");
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(29));
        var token=stop.Token;
        var command=OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        async Task Wait(Func<bool> predicate,string step)
        {
            for(int n=0;n<280 && !predicate();n++) await Task.Delay(16,token);
            if (!predicate()) throw new IOException(step+" / "+Message.Text+" / "+string.Join(",",
                app.Windows.Where(w=>w.IsVisible).Select(w=>w.Title)));
        }
        void Send(Control target,Key key,KeyModifiers mods=0) =>
            target.RaiseEvent(new KeyEventArgs { RoutedEvent=KeyDownEvent,Key=key,KeyModifiers=mods });
        void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static SKBitmap Canvas(int w,int h,SKColor color)
        {
            var frame=new SKBitmap(w,h,SKColorType.Bgra8888,SKAlphaType.Premul);
            frame.Erase(color);
            return frame;
        }
        string[] all=["threshold","repeat","dispatch","preview"];
        var cases=Environment.GetEnvironmentVariable("FLYPIN_REVIEW_OUTPUTS")?.Split(',') ?? all;
        if (!cases.Any() || cases.Except(all).Any()) throw new IOException("Invalid review routes");
        if(cases.Contains("threshold"))
        {
            using var a=Canvas(103,43,SKColors.Black);
            using var b=Canvas(103,43,SKColors.Black);
            void Change(int x,int y,int count,SKColor color)
            {
                for (int i=0;i<count;i++) b.SetPixel(x+i,y,color);
            }
            Change(0,0,5,new SKColor(19,19,19));
            Change(20,0,2,new SKColor(255,255,255));
            Change(40,1,3,new SKColor(20,0,0));
            Change(60,1,3,new SKColor(0,20,0));
            Change(40,22,3,new SKColor(0,0,20));
            Change(80,22,3,new SKColor(0,0,0,0));
            Change(100,40,3,new SKColor(255,255,255));
            var first=EditorInkRenderer.Png(a);
            var second=EditorInkRenderer.Png(b);
            var diff=new ReviewDiff(first,second,[],null,token);
            var regions=diff.Regions([],token);
            Check(regions.SequenceEqual([new PixelRect(40,0,40,20),new PixelRect(40,20,20,20),new PixelRect(100,40,3,3)]),
                "F05-21 19/20 channel, 2/3 hits, horizontal only, alpha-only and clipped edge "+string.Join(";",regions));
            using var highlight=SKBitmap.Decode(diff.Highlight(regions));
            var tint=highlight.GetPixel(52,6);
            Check(highlight.GetPixel(50,0)==SKColors.DarkOrange && highlight.GetPixel(40,8)==SKColors.DarkOrange &&
                highlight.GetPixel(39,8)==SKColors.Black && tint.Red==55 && Math.Abs(tint.Green-38)<=1 &&
                tint.Blue==0 && highlight.GetPixel(80,22).Alpha==0,"F05-21 orange 1px border, alpha-55 fill and clear exterior "+tint);
            var mask=new PinMark(PinTool.Ignore,0xff000000,1,[new(103,43),new(40,0)]);
            var hidden=new ReviewDiff(first,second,[mask],null,token);
            Check(hidden.Regions([],token).Length==0 && hidden.Highlight([]).SequenceEqual(second),
                "F05-21 reversed ignore rectangle excludes final partial tile without modifying source");
            File.WriteAllBytes(Path.Combine(Root,"diff.png"),diff.Highlight(regions));
        }
        Show();
        try
        {
            var baseColor=new SKColor(20,60,90);
            var latest=new SKColor(64,150,90);
            if(cases.Any(s=>s is "repeat" or "dispatch" or "threshold"))
            {
                using var sample=Canvas(240,120,baseColor);
                var cover=new PinMark(PinTool.Cover,0xffca2430,5,[new(40,34),new(60,54)]);
                using var composed=RegionPicker.RenderSelection(sample,[cover]);
                LoadSelection(composed,sample,[cover],null,null);
                workbenchNote!.Text="保留说明";
                var (seed,marks)=await BuildWorkbenchSeed(workbenchNote.Text);
                if (cases.Contains("repeat"))
                {
                    await Task.Run(()=>LegacyReview.SaveBaseline(seed,null,token),token);
                    baselineStored=true;
                    storedNote=workbenchNote.Text;
                }
                async Task Take(SKColor color)
                {
                    var shot=new ReviewCapture(seed,null);
                    using var after=Canvas(240,120,color);
                    shot.Capture(after,new PixelRect(0,0,800,600),new PixelSize(800,600),new PixelRect(10,10,240,120));
                    var old=comparisonView;
                    await ApplyWorkbenchRetake(source!,seed,marks,shot);
                    await Wait(()=>comparisonView!=null && comparisonView!=old && !Preview.IsVisible,"missing comparison");
                    Check(shot.Taken==repeatedAt && workbenchAfter!.SequenceEqual(shot.Png!),
                        "F05-20 current comparison uses the latest frame and time "+color);
                }
                if (cases.Contains("threshold"))
                {
                    await Take(baseColor);
                    Check(Message.Text?.Contains("未检出显著差异")==true &&
                        (await BuildFeedback(2)).Text!.Contains("未检出显著差异"),"F05-21 unchanged status and text feedback");
                }
                if (cases.Contains("repeat"))
                {
                    await Take(SKColors.OrangeRed);
                    await Task.Delay(35,token);
                    await Take(latest);
                    var last=repeatedAt;
                    var row=LegacyReview.Inspect(LegacyReview.BaselinePath);
                    await LoadReviewInWorkbench(row,token);
                    await Wait(()=>comparisonView!=null && IsVisible && Save.IsEnabled,"reopened baseline");
                    using var stored=SKBitmap.Decode(workbenchAfter);
                    Check(stored.GetPixel(3,3)==latest && repeatedAt==last && editorMarks.Length==1 &&
                        workbenchNote.Text=="保留说明" && source!.GetPixel(8,8)==baseColor &&
                        source.GetPixel(50,44)==new SKColor(0xffca2430),"F05-20 reopen preserves last retake, first frame, mark and note");
                    await Snap(this,"review-reopened");
                }
                if (cases.Contains("dispatch"))
                {
                    if (!cases.Contains("repeat")) await Take(latest);
                    await Wait(()=>Save.IsEnabled && pendingPreview.IsCompleted && IsEnabled,"workbench ready");
                    PreviewArea.Focus();
                    byte[]? copy=null;
                    testCaptureOutput=bytes=> {copy=bytes;return Task.CompletedTask;};
                    Send(this,Key.C,command);
                    await Wait(()=>copy!=null && !copyingImageOutput,"copy latest");
                    using var marked=SKBitmap.Decode(copy!);
                    Check(marked.Width==240 && marked.Height==120 && marked.GetPixel(50,44)==new SKColor(0xffca2430)
                        && marked.GetPixel(30,10)!=baseColor && marked.GetPixel(0,5)==SKColors.DarkOrange,
                        "F05-23 Copy Image is the latest marked and highlighted frame");
                    Send(this,Key.S,command);
                    await Wait(()=>pinEditor is { IsVisible:true,source:not null },"save comparison");
                    var editor=pinEditor!;
                    using var sheet=editor.source!.Copy();
                    Check(sheet.Width==516 && sheet.Height>182 && sheet.GetPixel(42,42)==baseColor &&
                        sheet.GetPixel(294,42)==marked.GetPixel(30,10) && sheet.GetPixel(62,76)==marked.GetPixel(50,44) &&
                        sheet.GetPixel(314,76)==marked.GetPixel(50,44),"F05-23 Export includes both annotated frames and description");
                    Send(editor,Key.Escape);
                    await Wait(()=>pinEditor==null && IsEnabled,"close comparison export");
                    int prompts=0;
                    bool match=false;
                    TestPrintConfirmation=(owner,frame,plan)=>
                    {
                        prompts++;
                        match=owner==this && plan==null && frame.GetPixelSpan().SequenceEqual(sheet.GetPixelSpan());
                        return false;
                    };
                    Send(this,Key.P,command);
                    await Wait(()=>!preparingPrint && prompts==1,"print confirmation");
                    Check(match && !printBusy && comparisonView!=null && app.Windows.All(w=>w.Title!="打印预览"),
                        "F03-23 direct print uses the complete export sheet and cancellation keeps the comparison");
                }
            }
            if(cases.Contains("preview"))
            {
                var longImage=Canvas(540,1440,SKColors.Red);
                using(var dc=new SKCanvas(longImage))
                using(var blue=new SKPaint { Color=SKColors.Blue }) dc.DrawRect(new SKRect(0,720,540,1440),blue);
                SetSource(longImage);
                await Wait(()=>Save.IsEnabled && pendingPreview.IsCompleted,"print draft ready");
                TestPrintConfirmation=(_,_,_)=>throw new IOException("Unexpected native print request");
                Send(this,Key.P,command|KeyModifiers.Shift);
                Window? Dialog()=>app.Windows.SingleOrDefault(w=>w.Title=="打印预览" && w.IsVisible);
                await Wait(()=>Dialog()!=null,"open print preview");
                var dialog=Dialog()!;
                dialog.UpdateLayout();
                IEnumerable<T> Children<T>() where T:Control=>dialog.GetVisualDescendants().OfType<T>();
                ComboBox Selector(string first)=>Children<ComboBox>().Single(c=>c.ItemsSource?.Cast<string>().First()==first);
                Button ButtonFor(string label)=>Children<Button>().Single(b=>b.Content as string==label);
                var paper=Selector("A4");
                var mode=Selector("单页适应");
                paper.SelectedIndex=1;
                mode.SelectedIndex=1;
                var previous=ButtonFor("上一页");
                var next=ButtonFor("下一页");
                void Page(bool last)
                {
                    var bitmap=(Bitmap)Children<Image>().Single(i=>i.Source is Bitmap).Source!;
                    using var sample=CopyBitmapPixels(bitmap);
                    var color=last?SKColors.Blue:SKColors.Red;
                    Check(sample.Width==612 && sample.Height==792 && previous.IsEnabled==last && next.IsEnabled!=last &&
                        sample.GetPixel(35,75)==SKColors.White && sample.GetPixel(36,75)==color && sample.GetPixel(575,755)==color &&
                        sample.GetPixel(576,755)==SKColors.White && sample.GetPixel(60,35)==SKColors.White &&
                        sample.GetPixel(60,36)==color && sample.GetPixel(60,756)==SKColors.White,
                        "F03-24 visible Letter "+(last?"last":"first")+" page 36pt on four sides, exact color");
                }
                Page(false);
                Send(dialog,Key.PageDown);
                Page(true);
                Click(previous);
                Check(!previous.IsEnabled && next.IsEnabled,"F03-24 back button returns from last page");
                Click(next);
                Send(dialog,Key.PageUp);
                Check(!previous.IsEnabled && next.IsEnabled,"F03-24 PageUp and Next work");
                await Snap(dialog,"print-preview");
                var output=ButtonFor("保存为 PDF…");
                Click(output);
                Check(dialog.IsVisible && output.IsEffectivelyEnabled,"F03-24 cancelled file selection preserves settings");
                testPrintPdfPath=Path.Combine(Root,"letter.pdf");
                Click(output);
                await Wait(()=>File.Exists(testPrintPdfPath) && !dialog.IsVisible && !preparingPrint,"export print PDF");
                Check(IsVisible && source==longImage && IsEnabled,"F03-24 returns to the unchanged workbench");
            }
        }
        finally
        {
            testCaptureOutput=null;
            TestPrintConfirmation=null;
            testPrintPdfPath=null;
        }
    }
}
