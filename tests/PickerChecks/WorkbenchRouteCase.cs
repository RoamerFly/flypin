using System.Net;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // Validate the actual outgoing translation image without allowing any network I/O.
    // Hold the response until the progress window has been inspected or cancelled.
    private sealed class RouteTranslation : HttpMessageHandler
    {
        internal readonly TaskCompletionSource Release=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal volatile bool Ready, Cancelled, Marked;
        internal int Requests;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken stop)
        {
            Interlocked.Increment(ref Requests);
            string body=await request.Content!.ReadAsStringAsync(stop);
            string field=body.Split('&').Single(x=>x.StartsWith("q=",StringComparison.Ordinal));
            using var image=SKBitmap.Decode(Convert.FromBase64String(WebUtility.UrlDecode(field[2..])));
            Marked=IsRouteImage(image);
            Ready=true;
            try { await Release.Task.WaitAsync(stop); }
            catch (OperationCanceledException) { Cancelled=true; throw; }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content=new StringContent(
                """{"errorCode":"0","resRegions":[{"tranContent":"试译结果","boundingBox":"8,8,118,48"}]}""") };
        }
    }

    private static bool IsRouteImage(SKBitmap? frame) => frame is { Width:520, Height:240 } &&
        frame.GetPixel(12,12)==SKColors.AliceBlue && frame.GetPixel(260,120)!=SKColors.AliceBlue;

    internal async Task CheckWorkbenchRoute(IClassicDesktopStyleApplicationLifetime app)
    {
        if (Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") || !workbench || canReactivate ||
            tray!=null || registered.Count!=0 || IsVisible || source!=null || app.MainWindow!=this)
            throw new IOException("Requires detached, empty workbench");
        string[] steps=["workbench","tray-print","desk-print","tray-translate","desk-translate","tray-cancel","desk-cancel",
            "desk-abort","tray-abort"];
        var routes=Environment.GetEnvironmentVariable("FLYPIN_WORKBENCH_ROUTE")?.Split(',') ?? steps;
        if (routes.Except(steps).Any() || routes.Distinct().Count()!=routes.Length)
            throw new IOException("Unknown or repeated workbench route");
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var token=stop.Token;
        var menu=BuildClassicTrayMenu();
        void Tray(string name)
        {
            var item=menu.Items.OfType<NativeMenuItem>().Single(i=>i.Header?.Split(' ')[0]==name);
            if (!item.IsEnabled || !item.IsVisible) throw new IOException("Unavailable tray command "+name);
            typeof(NativeMenuItem).GetMethods(BindingFlags.NonPublic|BindingFlags.Instance)
                .Single(m=>m.Name.EndsWith(".RaiseClicked",StringComparison.Ordinal)).Invoke(item,null);
        }
        void ClickDesk(string name)
        {
            var button=this.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string==name);
            if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled) throw new IOException("Unavailable "+name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        Window? Visible(string title)=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title==title);
        var originalService=LanguageService.Current;
        var fullscreen=translationFullscreen;
        translationFullscreen=()=>false;
        int grabs=0,copies=0;
        testCaptureTray=true;
        testCaptureOutput=_=>{ ++copies; return Task.CompletedTask; };
        testCaptureSource=(_,cancel)=>
        {
            cancel.ThrowIfCancellationRequested();
            ++grabs;
            var frame=new SKBitmap(1200,800,SKColorType.Bgra8888,SKAlphaType.Premul);
            frame.Erase(SKColors.AliceBlue);
            return Task.FromResult<SKBitmap?>(frame);
        };
        try
        {
            foreach(string route in routes)
            {
                async Task Wait(Func<bool> ready,string step)
                {
                    for(int i=0;i<180 && !ready();i++) await Task.Delay(20,token);
                    if (!ready()) throw new IOException(route+" "+step+" / "+Message.Text+" / "+
                        string.Join(", ",app.Windows.Where(w=>w.IsVisible).Select(w=>w.Title)));
                }
                bool edit=route=="workbench", print=route.EndsWith("-print",StringComparison.Ordinal);
                bool abort=route.EndsWith("-abort",StringComparison.Ordinal);
                bool cancel=route.EndsWith("-cancel",StringComparison.Ordinal), desk=edit || route.StartsWith("desk-",StringComparison.Ordinal);
                Hide();
                using var raw=new SKBitmap(190,130,SKColorType.Bgra8888,SKAlphaType.Premul);
                raw.Erase(SKColors.IndianRed);
                PinMark[] layers=[new(PinTool.Cover,0xff000000,2,[new(10,10),new(70,80)])];
                using var view=RegionPicker.RenderSelection(raw,layers);
                LoadSelection(view,raw,layers,null,null);
                workbenchNote!.Text="未保存的工作台备注";
                var document=source;
                var clean=uncropped;
                bool Draft()=>source==document && uncropped==clean && editorMarks==layers &&
                    source!.GetPixel(40,45)==SKColors.Black && uncropped!.GetPixel(40,45)==SKColors.IndianRed &&
                    workbenchNote.Text=="未保存的工作台备注" && !baselineStored;
                bool NoSave()=>pinEditor==null && !app.Windows.OfType<SaveWindow>().Any(w=>w!=this && w.IsVisible);
                var handler=new RouteTranslation();
                using var client=new HttpClient(handler);
                LanguageService.Current=new LanguageService(false,3,"offline","mock") { Transport=client };
                int before=grabs,prints=0;
                bool printed=false;
                TestPrintConfirmation=(owner,image,plan)=>
                {
                    ++prints;
                    printed=owner==this && plan==null && !capturing && !IsVisible && IsRouteImage(image) && NoSave();
                    return false;
                };
                if (desk)
                {
                    Tray("打开工作台");
                    await Wait(()=>IsVisible && IsEnabled && ClientSize.Width>100,"open workbench");
                    UpdateLayout();
                    if (edit) Check(Title=="FlyPin · 截图与复拍" && Owner==null && Draft() && NoSave(),
                        "F10-03 tray opens original workbench with its unsaved image, mark and note");
                    ClickDesk("新截图    F1");
                }
                else Tray("截图");
                RegionPicker? Picker()=>Visible("选择截图区域")?.GetVisualDescendants().OfType<RegionPicker>().SingleOrDefault();
                await Wait(()=>Picker()?.Bounds.Width>100 && Picker()?.Bounds.Height>100,"picker");
                var host=Visible("选择截图区域")!;
                host.UpdateLayout();
                Check(!IsVisible && NoSave() && Draft() && before+1==grabs,"F01-28 "+route+" picker alone, old draft intact");
                Picker()!.SendWorkbenchSelection(host,route);
                await Wait(()=>!capturing && !host.IsVisible,"close picker");
                if (abort)
                {
                    Check(!IsVisible && Draft() && NoSave() && !app.Windows.Any(w=>w.IsVisible),
                        "F01-28 "+route+" abandons the marked selection without showing an editor");
                    Tray("打开工作台");
                    await Wait(()=>IsVisible && IsEnabled && Save.IsEnabled,"reopen original draft");
                    Check(app.Windows.OfType<SaveWindow>().Single(w=>w.IsVisible)==this && Draft() && NoSave() &&
                        prints==0 && copies==0 && handler.Requests==0 && pins.Count==0,
                        "F10-03 "+route+" explicit reopening returns to original image, editable layer and note");
                    continue;
                }
                if (edit)
                {
                    await Wait(()=>IsVisible && IsEnabled && Save.IsEnabled,"return to workbench");
                    UpdateLayout();
                    var incoming=source;
                    var original=uncropped;
                    var marks=editorMarks;
                    Check(NoSave() && incoming!=document && IsRouteImage(incoming) && original?.GetPixel(260,120)==SKColors.AliceBlue &&
                        marks is [{ Tool:PinTool.Arrow }] && string.IsNullOrEmpty(workbenchNote.Text) &&
                        Message.Text?.StartsWith("截图已送到工作台。",StringComparison.Ordinal)==true,
                        "F10-03 Send to workbench alone replaces the draft, clears old note and confirms delivery");
                    workbenchNote.Text="这条新备注也没有保存";
                    ClickDesk("导出图片…");
                    await Wait(()=>pinEditor is { IsVisible:true } page && page.CancelExport.IsEffectivelyEnabled,"owned export");
                    var page=pinEditor!;
                    Check(page!=this && page.Owner==this && page.classicImageSave && page.Title=="保存图片" &&
                        IsRouteImage(page.source) && page.uncropped==null && page.editorMarks.Length==0,
                        "F10-03 export button opens a separate owned save page for the current visible image");
                    page.CancelExport.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await Wait(()=>pinEditor==null && IsVisible && IsEnabled,"cancel export");
                    Check(!page.IsVisible && page.exportedPath==null && NoSave() && source==incoming && uncropped==original &&
                        editorMarks==marks && IsRouteImage(source) && workbenchNote.Text=="这条新备注也没有保存" && !baselineStored,
                        "F10-03 export cancellation returns to the same unsaved new image, mark and note");
                }
                else if (print)
                {
                    await Wait(()=>prints>0 && !printBusy,"print confirmation");
                    Check(prints==1 && printed && Visible("打印预览")==null,"F01-28 "+route+" cancelled one direct print of marked crop with workbench owner");
                }
                else
                {
                    await Wait(()=>handler.Ready && Visible("截图翻译") is {ClientSize.Width:>0, ClientSize.Height:>0},"translation request");
                    var progress=Visible("截图翻译")!;
                    // A 38 DIP window at 125% occupies 47 or 48 physical pixels.
                    bool Fits(double actual,double expected)=>Math.Abs(actual-expected)*progress.RenderScaling<=1;
                    Check(handler.Marked,"F01-28 "+route+" outgoing lossless PNG is the marked 520x240 crop");
                    Check(progress.Owner==null && progress.Topmost && !progress.ShowInTaskbar &&
                        progress.WindowDecorations==WindowDecorations.None &&
                        Fits(progress.ClientSize.Width,180) && Fits(progress.ClientSize.Height,38),
                        $"F01-28 {route} independent translation progress size={progress.ClientSize} scale={progress.RenderScaling} "+
                        $"owner={progress.Owner} topmost={progress.Topmost} taskbar={progress.ShowInTaskbar} decorations={progress.WindowDecorations}");
                    Check(!IsVisible && NoSave() && Draft(),"F01-28 "+route+" progress preserves the hidden draft without opening save");
                    if (cancel)
                    {
                        if (desk) InkUndoCase.KeyPress(progress,Key.Escape);
                        else progress.GetVisualDescendants().OfType<Button>().Single(b=>AutomationProperties.GetName(b)=="取消翻译")
                            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        await Wait(()=>handler.Cancelled && !progress.IsVisible,"cancel provider");
                    }
                    else
                    {
                        handler.Release.SetResult();
                        await Wait(()=>!progress.IsVisible && pins.Count==1 && pins.Single().IsVisible,"translation pin");
                        var pin=pins.Single();
                        Check(pin.SessionOwner==this && pin.Owner==null && pin.Translation=="试译结果" && !IsVisible && NoSave() && Draft(),
                            "F01-28 "+route+" translation delivered to one independent pin, old draft intact");
                        pin.ExitSession(false);
                    }
                }
                Check(copies==0 && prints==(print?1:0) && handler.Requests==(edit || print?0:1) &&
                    NoSave() && pins.Count==0 && (edit || (!IsVisible && Draft() && !app.Windows.Any(w=>w.IsVisible))),
                    "F01-28 "+route+" no stray output, draft loss or unexpected window");
            }
        }
        finally
        {
            pendingSelection?.Cancel();
            pinEditor?.Close();
            Visible("截图翻译")?.Close();
            foreach(var pin in pins.ToArray()) pin.ExitSession(false);
            TestPrintConfirmation=null;
            LanguageService.Current=originalService;
            translationFullscreen=fullscreen;
            testCaptureTray=null;
            testCaptureOutput=null;
            testCaptureSource=null;
        }
    }
}

internal sealed partial class RegionPicker
{
    internal void SendWorkbenchSelection(Window host,string route)
    {
        Point Map(MarkPoint p)
        {
            var area=ContentRect();
            return new(area.X+p.X*area.Width/selectionSize.Width,area.Y+p.Y*area.Height/selectionSize.Height);
        }
        using var mouse=new InkEditInput(this,Map);
        mouse.Drag(240,220,760,460);
        host.UpdateLayout();
        void Tool(RegionAction action)
        {
            var button=toolButtons[action];
            if (!button.IsEffectivelyEnabled || !button.IsEffectivelyVisible) throw new IOException("Unavailable "+action);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        Tool(RegionAction.Arrow);
        mouse.Drag(300,340,700,340);
        if (recalled!=new PixelRect(240,220,520,240) || ink?.Marks is not [{ Tool:PinTool.Arrow }])
            throw new IOException("Invalid marked selection "+recalled);
        switch (route)
        {
            case "workbench": Tool(RegionAction.Edit); break;
            case "tray-abort": Tool(RegionAction.Cancel); break;
            case "desk-abort":
                // CaptureInk.InkKey consumes the first Escape while a tool is active.
                // SelectionToolbar handles the next Escape as a capture cancellation.
                mouse.Keypress(Key.Escape);
                Check(host.IsVisible && !inkMode && recalled==new PixelRect(240,220,520,240) &&
                    ink?.Marks is [{ Tool:PinTool.Arrow }],"F01-28 desk-abort first Escape leaves the marked selection active");
                mouse.Keypress(Key.Escape);
                break;
            case "tray-print" or "desk-print":
                mouse.Keypress(Key.P,OperatingSystem.IsMacOS()?KeyModifiers.Meta:KeyModifiers.Control);
                break;
            default: Tool(RegionAction.Translate); break;
        }
    }
}
