#if CLASSIC_NATIVE
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;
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
    [DllImport("user32",EntryPoint="GetWindowLongW")]
    private static extern int PickerWindowStyle(nint hwnd,int index);

    private sealed class PickerKeyProbe(Action release): IDisposable
    {
        public void Dispose() => release();
    }

    internal async Task CheckPickerFocusWin(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        if (app.MainWindow!=this || !workbench || canReactivate || capturing || tray!=null || registered.Count!=0 ||
            source!=null || questions!=null || pinEditor!=null || app.Windows.Any(w=>w.IsVisible) ||
            Portable.Data!=Path.Combine(Root,"env","data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any() ||
            testCaptureTray!=null || testCaptureSource!=null || testCaptureOutput!=null ||
            ForegroundFullscreen.TestForegroundSource!=null)
            throw new IOException("Private unregistered Windows workbench required");
        string[] all=["max","passive","transition","commands","conflict","switched","uncover"];
        var routes=Environment.GetEnvironmentVariable("FLYPIN_PICKER_FOCUS_WIN")?.Split(',') ?? all;
        if (routes.Except(all).Any() || routes.Distinct().Count()!=routes.Length)
            throw new ArgumentException("Expected max,passive,transition,commands,conflict,switched,uncover");
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token=limit.Token;
        // No real screen or pointer sample, no UI automation or input hooks.
        File.WriteAllText(Path.Combine(Portable.Data,CaptureGuideSettings.FileName),
            JsonSerializer.Serialize(new CaptureGuideSettings(CaptureDetectElements:false,NestedCaptureCursor:false)));
        var originalBind=bindShortcut;
        int bindingsAttempted=0;
        bindShortcut=(_,_,_)=>{ bindingsAttempted++; throw new IOException("No system key registration allowed"); };
        static nint Handle(Window page)=>page.TryGetPlatformHandle()?.Handle ?? 0;
        static bool Owns(Window page)=>Handle(page)!=0 && page.IsActive &&
            CaptureFocus.GetActiveWindow()==Handle(page) && CaptureFocus.GetFocus()==Handle(page);
        static bool NoActivation(Window window)=>(PickerWindowStyle(Handle(window),-20)&0x08000000)!=0;
        Window? Selector()=>app.Windows.FirstOrDefault(w=>w.IsVisible && w.Title=="选择截图区域");
        var expected=new PixelRect(216,142,462,224);
        bool finished=false;
        try
        {
            foreach (var route in routes)
            {
                bool full=route!="max",transition=route=="transition";
                var bound=new Dictionary<Key,Action>();
                int attempts=0;
                if (route is "commands" or "conflict" or "switched" or "uncover")
                    WindowsPickerCommands.BindForCheck=(key,command)=>
                    {
                        attempts++;
                        if (key==Key.Enter && route=="conflict") throw new InvalidOperationException("Busy");
                        bound.Add(key,command);
                        return new PickerKeyProbe(()=>bound.Remove(key));
                    };
                var text=new TextBox { Text="保留当前编辑位置",Width=280,Height=30 };
                var content=new StackPanel { Children={text,new Border { Height=5200 }} };
                var scroll=new ScrollViewer { Content=content };
                var page=new Window { Title="FlyPin · 本地视图", Width=660, Height=450, ShowInTaskbar=false,
                    WindowState=full ? WindowState.FullScreen : WindowState.Maximized,Content=scroll };
                int lost=0,reads=0;
                var copies=new List<byte[]>();
                page.Deactivated+=(_,_)=>lost++;
                bool SourceFocus()=>Owns(page) && text.IsFocused;
                ForegroundFullscreen.TestForegroundSource=()=>CaptureFocus.GetActiveWindow()==Handle(page)?Handle(page):0;
                testCaptureTray=true;
                testCaptureSource=(_,cancel)=>
                {
                    cancel.ThrowIfCancellationRequested();
                    var pixels=new SKBitmap(1200,800,SKColorType.Bgra8888,SKAlphaType.Premul);
                    pixels.Erase(++reads==1?SKColors.CadetBlue:SKColors.Tomato);
                    pixels.SetPixel(expected.X,expected.Y,SKColors.Navy);
                    return Task.FromResult<SKBitmap?>(pixels);
                };
                testCaptureOutput=png=>{ copies.Add(png);return Task.CompletedTask; };
                async Task Wait(Func<bool> ready,string step)
                {
                    try { await InkUndoCase.Until(ready,step,token); }
                    catch (Exception ex)
                    {
                        throw new IOException($"{route} {step} native active={CaptureFocus.GetActiveWindow()}, "+
                            $"focus={CaptureFocus.GetFocus()}, page={Handle(page)}/{page.WindowState}/{text.IsFocused}, "+
                            $"picker={Selector()?.IsActive}, lost={lost}, reads={reads}, status={Message.Text}",ex);
                    }
                }
                async Task ActivateOwned(Window window,Control control)
                {
                    CaptureFocus.SetActiveWindow(Handle(window));
                    CaptureFocus.SetFocus(Handle(window));
                    control.Focus();
                    await Wait(()=>Owns(window) && control.IsFocused,"explicit focus on private window");
                }
                try
                {
                    page.Show();
                    await Wait(()=>Handle(page)!=0 && text.Bounds.Width>0,"map source");
                    await ActivateOwned(page,text);
                    await Wait(()=>ForegroundFullscreen.KeepFocus()==full && page.WindowState==
                        (full?WindowState.FullScreen:WindowState.Maximized),"client covers monitor");
                    int startLost=lost;
                    for (int round=1;round<=(transition || route is "conflict" or "switched" or "uncover"?1:2);round++)
                    {
                        string label=$"F01-36 {route} #{round} ";
                        // Directly invoke the already-defined capture action.
                        // This does not exercise a global or physical F1 key.
                        InvokeShortcut(0);
                        await Wait(()=>reads==round && Selector() is { ClientSize.Width:>300 },"open picker");
                        var host=Selector()!;
                        var picker=host.GetVisualDescendants().OfType<RegionPicker>().Single();
                        await Wait(()=>picker.Bounds.Width>300 && picker.Focusable!=full &&
                            (full ? SourceFocus() && !host.ShowActivated : Owns(host)),"initial owner");
                        await picker.FocusProbeDrag(expected,token);
                        Check(NoActivation(host)==full && (full ? SourceFocus() && !host.IsActive && lost==startLost :
                            Owns(host) && !page.IsActive) && copies.Count==0,label+"selection and toolbar preserve expected HWND focus");
                        if (transition)
                        {
                            // Leave fullscreen with the picker still mapped. The
                            // change alone must not steal the original focus.
                            page.WindowState=WindowState.Normal;
                            await Wait(()=>!ForegroundFullscreen.KeepFocus() && host.ShowActivated &&
                                picker.Focusable && !NoActivation(host),"picker becomes interactive");
                            Check(SourceFocus() && lost==startLost && picker.FocusProbeMatches(expected),
                                label+"exit fullscreen preserves source and staged region before explicit activation");
                            await ActivateOwned(host,picker);
                        }
                        if (route=="commands")
                        {
                            Check(attempts==2*round && bound.Count==2 && SourceFocus(),
                                label+"two temporary picker commands, no keyboard focus transfer");
                            bound[round==1 ? Key.Escape : Key.Enter]();
                        }
                        else if (route=="conflict")
                        {
                            Check(attempts==2 && bound.Count==0,label+"Enter conflict released earlier command");
                            picker.FocusProbeCancel();
                        }
                        else if (route=="uncover")
                        {
                            var stale=bound[Key.Enter];
                            page.WindowState=WindowState.Normal;
                            await Wait(()=>!ForegroundFullscreen.KeepFocus() && bound.Count==0,
                                "source leaves full-screen with the same HWND");
                            stale();
                            Check(attempts==2 && bound.Count==0 && SourceFocus() && host.IsVisible && copies.Count==0,
                                label+"source geometry alone releases both commands before the next click");
                            picker.FocusProbeCancel();
                        }
                        else if (route=="switched")
                        {
                            var stale=bound[Key.Enter];
                            var target=new Button {Content="另一页"};
                            var other=new Window {ShowInTaskbar=false,Content=target,Width=220,Height=118};
                            try
                            {
                                other.Show();
                                await ActivateOwned(other,target);
                                stale();
                                Check(bound.Count==0 && host.IsVisible && copies.Count==0 && Owns(other),
                                    label+"foreign foreground invalidates pending command, no delivery");
                            }
                            finally { other.Close(); }
                            await ActivateOwned(page,text);
                            picker.FocusProbeCancel();
                        }
                        else if (round==1)
                        {
                            if (route=="passive") picker.FocusProbeCancel();
                            else InkUndoCase.KeyPress(picker,Key.Escape);
                        }
                        else if (full) picker.FocusProbeCopy();
                        else InkUndoCase.KeyPress(picker,Key.Enter);
                        await Wait(()=>!capturing && Selector()==null && SourceFocus() && copies.Count==round-1,
                            round==1?"cancel and restore original focus":"second capture and restore original focus");
                        Check(!IsVisible && source==null && pinEditor==null && reads==round &&
                            bound.Count==0 && (route is not ("passive" or "commands") || lost==startLost) && text.Text=="保留当前编辑位置",
                            label+(round==1?"cancelled with no delivery":"copied just once")+
                            $", page and field focus restored, source deactivations={lost-startLost}");
                        if (round==2)
                        {
                            using var png=SKBitmap.Decode(copies.Single());
                            Check(png.Width==expected.Width && png.Height==expected.Height &&
                                png.GetPixel(0,0)==SKColors.Navy && png.GetPixel(150,90)==SKColors.Tomato,
                                label+"fresh frame at requested crop delivered to memory only");
                        }
                    }
                    Check(bindingsAttempted==0 && registered.Count==0,route+" no system registration");
                }
                finally
                {
                    pendingSelection?.Cancel();
                    page.Close();
                    WindowsPickerCommands.BindForCheck=null;
                    ForegroundFullscreen.TestForegroundSource=null;
                }
            }
            finished=true;
        }
        finally
        {
            if (finished)
            {
                bindShortcut=originalBind;
                testCaptureTray=null;
                testCaptureSource=null;
                testCaptureOutput=null;
            }
        }
    }
}

internal sealed partial class RegionPicker
{
    internal bool FocusProbeMatches(PixelRect expected)=>recalled==expected && Child is { IsVisible:true } &&
        toolButtons.TryGetValue(RegionAction.Copy,out var copy) && copy.IsEffectivelyVisible && copy.Bounds.Width>0;

    internal async Task FocusProbeDrag(PixelRect expected,CancellationToken token)
    {
        var area=ContentRect();
        Point Map(MarkPoint p)=>new(area.X+area.Width*p.X/selectionSize.Width,area.Y+area.Height*p.Y/selectionSize.Height);
        using var mouse=new InkEditInput(this,Map);
        mouse.Drag(expected.X,expected.Y,expected.Right,expected.Bottom);
        await InkUndoCase.Until(()=>FocusProbeMatches(expected),
            $"staged region expected={expected} actual={recalled}, passive={passive}",token);
    }

    internal void FocusProbeCancel()
    {
        using var mouse=new Pointer(816,PointerType.Mouse,true);
        var root=this.GetPresentationSource()?.RootVisual ?? throw new IOException("Missing picker");
        var outside=this.TranslatePoint(new Point(28,28),root)!.Value;
        RaiseEvent(new PointerPressedEventArgs(this,mouse,root,outside,1,
            new(RawInputModifiers.RightMouseButton,PointerUpdateKind.RightButtonPressed),0,1));
    }

    internal void FocusProbeCopy()=>toolButtons[RegionAction.Copy].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
}
#endif
