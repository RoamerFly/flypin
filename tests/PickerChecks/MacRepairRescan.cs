#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // F11-08. Only swap two inert, private samples at the path inspected by
    // the scanner. Neither contains the running test app or executable code.
    // No component installation, signature verification or relaunch is implied.
    internal async Task CheckMacRepairRescan(IClassicDesktopStyleApplicationLifetime app)
    {
        string rid=ProfileTestDesktop.RequireProfileDesktop();
        var part=Environment.GetEnvironmentVariable("FLYPIN_MAC_REPAIR_RESCAN");
        var workspace=Environment.GetEnvironmentVariable("GITHUB_WORKSPACE")!;
        if (!OperatingSystem.IsMacOS() || part is not ("ocr" or "ffmpeg" or "worker") ||
            Root!=Path.Combine(workspace,"artifacts","parity",rid,"mac-repair-"+part) ||
            app.MainWindow!=this || !workbench || IsVisible || canReactivate || tray!=null ||
            source!=null || registered.Count!=0 || capturing || repairFixtureRoot!=null ||
            TestRecordDialog || testCaptureSource!=null || testRepairSelection!=null || testMediaSelection!=null ||
            OcrWindow.pinReadFixture!=null || repairZipPicker!=null || repairLinkTransport!=null ||
            PortableLaunch.Managed || Portable.Data!=Path.Combine(Root,"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Expected an isolated Mac workbench");
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(23));
        var token=deadline.Token;
        string missing=part switch { "ocr"=>DesktopRepairSample.Model,"ffmpeg"=>DesktopRepairSample.Encoder,
            _=>DesktopRepairSample.Worker };
        string resume=part=="ocr" ? "原方向重试" : "继续设置录屏";
        var damaged=new DesktopRepairSample("mac-damaged",missing);
        // Matches(null) checks a complete inventory with nothing omitted.
        var complete=new DesktopRepairSample("mac-complete",null!);
        string AppPath(DesktopRepairSample sample,string name)
        {
            string bundle=Path.Combine(Root,"独立修复 mac-"+name,"FlyPin.app");
            if (sample.Root!=Path.Combine(bundle,"Contents","MacOS") || Path.GetFullPath(bundle)!=bundle ||
                new[]{Root,Path.GetDirectoryName(bundle)!,bundle}.Any(p=>new DirectoryInfo(p).LinkTarget!=null) ||
                AppContext.BaseDirectory.StartsWith(bundle+"/",StringComparison.Ordinal))
                throw new IOException("Unexpected fixture location");
            return bundle;
        }
        string prior=AppPath(damaged,"damaged"), replacement=AppPath(complete,"complete");
        string backup=Path.Combine(Root,"original-damaged.app");
        string oldHash=ProfileFingerprint(prior),newHash=ProfileFingerprint(replacement);
        using var handler=new RepairSource("bundle",[],null);
        int picks=0,reads=0,handed=0;
        string label="F11-08 Mac "+part;
        string folder=Directory.CreateDirectory(Path.Combine(Root,"录制原目录")).FullName;
        var text=new TextBox { Text="旁窗未保存的校对" };
        var other=new Window { Width=270,Height=115,Content=text,Title="独立校对" };
        bool Preserved()=>other.IsVisible && text.Text=="旁窗未保存的校对" &&
            !Directory.EnumerateFileSystemEntries(folder).Any() && registered.Count==0 && picks==0 && handler.Calls==0;
        Task Wait(Func<bool> done,string step)=>InkUndoCase.Until(done,step,token);
        Window? Repair()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="FlyPin 组件检查与修复");
        RecordingOptions? Options()=>app.Windows.OfType<RecordingOptions>().SingleOrDefault(w=>w.IsVisible);
        static bool Has(Window w,string value)=>w.GetVisualDescendants().OfType<TextBlock>()
            .Any(t=>t.IsEffectivelyVisible && t.Text?.Contains(value,StringComparison.Ordinal)==true);
        static Button? ButtonAt(Window? w,string caption)=>w?.GetVisualDescendants().OfType<Button>()
            .SingleOrDefault(b=>b.IsEffectivelyVisible && b.Content as string==caption);
        static bool Ready(Window? w,string caption)=>ButtonAt(w,caption) is { IsEffectivelyEnabled:true,Bounds.Width:>0 };
        static void Click(Window w,string caption)
        {
            if (!Ready(w,caption)) throw new IOException("Unavailable "+caption);
            ButtonAt(w,caption)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        async Task<Window> Rescan()
        {
            await Wait(()=>Repair() is { } w && Ready(w,"重新检查") &&
                Has(w,"检测到 1 个组件缺失或校验不符。"),"identifying "+missing);
            var dialog=Repair()!;
            Check(Has(dialog,"此安装方式需要整体恢复") && Has(dialog,"签名可信的 FlyPin.app") &&
                Has(dialog,rid+".dmg") && ButtonAt(dialog,resume)==null &&
                ButtonAt(dialog,"选择离线 ZIP 修复")==null && ButtonAt(dialog,"从链接修复…")==null &&
                dialog.GetVisualDescendants().OfType<TextBox>().Any(t=>t.IsReadOnly && t.IsEffectivelyVisible &&
                    t.Text?.Contains("缺失或不可读  "+missing)==true) &&
                ProfileFingerprint(prior)==oldHash && damaged.Matches(missing) && Preserved(),
                $"{label} named {missing}, matching full-app guidance, retry unavailable");
            // Model an external replacement, preserving the damaged sample for
            // byte comparison. Never edit an individual file inside a bundle.
            if (Path.Exists(backup) || !complete.Matches()) throw new IOException("Unexpected replacement sample");
            Directory.Move(prior,backup);
            Directory.Move(replacement,prior);
            if (ButtonAt(dialog,resume)!=null) throw new IOException("Ready before an explicit rescan");
            Click(dialog,"重新检查");
            await Wait(()=>Ready(dialog,resume) && Has(dialog,"组件完整。"),"manual rescan and "+resume);
            Check(Repair()==dialog && Options()==null && handed==0 && reads==(part=="ocr"?1:0) &&
                damaged.Matches() && ProfileFingerprint(prior)==newHash && ProfileFingerprint(backup)==oldHash &&
                Preserved(),label+" inert whole-app swap, explicit rescan, ready without auto-start");
            return dialog;
        }
        other.Show();
        repairFixtureRoot=damaged.Root;
        repairLinkTransport=handler;
        repairZipPicker=_=>{ picks++; return null; };
        testCaptureSource=(_,_)=>throw new IOException("No new screen capture allowed");
        try
        {
            if (part=="ocr")
            {
                using var raw=new SKBitmap(93,57);
                raw.Erase(SKColors.CadetBlue);
                var image=SKImage.FromBitmap(raw);
                OcrWindow.pinReadFixture=(input,rotation,cancel)=>
                {
                    cancel.ThrowIfCancellationRequested();
                    if (input!=image || rotation!=3) throw new IOException("OCR original changed");
                    reads++;
                    if (!File.Exists(damaged.PathOf(missing))) throw new IOException("缺少文字识别组件 "+missing);
                    return Task.FromResult("原方向重新识别");
                };
                var ocr=new OcrWindow(image,3,workbenchReview:true);
                try
                {
                    ocr.Show();
                    await Wait(()=>Ready(ocr,"检查与修复组件") && ocr.Notice.Contains(missing),"OCR missing model");
                    Click(ocr,"检查与修复组件");
                    var dialog=await Rescan();
                    if (dialog.Owner!=ocr || !ocr.IsVisible) throw new IOException("Original OCR owner lost");
                    Click(dialog,resume);
                    await Wait(()=>ocr.Reading.IsCompleted && ocr.Result=="原方向重新识别","original OCR retry");
                    Check(reads==2 && ButtonAt(ocr,"检查与修复组件")==null && ocr.IsVisible &&
                        ocr.GetVisualDescendants().OfType<TextBox>().Any(t=>t.Name=="ocrText" && !t.IsReadOnly),
                        label+" injected OCR processor, same image and three quarter turns, editable result");
                }
                finally { ocr.Close(); }
            }
            else
            {
                TestRecordDialog=true;
                Folder.Text=folder;
                var screens=DesktopCapture.Displays(Screens,false).Areas;
                var screen=screens.Single();
                var box=new PixelRect(128,82,318,164);
                using var frame=new SKBitmap(screen.Width,screen.Height);
                frame.Erase(SKColors.SeaGreen);
                testRepairSelection=(input,area,crop)=>
                {
                    if (input!=frame || area!=screen || crop!=box) throw new IOException("Recording selection changed");
                    handed++;
                };
                var pending=CaptureMediaSelection(RegionAction.Record,frame,screen,box,screen,screens,null,token);
                var dialog=await Rescan();
                if (pending.IsCompleted || CurrentFolder!=folder) throw new IOException("Pending recording lost");
                Click(dialog,resume);
                await Wait(()=>Ready(Options(),"取消") || pending.IsCompleted,"return to options");
                if (pending.IsCompleted) await pending;
                var options=Options() ?? throw new IOException("Missing recording options");
                Check(handed==1 && CurrentFolder==folder && Ready(options,"开始录制") && Preserved(),
                    $"{label} original frame, {box} and folder reached recording options once, no worker");
                Click(options,"取消");
                await pending.WaitAsync(token);
            }
            Check(Repair()==null && Options()==null && !capturing && Preserved() &&
                ProfileFingerprint(backup)==oldHash && ProfileFingerprint(prior)==newHash,
                label+" unrelated draft intact, no ZIP, requests, output or mutation of either sample");
        }
        finally
        {
            Options()?.Close(false);
            Repair()?.Close(false);
            other.Close();
            OcrWindow.pinReadFixture=null;
            TestRecordDialog=false;
            testCaptureSource=null;
            testRepairSelection=null;
            repairFixtureRoot=null;
            repairLinkTransport=null;
            repairZipPicker=null;
        }
    }
}
#endif
