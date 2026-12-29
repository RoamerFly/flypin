#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    internal static async Task CheckWindowsRefresh(IClassicDesktopStyleApplicationLifetime app)
    {
        if (!OperatingSystem.IsWindows() || app.MainWindow?.IsVisible!=false ||
            Portable.Data!=Path.Combine(Root,"env","data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Expected isolated Windows desktop");
        string route=Environment.GetEnvironmentVariable("FLYPIN_WINDOWS_REFRESH") ?? "";
        if (route is not ("late" or "button")) throw new ArgumentException("Unknown refresh route");
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(16));
        Task Wait(Func<bool> ready, string name)=>InkUndoCase.Until(ready,name,limit.Token);
        var page=new StackPanel();
        foreach (var brush in new[] { Brushes.Teal,Brushes.Orange,Brushes.Blue })
            page.Children.Add(new Border { Height=540,Background=brush });
        var scroll=new ScrollViewer { Content=page, VerticalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden };
        var sample=new Window { Width=960,Height=540,WindowDecorations=WindowDecorations.None,
            CanResize=false,Content=scroll };
        var bounds=new PixelRect(0,0,960,540);
        var region=new PixelRect(116,70,704,290);
        SKBitmap Render()
        {
            sample.UpdateLayout();
            using var bmp=new RenderTargetBitmap(bounds.Size,new Vector(96,96));
            bmp.Render(scroll);
            using var stream=new MemoryStream();
            bmp.Save(stream,new PngBitmapEncoderOptions());
            return SKBitmap.Decode(stream.ToArray()) ?? throw new IOException("No sample page");
        }
        Window? Selector()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="选择截图区域");
        SKBitmap? delivered=null;
        PinMark[]? annotations=null;
        RegionAction? action=null;
        sample.Show();
        try
        {
            await Wait(()=>scroll.Extent.Height>=1620,"scroll content");
            using var first=Render();
            var selection=Select(first,bounds,revoked:limit.Token,picked:_=>{},desktop:bounds,initial:region,
                action:kind=>action=kind,annotated:marks=>annotations=marks,refreshed:frame=>delivered=frame);
            await Wait(()=>Selector()?.GetVisualDescendants().OfType<RegionPicker>().Any(p=>p.Bounds.Width>0)==true,
                "visible selector");
            var host=Selector()!;
            var picker=host.GetVisualDescendants().OfType<RegionPicker>().Single();
            var refresh=picker.frameControls ?? throw new IOException("Refresh unavailable");
            picker.UseTool(PinTool.Arrow);
            var ink=picker.ink!;
            ink.Color=0xffff00ff;
            ink.Width=6;
            if (!ink.Begin(new(192,172)) || !ink.End(new(436,197))) throw new IOException("Missing arrow");
            picker.RefreshInk();
            host.UpdateLayout();
            PinMark mark=ink.Marks.Single();
            var button=picker.toolButtons[RegionAction.Refresh];
            void KeyEvent(Key key,bool up=false)=>picker.RaiseEvent(new KeyEventArgs {
                Key=key,RoutedEvent=up ? InputElement.KeyUpEvent : InputElement.KeyDownEvent });
            bool Same(SKColor bg)=>picker.recalled==region && picker.snapPixels!.GetPixel(187,148)==bg &&
                ink.Marks.Length==1 && ink.Marks[0]==mark && host.IsVisible && button.IsEffectivelyVisible;
            int reads=0;
            var delayed=new TaskCompletionSource<SKBitmap?>(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationToken outstanding=default;
            refresh.ReadTestFrame=token=>
            {
                if (host.Opacity!=0) throw new IOException("Selector still visible");
                if (++reads==1 && route=="late") { outstanding=token;return delayed.Task; }
                return Task.FromResult<SKBitmap?>(Render());
            };
            Check(Same(SKColors.Teal) && button.IsEffectivelyEnabled,"F01-18 "+route+" base image and arrow in selected area");
            if (route=="late")
            {
                KeyEvent(Key.F5);
                KeyEvent(Key.F5,true);
                await Wait(()=>reads==1,"first read");
                KeyEvent(Key.Escape);
                Check(!refresh.Busy && outstanding.IsCancellationRequested && host.Opacity==1 && Same(SKColors.Teal),
                    "F01-18 Esc after F5 release immediately cancels pending frame without closing selection");
                KeyEvent(Key.F5);
                delayed.SetException(new IOException("Expired refresh error"));
                await Task.Delay(60);
                Check(refresh.Busy && host.Opacity==0 && picker.layerWarning==null,
                    "F01-18 obsolete failure cannot reveal new live view or replace warning");
                scroll.Offset=new Vector(0,1080);
                await Wait(()=>scroll.Offset.Y>1000,"scroll under F5");
                KeyEvent(Key.F5,true);
            }
            else
            {
                using var mouse=new ShapePointer(button,p=>new Point(p.X,p.Y));
                mouse.Start(8,8,9,9);
                Check(refresh.Busy && host.Opacity==0 && reads==0,"F01-18 toolbar hold hides layer until pointer release");
                scroll.Offset=new Vector(0,540);
                await Wait(()=>scroll.Offset.Y>500,"scroll with button held");
                mouse.End(9,9);
                await Wait(()=>!refresh.Busy,"button released");
                Check(reads==1 && Same(SKColors.Orange),"F01-18 pointer release samples scrolled window once");
                scroll.Offset=new Vector(0,1080);
                await Wait(()=>scroll.Offset.Y>1000,"third page");
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            await Wait(()=>!refresh.Busy && reads==2,"second refresh");
            Check(host.Opacity==1 && Same(SKColors.Blue) && first.GetPixel(187,148)==SKColors.Teal && picker.layerWarning==null,
                "F01-18 refreshed background, same bounds, toolbar and original arrow");
            await Snap(host,"refreshed");
            if (!picker.ChooseAction(RegionAction.Copy)) throw new IOException("Delivery refused");
            Check(await selection==region && action==RegionAction.Copy && annotations is [{Tool:PinTool.Arrow}] &&
                delivered?.GetPixel(187,148)==SKColors.Blue,
                "F01-18 only final refreshed pixels and arrow go to in-memory receiver");
        }
        finally { limit.Cancel(); Selector()?.Close(); sample.Close(); delivered?.Dispose(); }
    }
}
#endif
