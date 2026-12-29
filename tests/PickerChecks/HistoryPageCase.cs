#if CLASSIC_NATIVE
using System.Diagnostics;
using Assembly = System.Reflection.Assembly;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FlyPin.Core;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckHistoryPage(IClassicDesktopStyleApplicationLifetime app)
    {
        string data=Portable.Data;
        if (data!=Path.Combine(Root,"env","data") || canReactivate || tray!=null || IsVisible ||
            Directory.EnumerateFileSystemEntries(data).Any())
            throw new IOException("A fresh and isolated history profile is required");
        string[] all=["roundtrip","draft","pin","save","ask","settings"];
        string[] routes=Environment.GetEnvironmentVariable("FLYPIN_HISTORY_PAGE")?.Split(',') ?? all;
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(28));
        var token=deadline.Token;
        if (routes is ["settings-reader"])
        {
            if (Path.GetFileName(Root)!="history-reread") throw new IOException("Unexpected reader root");
            await HistoryCapUI(app,Directory.GetParent(Root)!.FullName,true,token);
            return;
        }
        // The three simultaneous drafts are a separate incremental case.
        if (routes.Length==0 || routes.Except(all.Append("combined")).Any()) throw new IOException("Unknown history page case");
        async Task Wait(Func<bool> result,string label)
        {
            for(int n=0;n<240 && !result();n++) await Task.Delay(18,token);
            if (!result()) throw new IOException(label+" "+Message.Text+" "+string.Join(",",
                app.Windows.Where(w=>w.IsVisible).Select(w=>w.Title)));
        }
        foreach(var route in routes)
        {
            Portable.Data=Directory.CreateDirectory(Path.Combine(Root,route,"env","data")).FullName;
            try
            {
                if (route=="settings")
                {
                    await HistoryCapUI(app,Root,false,token);
                    await ReopenHistoryCaps(token);
                    continue;
                }
                if (route=="ask" && LanguageService.Vision!=null)
                    throw new IOException("The history question fixture requires an offline profile");
                string folder=Path.Combine(Portable.Data,"history");
                List<LegacyReview> Files()=>LegacyReview.Scan(folder,token).Item1.ToList();
                static SKBitmap Solid(int w,int h,SKColor color)
                {
                    var pixels=new SKBitmap(w,h,SKColorType.Bgra8888,SKAlphaType.Premul);
                    pixels.Erase(color);
                    return pixels;
                }
                using var earlier=Solid(420,228,SKColors.AliceBlue);
                using var recent=Solid(508,264,SKColors.LemonChiffon);
                bool output=route is "draft" or "combined";
                bool two=output || route=="roundtrip";
                if (two)
                {
                    await LegacyReview.Archive(Portable.Data,earlier,null,token,note:"较早的一张");
                    await Task.Delay(24,token);
                }
                PinMark[] initial=two ? [] : [new(PinTool.Cover,0xff000000,4,[new(48,42),new(120,84)])];
                await LegacyReview.Archive(Portable.Data,recent,null,token,initial,"最近的一张");
                var originals=Files().ToDictionary(f=>f.Path,f=>File.ReadAllBytes(f.Path));
                int reads=0;
                var copies=new List<byte[]>();
                testCaptureTray=true;
                testCaptureSource=(_,cancel)=>
                {
                    cancel.ThrowIfCancellationRequested();
                    reads++;
                    return Task.FromResult<SKBitmap?>(Solid(1200,800,SKColors.DarkSlateBlue));
                };
                testCaptureOutput=png=>{ copies.Add(png); return Task.CompletedTask; };
                ActivateDesktop(DesktopAction.Capture);
                Window? Picker()=>app.Windows.FirstOrDefault(w=>w.IsVisible && w.Title=="选择截图区域");
                await Wait(()=>Picker()?.ClientSize.Width>350,"waiting for history picker");
                var host=Picker()!;
                await RegionPicker.ExerciseHistoryPages(host,route,token);
                if (output)
                {
                    await Wait(()=>!capturing && copies.Count>0,"edited history copy");
                    var created=Files().Single(f=>!originals.ContainsKey(f.Path));
                    var content=created.WorkbenchData();
                    using var original=SKBitmap.Decode(content.Seed.Baseline);
                    using var sent=SKBitmap.Decode(copies.Single());
                    Check(created.Note=="最近的一张" && content.Marks is [{Tool:PinTool.Text,Label.Text:"First draft"}] &&
                        original.Pixels.SequenceEqual(recent.Pixels) && sent.Width==recent.Width && sent.Height==recent.Height &&
                        !sent.Pixels.SequenceEqual(recent.Pixels),(route=="combined"?"F01-31":"F05-02")+
                        " only the selected edited page is archived; raw image, text, note and visible copy");
                    if (route=="combined")
                    {
                        using var expected=EditorInkRenderer.Render(original,content.Marks);
                        Check(originals.Count==2 && expected.Pixels.SequenceEqual(sent.Pixels),
                            "F01-31 emitted pixels contain exactly the selected draft, no desktop arrow or older text");
                    }
                }
                else if (route=="pin")
                {
                    await Wait(()=>pins.Count==1 && pins[0].IsVisible,"history pin");
                    var pin=pins[0];
                    using var shown=SKBitmap.Decode(pin.Png());
                    using var raw=SKBitmap.Decode(pin.Png(true));
                    Check(shown.Width==508 && shown.Height==264 && shown.GetPixel(72,55)==SKColors.Black &&
                        raw.GetPixel(72,55)==SKColors.LemonChiffon,"F05-02 pin receives page pixels and editable cover separately");
                    pin.ExitSession(false);
                }
                else if (route=="save")
                {
                    await Wait(()=>pinEditor is {IsVisible:true} && pinEditor.Save.IsEnabled,"history save dialog");
                    var dialog=pinEditor!;
                    var path=Path.Combine(Root,"history-export.png");
                    dialog.Folder.Text=Root;
                    dialog.Stem.Text="history-export";
                    dialog.Format.SelectedIndex=0;
                    await dialog.pendingPreview.WaitAsync(token);
                    dialog.Save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await Wait(()=>pinEditor==null && File.Exists(path),"history save completed");
                    using var png=SKBitmap.Decode(path);
                    Check(png.Width==508 && png.Height==264 && png.GetPixel(72,55)==SKColors.Black &&
                        png.GetPixel(2,2)==SKColors.LemonChiffon,"F05-02 explicit save contains only the overlaid image");
                }
                else if (route=="ask")
                {
                    await Wait(()=>questions is { IsVisible:true },"history question");
                    using var attachment=questions!.UnsentHistoryPage();
                    Check(attachment.Width==508 && attachment.Height==264 &&
                        attachment.GetPixel(72,55)==SKColors.Black && attachment.GetPixel(2,2)==SKColors.LemonChiffon,
                        "F05-02 question keeps the visible annotated page offline, no provider or request");
                    questions.Close();
                }
                await Wait(()=>!capturing && !host.IsVisible,"end history");
                Check(reads==1 && !IsVisible && source==null && copies.Count==(output?1:0) &&
                    originals.All(e=>File.ReadAllBytes(e.Key).SequenceEqual(e.Value)) &&
                    Files().Count==originals.Count+(output?1:0),
                    (route=="combined"?"F01-31 ":"F05-01/02 ")+route+
                    " retains byte-identical originals, no recapture or duplicate history");
            }
            finally
            {
                pendingSelection?.Cancel();
                testCaptureSource=null;
                testCaptureOutput=null;
                testCaptureTray=null;
                Portable.Data=data;
            }
        }
    }

    // Reopen the four snapshots in a separate instance of the test assembly,
    // never the installed application. It inherits the isolated test desktop.
    private static async Task ReopenHistoryCaps(CancellationToken token)
    {
        var entry=Assembly.GetEntryAssembly()!;
        if (entry.EntryPoint?.DeclaringType!=typeof(ClassicDesktopCheck))
            throw new IOException("Not the isolated entry point");
        var start=new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute=false, CreateNoWindow=true };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(entry.Location);
        string next=Path.Combine(Root,"history-reread");
        start.ArgumentList.Add(next);
        start.Environment["FLYPIN_HISTORY_PAGE"]="settings-reader";
        start.Environment["FLYPIN_CHECK_INCREMENT"]="history-page";
        using var process=Process.Start(start) ?? throw new IOException("Failed to launch the history reader");
        try
        {
            await process.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(8),token);
            string detail=Path.Combine(next,"error.txt");
            if (process.ExitCode!=0)
                throw new IOException(File.Exists(detail)?File.ReadAllText(detail):"History reader exit "+process.ExitCode);
            var log=File.ReadAllLines(Path.Combine(next,"checks.txt"));
            Check(log.Count(line=>line.StartsWith("F05-05 reopened "))==4 && log.Last()=="PASS" &&
                process.HasExited && process.Id!=Environment.ProcessId,
                "F05-05 independent process read all four settings states and exited");
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill();
                await process.WaitForExitAsync();
            }
        }
    }

    private async Task HistoryCapUI(IClassicDesktopStyleApplicationLifetime app,string owner,bool reading,CancellationToken token)
    {
        (int Images,int Areas)[] pairs=[(0,1),(1,99999),(99999,100),(100,0)];
        int previousImages=100,previousAreas=100;
        foreach(var pair in pairs)
        {
            string folder=Path.Combine(owner,"cap-states",pair.Images+"-"+pair.Areas);
            void Snapshot()
            {
                foreach(bool regions in new[]{false,true})
                {
                    string name=HistoryLimits.LimitFile(regions);
                    string file=Path.Combine(Portable.Data,name), sample=Path.Combine(folder,name);
                    if (reading) File.Copy(sample,file,true);
                    else File.Copy(file,sample);
                }
            }
            if (reading) Snapshot();
            ShowPreferences();
            ClassicPreferences? Dialog()=>app.Windows.OfType<ClassicPreferences>().SingleOrDefault(d=>d.IsVisible);
            for(int n=0;n<90 && Dialog()==null;n++) await Task.Delay(16,token);
            var dialog=Dialog() ?? throw new IOException("Missing settings "+Message.Text);
            var navigation=dialog.Navigation.Children.OfType<Button>().Single(b=>b.Content as string=="截图");
            navigation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            dialog.UpdateLayout();
            NumericUpDown Input(string label)=>dialog.Rows.GetVisualDescendants().OfType<NumericUpDown>()
                .Single(x=>AutomationProperties.GetName(x)==label);
            var content=Input("历史截图数量（0 关闭）");
            var areas=Input("历史选区数量（0 关闭）");
            Check(dialog.Heading.Text=="截图" && content.Minimum==0 && content.Maximum==99999 &&
                areas.Minimum==0 && areas.Maximum==99999 && content.Value==(reading?pair.Images:previousImages) &&
                areas.Value==(reading?pair.Areas:previousAreas),
                $"F05-05 {(reading?"reopened":"settings")} {content.Value} / {areas.Value} at Settings > Screenshot");
            if (!reading)
            {
                content.Value=pair.Images;
                Check(areas.Value==previousAreas,"F05-05 content value does not change coordinate field");
                areas.Value=pair.Areas;
                Check(content.Value==pair.Images,"F05-05 coordinate value does not change content field");
            }
            (reading ? dialog.DismissButton : dialog.ApplyButton).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for(int n=0;n<120 && dialog.IsVisible;n++) await Task.Delay(16,token);
            if (dialog.IsVisible) throw new IOException("Settings did not close: "+dialog.Feedback.Text);
            await Task.Delay(35,token);
            if (!reading)
            {
                Directory.CreateDirectory(folder);
                Snapshot();
            }
            previousImages=pair.Images;
            previousAreas=pair.Areas;
        }
    }
}

public partial class QuestionWindow
{
    internal SKBitmap UnsentHistoryPage()
    {
        if (connection!=null || running!=null || !queue.Single().Capture) throw new IOException("Expected an offline capture");
        var tile=queue.Single().Images.Single().Data.Tiles.Single();
        return SKBitmap.Decode(tile.Blocks.SelectMany(x=>x).ToArray());
    }
}

internal sealed partial class RegionPicker
{
    internal static async Task ExerciseHistoryPages(Window host,string route,CancellationToken token)
    {
        RegionPicker? Current()=>host.GetVisualDescendants().OfType<RegionPicker>().SingleOrDefault();
        async Task Wait(Func<bool> result,string label)
        {
            for(int n=0;n<230 && !result();n++) await Task.Delay(16,token);
            if (!result()) throw new IOException(route+" "+label+" "+Current()?.layerWarning+" "+host.Title);
        }
        await Wait(()=>Current()?.Bounds.Width>350,"first screenshot");
        var root=Current()!;
        var frame=root.image;
        using var pointer=new Pointer(873,PointerType.Mouse,true);
        void Drag(RegionPicker picker,int x,int y,int? endX=null,int endY=0)
        {
            var top=picker.GetPresentationSource()?.RootVisual ?? throw new IOException("No picker surface");
            var area=picker.ContentRect();
            Point At(int u,int v)=>picker.TranslatePoint(new Point(area.X+area.Width*u/picker.selectionSize.Width,
                area.Y+area.Height*v/picker.selectionSize.Height),top) ?? throw new IOException("No input transform");
            var a=At(x,y);
            picker.RaiseEvent(new PointerPressedEventArgs(picker,pointer,top,a,1,
                new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),0,1));
            if (endX==null) return;
            var b=At(endX.Value,endY);
            picker.RaiseEvent(new PointerEventArgs(PointerMovedEvent,picker,pointer,top,b,2,
                new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.Other),0));
            picker.RaiseEvent(new PointerReleasedEventArgs(picker,pointer,top,b,3,
                new(0,PointerUpdateKind.LeftButtonReleased),0,MouseButton.Left));
        }
        static void Click(Button button)
        {
            if(!button.IsEnabled) throw new IOException("Disabled button "+button.Name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        static void Press(RegionPicker picker,Key key)=>picker.RaiseEvent(new KeyEventArgs {
            Key=key,RoutedEvent=KeyDownEvent });
        Button Nav(string name)=>host.GetVisualDescendants().OfType<Button>().Single(b=>b.Name==name);
        async Task<RegionPicker> Page(int index)
        {
            var dimensions=index==1 ? new PixelSize(508,264) : new PixelSize(420,228);
            await Wait(()=>Current() is { Browsing:true,browser.Busy:false,Bounds.Width:>100 } now &&
                now.selectionSize==dimensions,"page "+index);
            host.UpdateLayout();
            var page=Current()!;
            if (route=="roundtrip")
            {
                var title=host.GetVisualDescendants().OfType<TextBlock>().Single(t=>t.Name=="historyCaption");
                var panel=host.GetVisualDescendants().OfType<Border>().Single(b=>b.Name=="historyPage");
                Check(title.Text==$"截图历史　{index} / 2　　{dimensions.Width} × {dimensions.Height} px" &&
                    panel.Bounds.Height==44 && panel.GetVisualDescendants().OfType<AuroraSky>().Any() &&
                    Nav("older").IsEnabled==(index==1) && Nav("newer").Content as string==(index==1?"当前画面　.":"较新　.") &&
                    Nav("return").Content as string=="返回选区" && page.recalled==new PixelRect(dimensions),
                    $"F05-01 history {index}/2, native dimensions, sky header and correct navigation limits");
            }
            return page;
        }
        async Task Write(RegionPicker page,string text)
        {
            page.InkChoices().OfType<MenuItem>().Single(m=>m.Header as string=="文字")
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Drag(page,64,62);
            await Wait(()=>page.textEntry!=null && TopLevel.GetTopLevel(page.textEntry) is Window {IsVisible:true},
                "text entry");
            var prompt=(Window)TopLevel.GetTopLevel(page.textEntry!)!;
            page.textEntry!.Text=text;
            Click(prompt.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string=="确定"));
            await Wait(()=>page.textEntry==null && page.ink?.Marks.Length==1,"text committed");
        }
        void Action(RegionPicker page,RegionAction command)=>Click(page.toolButtons[command]);
        bool combined=route=="combined";
        PinMark[]? desktopDraft=null;
        var box=new PixelRect(230,195,560,270);
        if (route=="roundtrip" || combined)
        {
            Drag(root,230,195,790,465);
            host.UpdateLayout();
            Action(root,RegionAction.Arrow);
            Drag(root,300,316,671,316);
            desktopDraft=root.ink!.Marks;
            Check(root.recalled==box && desktopDraft is [{Tool:PinTool.Arrow}],
                (combined?"F01-31":"F05-01")+" new selection and arrow");
        }
        if (route=="roundtrip")
        {
            Press(root,Key.OemComma);
            await Page(1);
            Click(Nav("older"));
            var previous=await Page(2);
            await Snap(host,"history-page");
            Press(previous,Key.OemPeriod);
            await Page(1);
            Click(Nav("return"));
            await Wait(()=>Current()==root && !root.Browsing && root.Bounds.Width>350,"return to selection");
            Check(root.image==frame && root.recalled==box && root.ink!.Marks==desktopDraft && root.inkMode &&
                root.ink.Tool==PinTool.Arrow && root.Child?.IsVisible==true,"F05-01 frame, selection, active tool and exact arrow survive return");
            await Snap(host,"selection-after-history");
            host.Close();
            return;
        }
        Press(root,Key.OemComma);
        var recent=await Page(1);
        if(route=="draft" || combined)
        {
            string id=combined?"F01-31":"F05-02";
            await Write(recent,"First draft");
            Press(recent,Key.OemComma);
            var older=await Page(2);
            await Write(older,"Second draft");
            Click(Nav("newer"));
            recent=await Page(1);
            Check(recent.ink!.Marks is [{Label.Text:"First draft"}],id+" recent page draft retained");
            Press(recent,Key.OemPeriod);
            if (combined)
            {
                await Wait(()=>Current()==root && !root.Browsing && root.Bounds.Width>350,"return to marked frame");
                Check(root.image==frame && root.recalled==box && root.ink?.Marks==desktopDraft &&
                    root.inkMode && root.ink?.Tool==PinTool.Arrow && root.Child?.IsVisible==true,
                    "F01-31 original frame, rectangle and same arrow still present after editing both history pages");
            }
            else await Wait(()=>Current()==root && root.recalled==null,"return to unselected frame");
            Press(root,Key.OemComma);
            recent=await Page(1);
            Press(recent,Key.OemComma);
            older=await Page(2);
            Check(older.ink!.Marks is [{Label.Text:"Second draft"}],id+" earlier draft survives return to current desktop");
            Press(older,Key.OemPeriod);
            recent=await Page(1);
            Check(recent.ink!.Marks is [{Label.Text:"First draft"}],id+" no cross-page text leak");
            Action(recent,RegionAction.Copy);
        }
        else Action(recent,route switch { "save"=>RegionAction.Save,"pin"=>RegionAction.Pin,"ask"=>RegionAction.Ask,
            _=>throw new IOException("No output route") });
    }
}
#endif
