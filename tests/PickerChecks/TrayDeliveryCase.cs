using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

// The Windows private desktop shares the user's clipboard. The in-process
// probe must never write it. Only the throwaway CI desktops opt into I/O.
public partial class SaveWindow
{
    private bool? testCaptureTray;
    private static Func<PixelRect,CancellationToken,Task<SKBitmap?>>? testCaptureSource;
    private Func<byte[],Task>? testCaptureOutput;

    internal async Task CheckTrayDelivery(IClassicDesktopStyleApplicationLifetime app, bool live)
    {
        if (Portable.Data != Path.Combine(Path.GetFullPath(Root),"env","data") || canReactivate || tray != null)
            throw new IOException("Requires detached desktop with new data directory");
        bool hosted = Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" &&
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") == "github-hosted";
        if (live && (!hosted || !OperatingSystem.IsLinux() || DesktopCapture.UsesPortal ||
            Environment.GetEnvironmentVariable("FLYPIN_XVFB") != "1"))
            throw new IOException("Live input requires the dedicated CI Xvfb session");
        bool paste = live || hosted && OperatingSystem.IsMacOS();
        var origin = new Window { Title="FlyPin Test Canvas", Background=Brush.Parse("#384A62"),
            WindowDecorations=WindowDecorations.None, Width=1150, Height=770, Position=new PixelPoint(0,0),
            WindowStartupLocation=WindowStartupLocation.Manual, Content=new Border { Background=Brush.Parse("#384A62") } };
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(27));
        var token = stop.Token;
        async Task Until(Func<bool> complete, string failure)
        {
            for (int n=0;n<170 && !complete();n++) await Task.Delay(20,token);
            if (!complete()) throw new IOException(failure+" ("+Message.Text+"; visible="+IsVisible+
                ", capture="+capturing+", windows="+string.Join(",",app.Windows.Where(w=>w.IsVisible).Select(w=>w.Title))+")");
        }
        int calls = 0, received = 0;
        byte[]? last = null;
        testCaptureSource = (area,cancel) =>
        {
            cancel.ThrowIfCancellationRequested();
            ++calls;
            if (live) return DesktopCapture.Grab(area,false,cancel);
            var img = new SKBitmap(1200,800,SKColorType.Bgra8888,SKAlphaType.Premul);
            img.Erase(new SKColor(56,74,98));
            return Task.FromResult<SKBitmap?>(img);
        };
        if (!paste) testCaptureOutput = image => { ++received; last = image; return Task.CompletedTask; };
        testCaptureTray = true;
        SKBitmap draft = new(137,91);
        draft.Erase(SKColors.IndianRed);
        SetSource(draft);
        workbenchNote!.Text="待处理的工作台草稿";
        async Task<byte[]> ReadPng()
        {
            if (!paste) return last ?? throw new IOException("No image dispatched");
            using var stream=new MemoryStream();
            if (live)
            {
                // Read through another process, so the native selection must
                // serve image/png after the picker and its frame are gone.
                using var clip = Process.Start(new ProcessStartInfo("xclip","-selection clipboard -o -t image/png")
                    { UseShellExecute=false, RedirectStandardOutput=true }) ?? throw new IOException("xclip");
                await clip.StandardOutput.BaseStream.CopyToAsync(stream,token);
                await clip.WaitForExitAsync(token);
                if (clip.ExitCode!=0) throw new IOException("Missing native clipboard payload");
            }
            else
            {
                using var bitmap=await origin.Clipboard!.TryGetBitmapAsync() ?? throw new IOException("No bitmap");
                bitmap.Save(stream,new PngBitmapEncoderOptions());
            }
            return stream.ToArray();
        }
        try
        {
            origin.Show();
            origin.Activate();
            if (live)
            {
                canReactivate = true;
                SetupShortcut(true);
                Check(shortcut!=null,"F01-01 X11 fresh global F1 registered");
                await Until(()=>origin.IsActive,"source missing focus");
            }
            string[] steps = live ? ["f1","legacy","candidate","enter","copy","direct","cancel","save","edit","fallback"] :
                ["enter","copy","direct","cancel","save","edit","fallback"];
            string[] only=Environment.GetEnvironmentVariable("FLYPIN_FLOW_STEPS")?.Split(',') ?? steps;
            if (only.Length==0 || only.Except(steps).Any()) throw new IOException("Unknown step");
            string original=Portable.Data;
            foreach (string route in only)
            {
                if (route is "cancel" or "save" or "edit" or "fallback")
                {
                    Show();
                    Activate();
                    await Task.Delay(100,token);
                }
                bool fallback = route=="fallback";
                testCaptureTray = !fallback;
                var previous = source;
                string? note = workbenchNote.Text;
                int oldCalls=calls, oldImages=received;
                last=null;
                bool direct=route=="direct";
                Portable.Data=original;
                if (route is "legacy" or "candidate")
                {
                    Portable.Data=Directory.CreateDirectory(Path.Combine(Root,route,"env","data")).FullName;
                    if (route=="legacy")
                        File.WriteAllText(Path.Combine(Portable.Data,"settings.xml"),
                            "<Preferences><CaptureKey>F1</CaptureKey><CaptureTextButtons>true</CaptureTextButtons></Preferences>");
                    else
                    {
                        string[] set=["Copy","Pin","Ocr","Translate","Ask","Annotate","QuickSave","Edit","Scroll","ScrollHorizontal","Record"];
                        File.WriteAllText(Path.Combine(Portable.Data,RegionToolbarSettings.FileName),
                            System.Text.Json.JsonSerializer.Serialize(new { TextButtons=false, Items=set.Select(a=>new {
                                Action=a, Place=a is "Scroll" or "ScrollHorizontal" or "Record" ? "More" : "Bar" }) }));
                    }
                }
                if (route is "f1" or "legacy" or "candidate")
                    await XKey("F1",token);
                else if (direct)
                    DispatchTray(()=>ActivateDesktop(DesktopAction.Copy),true);
                else PrimaryTrayClick();
                Window? Selector()=>app.Windows.FirstOrDefault(w=>w.IsVisible && w.Title=="选择截图区域");
                await Until(()=>Selector()!=null,route+" no picker");
                var host=Selector()!;
                await Until(()=>host.ClientSize.Width>=300 && host.ClientSize.Height>=220,"picker layout");
                await Task.Delay(105,token);
                var picker=host.GetVisualDescendants().OfType<RegionPicker>().Single();
                Check(!IsVisible && calls==oldCalls+1 && pinEditor==null,route+" one picker, no editor shown");
                var box=await picker.ExerciseDelivery(host,route,live,token);
                await Until(()=>!capturing && !host.IsVisible,route+" picker did not finish");
                if (route=="save")
                {
                    await Until(()=>pinEditor is {IsVisible:true},"explicit export missing");
                    Check(!IsVisible && pinEditor!.classicImageSave && pinEditor.source?.Width==box.Width &&
                        pinEditor.source.Height==box.Height && pinEditor.source!=source,"F01-28 explicit save owns separate pixels");
                    pinEditor!.Close();
                    await Until(()=>pinEditor==null,"save did not exit");
                }
                await Task.Delay(90,token);
                bool replace=route=="edit";
                Check(IsVisible==(replace || fallback) && pinEditor==null && !app.Windows.Any(w=>
                    w.IsVisible && w!=origin && w!=this && w.Opacity>0),route+" correct window after delivery");
                Check(replace ? source!=previous && source?.Width==box.Width && source.Height==box.Height :
                    source==previous && workbenchNote.Text==note,route+" draft ownership");
                if (route is "enter" or "copy" or "direct")
                {
                    if (live) await Until(()=>origin.IsActive,"F01-25 canvas not reactivated");
                    using var png=SKBitmap.Decode(await ReadPng()) ?? throw new IOException("invalid output");
                    var color=new SKColor(56,74,98);
                    bool BorderClean() =>
                        Enumerable.Range(0,png.Width).All(x=>png.GetPixel(x,0)==color && png.GetPixel(x,png.Height-1)==color) &&
                        Enumerable.Range(0,png.Height).All(y=>png.GetPixel(0,y)==color && png.GetPixel(png.Width-1,y)==color);
                    Check(png.Width==box.Width && png.Height==box.Height && BorderClean() &&
                        (paste || received==oldImages+1),route+" exact PNG bounds and edges, no grips or toolbar "+
                            png.Width+"x"+png.Height+" first="+png.GetPixel(0,0));
                    int x=png.Width/2, y=png.Height/2;
                    bool mark=Enumerable.Range(y-4,9).Any(i=>png.GetPixel(x,i)!=color);
                    Check(mark==!direct,route+" arrow preserved only for annotated selections");
                }
                else Check(received==oldImages && last==null,route+" no copy dispatch to test sink");
                if (route is "f1" or "legacy" or "candidate")
                    Check(registered.Count>0 && shortcut!=null && Selector()==null && calls==oldCalls+1,
                        "F01-04 "+route+" real F1 released once and dismissed");
            }
        }
        finally
        {
            if (live) ReleaseBindings();
            pendingSelection?.Cancel();
            testCaptureSource=null;
            testCaptureOutput=null;
            testCaptureTray=null;
            origin.Close();
        }
    }

    internal static Task XKey(string key,CancellationToken token) => XInput("key --delay 60 "+key,token);
    internal static async Task XInput(string args, CancellationToken token)
    {
        using var proc=Process.Start(new ProcessStartInfo("xdotool",args) {UseShellExecute=false})
            ?? throw new IOException("no keyboard driver");
        await proc.WaitForExitAsync(token);
        if (proc.ExitCode!=0) throw new IOException("key rejected");
    }
}

internal sealed partial class RegionPicker
{
    internal async Task<PixelRect> ExerciseDelivery(Window host,string route,bool live,CancellationToken token)
    {
        var root=this.GetPresentationSource()?.RootVisual ?? throw new IOException("No selector root");
        using var pointer=new Pointer(592,PointerType.Mouse,true);
        void Drag(int x,int y,int x2,int y2)
        {
            var area=ContentRect();
            Point At(int u,int v)=>this.TranslatePoint(new Point(area.X+area.Width*u/selectionSize.Width,
                area.Y+area.Height*v/selectionSize.Height),root) ?? throw new IOException("No root");
            var a=At(x,y);
            var b=At(x2,y2);
            RaiseEvent(new PointerPressedEventArgs(this,pointer,root,a,1,
                new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),0,1));
            RaiseEvent(new PointerEventArgs(PointerMovedEvent,this,pointer,root,b,2,
                new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.Other),0));
            RaiseEvent(new PointerReleasedEventArgs(this,pointer,root,b,3,
                new(0,PointerUpdateKind.LeftButtonReleased),0,MouseButton.Left));
        }
        async Task KeyDownForTest(Key key)
        {
            if (live) await SaveWindow.XKey(key switch { Key.C=>"ctrl+c",Key.Enter=>"Return",_=>"Escape" },token);
            else RaiseEvent(new KeyEventArgs { Key=key, KeyModifiers=key==Key.C?KeyModifiers.Control:0,
                RoutedEvent=KeyDownEvent });
        }
        var expected=new PixelRect(240,220,520,240);
        if (live)
        {
            if (!host.IsActive) throw new IOException("X11 picker missing focus");
            await SaveWindow.XInput("mousemove 240 220 mousedown 1 sleep 0.08 mousemove 760 460 sleep 0.08 mouseup 1",token);
            await Task.Delay(120,token);
        }
        else Drag(240,220,760,460);
        if (route=="direct")
        {
            Check(Child?.IsVisible!=true && !host.IsVisible,"F01-02 direct release bypassed toolbar");
            return expected;
        }
        host.UpdateLayout();
        Check(host.IsVisible && recalled==expected && Child is { IsVisible:true } && toolButtons.Count>0,
              route+" ordinary release retains source and toolbar "+recalled);
        if (route is "f1" or "legacy" or "candidate")
            Check(toolbar.TextButtons==(route=="legacy") && toolButtons.ContainsKey(RegionAction.Save) &&
                toolButtons.ContainsKey(RegionAction.Edit),route+" expected F1 toolbar source");
        if (route is "enter" or "copy" or "quick-key" or "quick-more")
        {
            toolButtons[RegionAction.Arrow].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (live)
            {
                await SaveWindow.XInput("mousemove 300 340 mousedown 1 sleep 0.08 mousemove 700 340 sleep 0.08 mouseup 1",token);
                await Task.Delay(80,token);
            }
            else Drag(300,340,700,340);
            Check(ink?.Marks.Length==1 && ink.Marks[0].Tool==PinTool.Arrow,route+" added arrow");
            if (route=="quick-more")
            {
                RaiseEvent(new KeyEventArgs { Key=Key.F10, KeyModifiers=KeyModifiers.Shift, RoutedEvent=KeyDownEvent });
                await Task.Delay(80,token);
                var save=moreMenu!.ItemsSource!.OfType<MenuItem>().Single(
                    m=>Avalonia.Automation.AutomationProperties.GetName(m)=="快速保存");
                Check(moreMenu.IsOpen && save.IsEnabled && !toolButtons.ContainsKey(RegionAction.QuickSave),
                    "F03-19 default quick save belongs under More");
                save.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                moreMenu.Hide();
            }
            else if (route=="quick-key")
                RaiseEvent(new KeyEventArgs { Key=Key.S, KeyModifiers=KeyModifiers.Control|KeyModifiers.Shift,
                    RoutedEvent=KeyDownEvent });
            else await KeyDownForTest(route=="enter"?Key.Enter:Key.C);
        }
        else if (route is "save" or "edit")
            toolButtons[route=="save"?RegionAction.Save:RegionAction.Edit].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        else await KeyDownForTest(Key.Escape);
        return expected;
    }
}
