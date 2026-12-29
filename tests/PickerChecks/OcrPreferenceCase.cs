#if CLASSIC_NATIVE
using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FlyPin.Core;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;
using static FlyPin.Desktop.TextFixtures;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckOcrPreference(IClassicDesktopStyleApplicationLifetime app)
    {
        string home=Portable.Data;
        if (home!=Path.Combine(Root,"env","data") || Directory.EnumerateFileSystemEntries(home).Any() ||
            canReactivate || tray!=null || registered.Count!=0 || IsVisible || source!=null ||
            OcrWindow.pinReadFixture!=null || OcrWindow.previewTransferFixture!=null || scrollRecognitionFixture!=null)
            throw new IOException("Fresh isolated OCR profile required");
        string[] all=["restart","legacy","long-review","long-direct","long-failure"];
        var routes=Environment.GetEnvironmentVariable("FLYPIN_OCR_PREFERENCE")?.Split(',') ?? all;
        bool reader=routes is ["restart-reader"];
        if (reader ? Path.GetFileName(Root)!="ocr-reread" : routes.Except(all).Any())
            throw new IOException("Unknown OCR preference case");
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(29));
        foreach(string route in routes)
        {
            var token=deadline.Token;
            var board=new Board();
            OcrWindow.previewTransferFixture=board.Adapter;
            try
            {
                if (reader)
                {
                    // Same saved preference from the isolated first process.
                    // The child edits only its own fresh copy.
                    var file=ProfilePreferences.OcrCopyFile;
                    File.Copy(Path.Combine(Directory.GetParent(Root)!.FullName,"restart","env","data",file),
                        Path.Combine(home,file));
                    if (ShouldPreviewSelectionText) throw new IOException("Opt-in not restored after restart");
                    using var sample=ScrollPattern(false,0,50,120);
                    const string result="重启后的一次识字";
                    await DeliverSelectionText(sample,null,board.Adapter,(_,_)=>Task.FromResult(result));
                    Check(board.Value==result && board.Sets==1 && board.Gets==1 &&
                        !app.Windows.OfType<OcrWindow>().Any(w=>w.IsVisible),
                        "F07-04 cold reader uses saved opt-in for one verified delivery without a dialog");
                    await DisableOcrPreference(app,true);
                    Check(ShouldPreviewSelectionText && File.ReadAllText(Path.Combine(home,file))=="0",
                        "F07-04 settings restored proofread mode after restart");
                    continue;
                }
                Portable.Data=Directory.CreateDirectory(Path.Combine(Root,route,"env","data")).FullName;
                if (route=="restart")
                {
                    if (!ShouldPreviewSelectionText) throw new IOException("Unexpected direct copy on fresh profile");
                    // The selection-to-preview route is covered separately. Start
                    // with the recognized text ready to commit the preference.
                    using var sample=ScrollPattern(false,0,50,120);
                    var dialog=new OcrWindow(SKImage.FromBitmap(sample),0,fromSelection:true,
                        recovered:"确认后记住复制",problem:"识别文字 · 可编辑") {TextTransfer=board.Adapter};
                    dialog.Show();
                    try
                    {
                        var controls=dialog.GetVisualDescendants().ToArray();
                        var option=controls.OfType<CheckBox>().Single(c=>c.Name=="ocrDirectNext");
                        var copy=controls.OfType<Button>().Single(c=>c.Name=="copyOcr");
                        if (option.IsChecked==true) throw new IOException("Opt-in selected by default");
                        option.IsChecked=true;
                        if (!ShouldPreviewSelectionText) throw new IOException("Opt-in persisted before verified transfer");
                        Press(copy);
                        await UntilText(()=>board.Gets==1 && !ShouldPreviewSelectionText,"checked OCR opt-in");
                        Check(dialog.IsVisible && board.Sets==1 && board.Value=="确认后记住复制",
                            "F07-04 checked preference commits after verified copy");
                    }
                    finally { dialog.Close(); }
                    await RestartOcrCheck(token);
                }
                else if (route=="legacy")
                {
                    const string xml="<Preferences><OcrDirectCopy>true</OcrDirectCopy></Preferences>";
                    var settings=Path.Combine(Portable.Data,"settings.xml");
                    File.WriteAllText(settings,xml);
                    await DisableOcrPreference(app,false);
                    Check(!ShouldPreviewSelectionText && !File.Exists(Path.Combine(Portable.Data,ProfilePreferences.OcrCopyFile)),
                        "F07-04 cancelled draft keeps 1.0.1 XML opt-in intact");
                    await DisableOcrPreference(app,true);
                    Check(ShouldPreviewSelectionText && File.ReadAllText(settings)==xml &&
                        File.ReadAllText(Path.Combine(Portable.Data,ProfilePreferences.OcrCopyFile))=="0",
                        "F07-04 applied explicit off overrides legacy on without changing the original settings");
                }
                else await CheckLongRecognition(app,route,board,token);
            }
            finally
            {
                Portable.Data=home;
                OcrWindow.pinReadFixture=null;
                OcrWindow.previewTransferFixture=null;
            }
        }
    }

    private async Task DisableOcrPreference(IClassicDesktopStyleApplicationLifetime app,bool apply)
    {
        ShowPreferences();
        ClassicPreferences? Dialog()=>app.Windows.OfType<ClassicPreferences>().SingleOrDefault(d=>d.IsVisible);
        await UntilText(()=>Dialog()!=null,"settings dialog "+Message.Text);
        var dialog=Dialog()!;
        Press(dialog.Navigation.Children.OfType<Button>().Single(b=>b.Content as string=="截图"));
        dialog.UpdateLayout();
        var option=dialog.Rows.GetVisualDescendants().OfType<ToggleButton>()
            .Single(b=>AutomationProperties.GetName(b)=="识字后直接复制");
        if (option.IsChecked!=true || !option.IsEffectivelyEnabled) throw new IOException("Expected enabled OCR preference");
        option.IsChecked=false;
        option.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (ShouldPreviewSelectionText) throw new IOException("Unapplied OCR draft changed the active preference");
        Press(apply ? dialog.ApplyButton : dialog.DismissButton);
        await UntilText(()=>!dialog.IsVisible,"closing OCR settings "+dialog.Feedback.Text);
        await Task.Delay(40);
    }

    private static async Task RestartOcrCheck(CancellationToken token)
    {
        var entry=System.Reflection.Assembly.GetEntryAssembly()!;
        if (entry.EntryPoint?.DeclaringType!=typeof(ClassicDesktopCheck)) throw new IOException("Unexpected app entry point");
        var start=new ProcessStartInfo(Environment.ProcessPath!) {UseShellExecute=false,CreateNoWindow=true};
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(entry.Location);
        var next=Path.Combine(Root,"ocr-reread");
        start.ArgumentList.Add(next);
        start.Environment["FLYPIN_CHECK_INCREMENT"]="ocr-preference";
        start.Environment["FLYPIN_OCR_PREFERENCE"]="restart-reader";
        using var reader=Process.Start(start) ?? throw new IOException("Cannot start isolated OCR reader");
        try
        {
            await reader.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(9),token);
            string error=Path.Combine(next,"error.txt");
            if (reader.ExitCode!=0) throw new IOException(File.Exists(error)?File.ReadAllText(error):"Reader exit "+reader.ExitCode);
            var report=File.ReadAllLines(Path.Combine(next,"checks.txt"));
            Check(reader.Id!=Environment.ProcessId && report.Length==3 && report.Last()=="PASS",
                "F07-04 new process verified direct copy and disabled it through Settings > Screenshot, then exited");
        }
        finally
        {
            if (!reader.HasExited) { reader.Kill(); await reader.WaitForExitAsync(); }
        }
    }

    private async Task CheckLongRecognition(IClassicDesktopStyleApplicationLifetime app,string route,Board board,
        CancellationToken token)
    {
        void Trace(string step)=>File.AppendAllText(Path.Combine(Root,"steps.txt"),
            $"{DateTime.UtcNow:HH:mm:ss.fff} {route} {step}\n");
        Trace("start");
        bool direct=route!="long-review", failure=route=="long-failure";
        if (direct) OcrCopyPreference.Write(Portable.Data,true);
        new LongCaptureSettings(LongIncludeCursor:false).Store(Portable.Data);
        using var first=ScrollPattern(false,0);
        var session=new ScrollSession(first,false);
        for (int row=40;row<=480;row+=40)
        {
            using var more=ScrollPattern(false,row);
            if (session.Append(more)!=40) throw new IOException("Could not stage long OCR input");
        }
        using var expected=ScrollPattern(false,0,641);
        int calls=0;
        const string words="长图第一段\n第二段 123";
        var read=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        OcrWindow.pinReadFixture=(image,turns,cancel)=>
        {
            Trace("reading "+image.Width+"x"+image.Height);
            using var part=SKBitmap.FromImage(image);
            if (turns!=0 || !SameScrollPixels(part,expected)) throw new IOException("Invalid OCR pixels");
            calls++;
            return calls==1 ? read.Task.WaitAsync(cancel) : Task.FromResult(words);
        };
        var region=new PixelRect(90,90,96,161);
        var area=new PixelRect(0,0,1200,750);
        using var request=CancellationTokenSource.CreateLinkedTokenSource(token);
        Task<SKBitmap?> Frame(CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            return Task.FromResult<SKBitmap?>(ScrollPattern(false,480));
        }
        Trace("launch");
        var operation=ScrollToolbar.RunSession(session,area,region,area.Size,1,false,null,null,request.Token,Frame,
            virtualWheel:()=>new StateWheel(()=>throw new IOException("Unexpected wheel")));
        var bar=app.Windows.Single(w=>w.Title=="FlyPin 滚动截图");
        try
        {
            var button=bar.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="ocrLong");
            await UntilText(()=>button.IsEffectivelyEnabled && bar.IsVisible,"starting long recognition");
            bar.Activate();
            button.Focus();
            await UntilText(()=>button.IsKeyboardFocusWithin,"long OCR activation");
            Trace("focus ready");
            Press(button);
            OcrWindow? Dialog()=>app.Windows.OfType<OcrWindow>().SingleOrDefault(w=>w.Owner==bar && w.IsVisible);
            await UntilText(()=>Dialog()!=null && calls==1,"long image recognition dialog");
            var dialog=Dialog()!;
            Trace("dialog");
            if (failure) read.SetException(new IOException("长图测试读取失败"));
            else read.SetResult(words);
            await dialog.Reading.WaitAsync(TimeSpan.FromSeconds(3),token);
            Trace("recognized "+dialog.Notice);
            if (!direct)
            {
                await dialog.CheckLongEditor(words,board,false);
                Trace("review ready");
                await Snap(dialog,"long-ocr");
                dialog.Close();
            }
            else if (failure) await dialog.CheckLongEditor(words,board,true);
            await UntilText(()=>!dialog.IsVisible && button.IsEnabled && button.IsKeyboardFocusWithin,
                "back to long recognition button after "+route);
            Trace("returned");
            using var retained=session.Finish();
            Check(!operation.IsCompleted && !IsVisible && bar.IsVisible && !bar.OwnedWindows.Any(w=>w.IsVisible) &&
                SameScrollPixels(retained,expected) && calls==(failure?2:1) && board.Gets==(failure?2:1) &&
                board.Sets==board.Gets && (failure || !direct || board.Value.ReplaceLineEndings("\n")==words),
                "F07-11 "+route+" exact stitch, checked delivery, original toolbar and focus");
            bar.RaiseEvent(new KeyEventArgs {RoutedEvent=KeyDownEvent,Key=Key.Escape});
            using var end=await operation.WaitAsync(TimeSpan.FromSeconds(3),token);
            Trace("done");
        }
        finally
        {
            // Revoking the stream deliberately keeps the result available;
            // close the test's own windows to end the loop after a failed check.
            read.TrySetCanceled();
            foreach (var pending in bar.OwnedWindows.OfType<OcrWindow>().Where(w=>w.IsVisible).ToArray()) pending.Close();
            if (!operation.IsCompleted) bar.Close();
            request.Cancel();
            if (!operation.IsCompleted) await operation.WaitAsync(TimeSpan.FromSeconds(2));
        }
    }
}

internal sealed partial class OcrWindow
{
    internal async Task CheckLongEditor(string text,Board board,bool failure)
    {
        UpdateLayout();
        var panel=(Grid)editor.Parent!;
        var preview=panel.Children.OfType<Image>().Single();
        if (failure)
        {
            Check(IsVisible && copyLong && retryOcr.IsVisible && Notice.Contains("长图测试读取失败") &&
                board.Sets==0 && preview.Source!=null,"F07-11 failed recognition keeps original image and retry button");
            board.Replace=true;
            Press(retryOcr);
            await Reading.WaitAsync(TimeSpan.FromSeconds(3));
            Check(IsVisible && retryOcr.IsVisible==false && board.Sets==1 && board.Gets==1 &&
                Notice.Contains("已变化") && Result.ReplaceLineEndings("\n")==text,
                "F07-11 failed automatic verification leaves recognized result available for correction");
            board.Replace=false;
        }
        else
        {
            Check(IsVisible && !copyLong && board.Sets==0 && Result.ReplaceLineEndings("\n")==text &&
                Math.Abs(Width-790)<1 && Math.Abs(Height-471)<1 && preview.Source==comparison && preview.Source!=null &&
                this.GetVisualDescendants().OfType<AuroraSky>().Any(s=>s.IsEffectivelyVisible && Math.Abs(s.Bounds.Height-41)<1.6) &&
                status.IsEffectivelyVisible && status.Text=="图片转文字 · 可编辑" &&
                Grid.GetColumn(preview)==0 && Grid.GetColumn(editor)==1 &&
                panel.ColumnDefinitions[0].Width.Value==42 && panel.ColumnDefinitions[1].Width.Value==58 &&
                preview.Bounds.Width>0 && editor.Bounds.Width>0 && !editor.IsReadOnly,
                $"F06-15/F07-11 long-image 42/58 comparison and editable result, no unrequested copy, {Width}x{Height}, image={preview.Bounds}, editor={editor.Bounds}");
        }
        editor.Text="已校对长图 123";
        editor.SelectionStart=editor.SelectionEnd=0;
        Press(copy);
        await UntilText(()=>!copying && IsVisible!=failure,"long OCR copy completion");
        Check(board.Value=="已校对长图 123" && (failure || IsVisible),
            failure ? "F07-11 successful manual retry closes direct mode" :
                "F06-15 normal manual transfer leaves long editor open");
    }
}
#endif
