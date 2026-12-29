#if CLASSIC_NATIVE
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
    // Retain real Win32 cursor resources and the production output path.
    // Only the desktop image, instantaneous pointer state and clipboard are synthetic.
    internal async Task CheckFrozenPointerWin(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        var route=Environment.GetEnvironmentVariable("FLYPIN_FROZEN_POINTER_WIN");
        if (!OperatingSystem.IsWindows() || route is not ("key" or "menu") || app.MainWindow!=this ||
            IsVisible || source!=null || tray!=null || canReactivate || registered.Count!=0 || capturing ||
            testCaptureSource!=null || testCaptureOutput!=null || ScrollPointer.SyntheticPointer!=null ||
            Portable.Data!=Path.Combine(Root,"env","data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("New detached Windows workbench required");
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(14));
        var token=limit.Token;
        byte[]? png=null;
        PixelRect crop=default;
        PixelPoint offset=default;
        SKBitmap? first=null, reference=null;
        int frames=0,samples=0,outputs=0;
        bool moved=false;
        var color=SKColors.Teal;
        testCaptureTray=true;
        testCaptureSource=(rect,cancel)=>{
            if (++frames!=1 || rect.Width<640 || rect.Height<480) throw new IOException("Unexpected source");
            first=new SKBitmap(rect.Width,rect.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
            first.Erase(color);
            return Task.FromResult<SKBitmap?>(first);
        };
        testCaptureOutput=data=>{ png=data; outputs++; return Task.CompletedTask; };
        ScrollPointer.SyntheticPointer=target=>{
            samples++;
            if (first==null || first.Width!=target.Width || first.Height!=target.Height)
                throw new IOException("Cursor source did not match the capture rectangle");
            var at=new PixelPoint(target.X+target.Width*(moved?56:32)/100,target.Y+target.Height*37/100);
            var sprite=RegionPicker.FrozenCursorResource(target,first,route=="key" ^ moved,at);
            if (!moved)
            {
                offset=sprite.Item1;
                reference=sprite.Item2.Copy();
            }
            return sprite;
        };
        Window? Selector()=>app.Windows.SingleOrDefault(w=>w.Title=="选择截图区域" && w.IsVisible);
        try
        {
            InvokeShortcut(0);
            await InkUndoCase.Until(()=>Selector()?.ClientSize.Width>300,"frozen pointer selector",token);
            var host=Selector()!;
            var picker=host.GetVisualDescendants().OfType<RegionPicker>().Single();
            Check(frames==1 && samples==1 && reference!=null && !RegionToolbarSettings.Read(Portable.Data).IncludeCursor,
                "F01-17 "+route+" sampled the first cursor exactly once, default off");
            moved=true;
            // Reuse the private HWND drag. The final pointer position no longer
            // matches the frozen hotspot. Toggle before the ordinary Enter.
            await picker.FinishTrayFocus(host,"enter",token,()=>{
                crop=picker.ToggleFrozenCursor(route=="menu");
                return Task.CompletedTask;
            });
            await InkUndoCase.Until(()=>!capturing && png!=null,"pointer PNG output",token);
            File.WriteAllBytes(Path.Combine(Root,"pointer.png"),png!);
            using var image=SKBitmap.Decode(png);
            if (image.Width!=crop.Width || image.Height!=crop.Height || reference==null)
                throw new IOException("Output differs from selection dimensions");
            int painted=0;
            int dx=offset.X-crop.X,dy=offset.Y-crop.Y;
            for (int y=0;y<image.Height;y++)
            for (int x=0;x<image.Width;x++)
            {
                bool inside=x>=dx && y>=dy && x<dx+reference.Width && y<dy+reference.Height;
                var expected=inside ? reference.GetPixel(x-dx,y-dy) : color;
                if (expected!=color) painted++;
                if (image.GetPixel(x,y)!=expected) throw new IOException($"Unexpected pointer or UI at {x},{y}");
            }
            Check(samples==1 && frames==1 && outputs==1 && painted>10 && !host.IsVisible && !IsVisible &&
                !RegionToolbarSettings.Read(Portable.Data).IncludeCursor,
                $"F01-17 {route} one PNG {image.Width}x{image.Height}, {painted} visible original cursor pixels at {dx},{dy}, no later cursor, UI or other changes");
        }
        finally
        {
            pendingSelection?.Cancel();
            reference?.Dispose();
            if (!capturing)
            {
                testCaptureSource=null;
                testCaptureOutput=null;
                testCaptureTray=null;
                ScrollPointer.SyntheticPointer=null;
            }
        }
    }
}

internal sealed partial class RegionPicker
{
    internal static (PixelPoint,SKBitmap) FrozenCursorResource(PixelRect target,SKBitmap frame,bool arrow,PixelPoint at)
        => DesktopCapture.ComposePointer(target,frame,LoadCursorW(0,arrow ? 32512 : 32515),at,true)
            ?? throw new IOException("Missing Windows arrow or cross cursor");

    internal PixelRect ToggleFrozenCursor(bool menu)
    {
        if (frameControls is not { IncludesCursor:false } controls || recalled is not { } rect || depth!=0 ||
            snapPixels?.Pixels.Any(pixel=>pixel!=SKColors.Teal)!=false)
            throw new IOException("Pointer visible before the toggle");
        if (menu)
        {
            var entry=moreMenu!.ItemsSource!.OfType<MenuItem>().Single(i=>i.Header?.ToString()=="在截图中显示鼠标指针");
            entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }
        else RaiseEvent(new KeyEventArgs { RoutedEvent=KeyDownEvent,Key=Key.OemTilde });
        if (!controls.IncludesCursor) throw new IOException("Cursor toggle did not reach the selector");
        return rect;
    }
}
#endif
