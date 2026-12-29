#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckAltSwitch(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        if (app.MainWindow!=this || IsVisible || tray!=null || registered.Count!=0 ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any() || Portable.Data!=Path.Combine(Root,"env","data"))
            throw new IOException("Requires hidden Windows test workbench");
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(12));
        Task Wait(Func<bool> ok,string step)=>InkUndoCase.Until(ok,step,deadline.Token);
        var origin=new Window { Title="切换目标", Width=400,Height=220,Content=new Button { Content="原窗口" } };
        using var frame=new SKBitmap(960,540,SKColorType.Bgra8888,SKAlphaType.Premul);
        frame.Erase(SKColors.Teal);
        async Task FocusOn(Window window)
        {
            var hwnd=window.TryGetPlatformHandle()?.Handle ?? throw new IOException("No private HWND");
            CaptureFocus.SetActiveWindow(hwnd);
            CaptureFocus.SetFocus(hwnd);
            await Wait(()=>window.IsActive && CaptureFocus.GetActiveWindow()==hwnd && CaptureFocus.GetFocus()==hwnd,
                "native focus "+window.Title);
        }
        Window? Picker()=>app.Windows.FirstOrDefault(w=>w.IsVisible && w.Title=="选择截图区域");
        try
        {
            origin.Show();
            await Wait(()=>origin.Bounds.Width>0,"origin");
            await FocusOn(origin);
            var result=RegionPicker.Select(frame,new PixelRect(0,0,960,540),revoked:deadline.Token,
                picked:_=>{},action:_=>throw new IOException("No delivery expected"));
            await Wait(()=>Picker()?.GetVisualDescendants().OfType<RegionPicker>().Any(p=>p.Bounds.Width>0)==true,"picker");
            var selector=Picker()!;
            var picker=selector.GetVisualDescendants().OfType<RegionPicker>().Single();
            int lost=0;
            selector.Deactivated+=(_,_)=>lost++;
            for(int round=1;round<=2;round++)
            {
                await FocusOn(selector);
                if(round==2) picker.DragRetake(new PixelRect(90,70,402,201));
                string step=round==1?"before drag":"after release";
                picker.RaiseEvent(new KeyEventArgs { RoutedEvent=KeyDownEvent, Key=round==1?Key.LeftAlt:Key.RightAlt,KeyModifiers=KeyModifiers.Alt });
                Check(picker.GuideInSwitch(round==2),"F01-15 "+step+" Alt live");
                await FocusOn(origin);
                await Wait(()=>lost==round,"actual window deactivation");
                Check(!picker.GuideInSwitch(round==2) && selector.IsVisible && !result.IsCompleted,
                    "F01-15 "+step+" real HWND deactivation removed guides without an Alt-up event");
            }
            await FocusOn(selector);
            Check(!picker.GuideInSwitch(true),"F01-15 reactivation did not restore stale Alt overlays");
            picker.ChooseActionForSwitch();
            Check(await result==null,"F01-15 original selection remains cancellable");
        }
        finally { deadline.Cancel(); Picker()?.Close(); origin.Close(); }
    }
}

internal sealed partial class RegionPicker
{
    internal bool GuideInSwitch(bool selected)
    {
        if ((recalled!=null)!=selected) throw new IOException("Selection epoch changed");
        var rect=ContentRect();
        hasPointer=true;
        cursor=rect.Center;
        using var bmp=new RenderTargetBitmap(new PixelSize((int)Bounds.Width,(int)Bounds.Height),new Vector(96,96));
        using(var context=bmp.CreateDrawingContext()) DrawGuides(context,rect);
        using var png=new MemoryStream();
        bmp.Save(png,new PngBitmapEncoderOptions());
        using var pixels=SKBitmap.Decode(png.ToArray());
        bool painted=pixels.Bytes.Any(value=>value!=0);
        if (painted!=showAltGuides) throw new IOException("Guide state and rendered pixels differ");
        return painted;
    }

    internal void ChooseActionForSwitch()=>ChooseAction(RegionAction.Cancel);
}
#endif
