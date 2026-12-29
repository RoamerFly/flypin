#if CLASSIC_NATIVE
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.VisualTree;
using SkiaSharp;
using Evidence = FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckTrayFocus(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        if (app.MainWindow!=this || !workbench || IsVisible || canReactivate || capturing || tray!=null ||
            registered.Count!=0 || bindings.Count!=0 || portalKeys!=null || pins.Count!=0 || source!=null ||
            testCaptureSource!=null || testCaptureOutput!=null || testCaptureTray!=null ||
            Portable.Data!=Path.Combine(Evidence.Root,"env","data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("A fresh detached Windows workbench is required");
        string[] all = ["escape","direct","enter","copy","switched"];
        string[] routes = Environment.GetEnvironmentVariable("FLYPIN_TRAY_FOCUS")?.Split(',') ?? all;
        if (routes.Except(all).Any() || routes.Distinct().Count()!=routes.Length)
            throw new ArgumentException("Unknown or duplicate tray focus case");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var token = deadline.Token;
        var field = new Button { Content="继续原来的工作" };
        var origin = new Window { Width=440,Height=265,Title="原窗口 · 托盘截图焦点测试",
            ShowInTaskbar=false,Content=field };
        Window? alternate=null;
        int frames=0, images=0, lost=0;
        origin.Deactivated += (_,_)=>lost++;
        testCaptureTray=true;
        testCaptureSource=(_,cancel)=>
        {
            cancel.ThrowIfCancellationRequested();
            var image = new SKBitmap(1200,800,SKColorType.Bgra8888,SKAlphaType.Premul);
            image.Erase(SKColors.CadetBlue);
            frames++;
            return Task.FromResult<SKBitmap?>(image);
        };
        testCaptureOutput=bytes=>
        {
            if (bytes.Length==0) throw new IOException("No image delivered");
            images++;
            return Task.CompletedTask;
        };
        static nint Handle(Window window) => window.TryGetPlatformHandle()?.Handle ?? 0;
        static bool Active(Window window) => window.IsActive && Handle(window)!=0 &&
            CaptureFocus.GetActiveWindow()==Handle(window) && CaptureFocus.GetFocus()==Handle(window);
        Window? Selector() => app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="选择截图区域");
        async Task Wait(Func<bool> predicate,string step)
        {
            try { await InkUndoCase.Until(predicate,step,token); }
            catch (Exception e)
            {
                throw new IOException($"{step} active={CaptureFocus.GetActiveWindow()} focus={CaptureFocus.GetFocus()} "+
                    $"source={Handle(origin)}/{origin.IsActive}/{field.IsFocused} selector={Selector()?.IsActive} "+
                    $"deactivated={lost} frames={frames} images={images} busy={capturing} {Message.Text}",e);
            }
        }
        try
        {
            origin.Show();
            await Wait(()=>Handle(origin)!=0 && field.Bounds.Width>0,"map private source");
            // A non-input desktop has no system foreground. Arrange the source
            // once, then observe the native thread focus without restoring it.
            CaptureFocus.SetActiveWindow(Handle(origin));
            CaptureFocus.SetFocus(Handle(origin));
            field.Focus();
            await Wait(()=>Active(origin) && field.IsFocused,"initial source focus");
            foreach (string route in routes.OrderBy(r=>r=="switched"))
            {
                int deactivations=lost, priorFrames=frames, priorImages=images;
                if (route=="direct")
                {
                    var menu = BuildClassicTrayMenu();
                    var item = menu.Items.OfType<NativeMenuItem>().Single(i=>i is not NativeMenuItemSeparator &&
                        i.Header?.Split("    ")[0]=="截图并复制");
                    if (!item.IsEnabled || !item.IsVisible) throw new IOException("Tray copy command unavailable");
                    typeof(NativeMenuItem).GetMethods(BindingFlags.Instance|BindingFlags.NonPublic)
                        .Single(m=>m.Name.EndsWith(".RaiseClicked",StringComparison.Ordinal)).Invoke(item,null);
                }
                else PrimaryTrayClick();
                await Wait(()=>Selector() is { } w && w.ClientSize.Width>0 && Active(w) && !origin.IsActive &&
                    lost>deactivations,route+" selector activation");
                var host = Selector()!;
                var picker = host.GetVisualDescendants().OfType<RegionPicker>().Single();
                await Wait(()=>picker.Bounds.Width>0 && picker.IsKeyboardFocusWithin,route+" selector keyboard focus");
                async Task SwitchAway()
                {
                    var next = new Window { Width=320,Height=210,Title="另一个自建窗口",ShowInTaskbar=false };
                    alternate=next;
                    next.Show();
                    CaptureFocus.SetActiveWindow(Handle(next));
                    CaptureFocus.SetFocus(Handle(next));
                    await Wait(()=>Active(next) && !host.IsActive && !origin.IsActive,"explicit window switch");
                }
                await picker.FinishTrayFocus(host,route,token,route=="switched" ? SwitchAway : null);
                await Wait(()=>!capturing && !host.IsVisible && Selector()==null &&
                    images==priorImages+(route is "escape" or "switched" ? 0 : 1),route+" capture completion");
                if (route=="switched")
                {
                    await Task.Delay(80,token);
                    Evidence.Check(alternate!=null && Active(alternate) && !origin.IsActive && !IsVisible &&
                        pinEditor==null && frames==priorFrames+1,"F10-05 leave newly activated window alone after selection closes");
                    continue;
                }
                await Wait(()=>Active(origin) && field.IsFocused,route+" focus restoration");
                string id = route=="escape" ? "F10-05" : route=="direct" ? "F01-02" : "F01-25";
                Evidence.Check(frames==priorFrames+1 && !IsVisible && pinEditor==null && tray==null && registered.Count==0 &&
                    !app.Windows.Any(w=>w!=origin && w.IsVisible && w.Opacity>0) && Active(origin) && field.IsFocused,
                    $"{id} {route} original private thread HWND and control focus restored, frames={frames}, in-memory copies={images}");
            }
        }
        finally
        {
            pendingSelection?.Cancel();
            // On a failed route keep both substitutes in place until shutdown.
            // An outstanding continuation must never reach a real clipboard.
            if (!capturing && Selector()==null && frames==routes.Length)
            {
                testCaptureOutput=null;
                testCaptureSource=null;
                testCaptureTray=null;
            }
            alternate?.Close();
            origin.Close();
        }
    }
}

internal sealed partial class RegionPicker
{
    internal async Task FinishTrayFocus(Window host,string route,CancellationToken token,Func<Task>? switchAway)
    {
        await Task.Delay(100,token);
        var hwnd = host.TryGetPlatformHandle()?.Handle ?? 0;
        var rect = ContentRect();
        async Task Send(uint message,int key,double u,double v)
        {
            int x=(int)((rect.X+rect.Width*u)*host.RenderScaling);
            int y=(int)((rect.Y+rect.Height*v)*host.RenderScaling);
            if (hwnd==0 || !host.IsVisible || host.TryGetPlatformHandle()?.Handle!=hwnd ||
                !PostToTestWindow(hwnd,message,key,x|(y<<16))) throw new IOException("Cannot address the private selector");
            await Task.Delay(65,token);
        }
        await Send(0x200,0,.2,.25);
        await Send(0x201,1,.2,.25);
        await Send(0x200,1,.7,.58);
        await Send(0x202,0,.7,.58);
        if (route=="direct")
        {
            await InkUndoCase.Until(()=>!host.IsVisible,"direct mouse release",token);
            if (Child?.IsVisible==true) throw new IOException("Direct copy left a toolbar");
            return;
        }
        await InkUndoCase.Until(()=>host.IsVisible && recalled!=null && Child?.IsVisible==true && anchor==null,
            "primary click awaits toolbar command",token);
        if (switchAway!=null) await switchAway();
        if (route=="copy")
        {
            // Posting VK_CONTROL would not update the private keyboard state.
            // Supply the modifier to the focused Avalonia selector only.
            RaiseEvent(new KeyEventArgs { RoutedEvent=KeyDownEvent,Key=Key.C,KeyModifiers=KeyModifiers.Control });
        }
        else if (!PostToTestWindow(hwnd,0x100,route=="enter" ? 0x0d : 0x1b,1))
            throw new IOException("Cannot address the private selector key");
    }
}
#endif
