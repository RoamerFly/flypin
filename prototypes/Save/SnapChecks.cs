using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using SkiaSharp;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    internal static async Task CheckControlOverlay(Window source,PixelRect expected)
    {
        if (Application.Current?.ApplicationLifetime is not
            Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
            throw new IOException("Missing desktop session");
        var display = source.Screens.ScreenFromWindow(source)!.Bounds;
        var target = new PixelRect(expected.X-display.X,expected.Y-display.Y,expected.Width,expected.Height);
        using var pixels = new SKBitmap(display.Width,display.Height,SKColorType.Bgra8888,SKAlphaType.Opaque);
        pixels.Erase(SKColors.Blue); // No edges to allow accidental visual detection.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var select = Select(pixels,display,desktop:display,revoked:timeout.Token);
        try
        {
            RegionPicker? picker;
            do
            {
                await Task.Delay(25,timeout.Token);
                picker = desktop.Windows.Where(w => w.IsVisible).Select(w => w.Content)
                    .OfType<RegionPicker>().FirstOrDefault(p => p.Bounds.Width>0);
            } while (picker == null);
            var rect = picker.ContentRect();
            var point = new Point(rect.X+(target.X+10)*rect.Width/display.Width,
                rect.Y+(target.Y+10)*rect.Height/display.Height);
            picker.targets!.Elements = true;
            picker.Hover(point);
            for (int i=0;i<80 && picker.hover!=target;i++) await Task.Delay(25,timeout.Token);
            if (picker.hover!=target || picker.Hit(point)!=target)
                throw new IOException($"Overlay expected {target} got {picker.hover}");
        }
        finally
        {
            timeout.Cancel();
            await select.WaitAsync(TimeSpan.FromSeconds(3));
        }
    }
}

internal static class SnapChecks
{
    private sealed class SampleTree(PixelRect window) : MacPointer.IControlTree
    {
        internal bool Duplicate;
        internal int Visits;
        public IEnumerable<nint> Children(nint item,bool windows,int limit)
        {
            if (windows) return Duplicate ? [1,2] : [1];
            return item switch {
                1 => [3,4,5,6,7,8],
                3 => [9],
                8 => [8],
                _ => []
            };
        }
        public string Role(nint item)
        {
            if (++Visits>50) throw new IOException("Unbounded control walk");
            return item switch {
                3 or 8 => "AXGroup", 4 => "AXStaticText", 5 => "AXRow",
                6 => "AXTextField", 7 => "AXLink", 9 => "AXButton", _ => ""
            };
        }
        public PixelRect? BoundsFor(nint item) => item switch {
            1 or 2 => window,
            4 => new(-318,35,10,10),
            5 => new(-330,30,150,68),
            6 => new(-370,52,80,22),
            7 => null,
            9 => MacPointer.ScreenRect(-319.25,32.5,77.5,23.25),
            _ => null
        };
    }

    private static void CheckMacGeometry(string output)
    {
        var window = new PixelRect(-350,20,320,160);
        var tree = new SampleTree(window);
        var controls = MacPointer.ControlRects(tree,0,window);
        if (controls.Count!=2 || !controls.Contains(new PixelRect(-320,32,79,24)) ||
            MacPointer.ScreenRect(double.NaN,0,50,50)!=null || MacPointer.ScreenRect(0,0,50,-2)!=null)
            throw new IOException("AX geometry or role filtering failed");
        var frame = new PixelSize(640,320);
        using var image = new SKBitmap(frame.Width,frame.Height,SKColorType.Bgra8888,SKAlphaType.Opaque);
        image.Erase(SKColors.Blue);
        var front = new PixelRect(-310,34,10,18);
        var scene = new SnapTargets([new(-1,front),new(-1,window)],window,frame,true,
            new() { [1]=new(10,42,window) });
        scene.CacheControls(1,controls);
        if (scene.Hit(image,new(66,37))!=new PixelRect(60,24,158,48) ||
            scene.Hit(image,new(90,37))!=new PixelRect(80,28,20,36))
            throw new IOException("Retina mapping or front window clipping failed");
        scene.Elements = false;
        if (scene.Hit(image,new(66,37))!=new PixelRect(frame))
            throw new IOException("Window mode used AX controls");
        tree.Duplicate = true;
        tree.Visits = 0;
        if (MacPointer.ControlRects(tree,0,window).Count!=0) throw new IOException("Ambiguous AX window accepted");
        File.WriteAllText(Path.Combine(output,"mac-geometry.txt"),
            "PASS synthetic AX tree, negative origin, fractional bounds, 2x, clipping, F2, cycle and duplicate window");
    }

    internal static void Run(string output)
    {
        CheckMacGeometry(output);
        var frame = new PixelSize(400,300);
        using var image = new SKBitmap(frame.Width,frame.Height,SKColorType.Bgra8888,SKAlphaType.Opaque);
        image.Erase(SKColors.Black);
        var area = new PixelRect(-200,30,200,150);
        var scene = new SnapTargets([
            new(-1,new(-220,40,140,80)), new(0,new(-110,60,80,30)),
            new(-1,new(-150,30,150,150)), new(2,new(-140,50,100,50))
        ],area,frame,true);
        if (scene.Hit(image,new(200,80)) != new PixelRect(180,60,60,60) ||
            scene.Hit(image,new(256,80)) != new PixelRect(120,40,200,100) ||
            scene.Hit(image,new(60,245)) != null)
            throw new IOException("Snap stacking, clipping or scale mismatch");
        scene.Elements = false;
        if (scene.Hit(image,new(200,80)) != new PixelRect(0,20,240,160))
            throw new IOException("Snap parent mismatch");
        var visual = new SnapTargets([],area,frame,true);
        if (visual.Hit(image,new(100,100)) != null || visual.Hit(image,new(400,300)) != null)
            throw new IOException("Empty background became a target");
        using (var canvas = new SKCanvas(image))
        using (var paint = new SKPaint { Color = SKColors.White })
        {
            canvas.DrawRect(30,40,320,200,paint);
            paint.Color = SKColors.Blue;
            canvas.DrawRect(80,90,120,60,paint);
        }
        if (visual.Hit(image,new(120,120)) != new PixelRect(80,90,120,60))
            throw new IOException("Inner visual target mismatch");
        visual.Elements = false;
        if (visual.Hit(image,new(120,120)) != new PixelRect(30,40,320,200))
            throw new IOException("Outer visual target mismatch");
        using (var canvas = new SKCanvas(image))
        using (var paint = new SKPaint { Color = SKColors.White })
            canvas.DrawRect(118,113,4,14,paint);
        visual.Elements = true;
        if (visual.Hit(image,new(120,120)) != new PixelRect(80,90,120,60) ||
            visual.Hit(image,new(112,120)) != new PixelRect(80,90,120,60))
            throw new IOException("Text stroke obscured the painted button");
        visual.Elements = false;
        if (visual.Hit(image,new(120,120)) != new PixelRect(30,40,320,200))
            throw new IOException("Outer snap changed over a glyph");
        if (OperatingSystem.IsWindows()) Windows();
        File.WriteAllText(Path.Combine(output,"snap.txt"),
            "PASS negative origin, 2x, z-order, clipped descendants, inner and outer visible edges, glyph stroke" +
            (OperatingSystem.IsWindows() ? ", native popup and child" : ""));
    }

    [DllImport("user32", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
    private static extern nint CreateWindowExW(uint extended,string name,string text,uint style,int x,int y,
        int width,int height,nint parent,nint menu,nint instance,nint data);
    [DllImport("user32")] private static extern bool DestroyWindow(nint window);

    internal static async Task CheckControls(string output)
    {
        if (!OperatingSystem.IsWindows()) return;
        var button = new Button { Content="选择", Width=156, Height=54, Margin=new Thickness(23,19,0,0),
            HorizontalAlignment=Avalonia.Layout.HorizontalAlignment.Left,
            VerticalAlignment=Avalonia.Layout.VerticalAlignment.Top };
        var host = new Window { Width=310, Height=160, WindowDecorations=WindowDecorations.None,
            ShowInTaskbar=false, Content=button };
        host.Show();
        try
        {
            await Task.Delay(200);
            var handle = host.TryGetPlatformHandle()!.Handle;
            var windows = new Dictionary<int,SnapWindow>();
            DesktopCapture.WindowsBoxes(windows);
            var window = windows.Values.Single(w => w.Handle==handle);
            var a = button.PointToScreen(default);
            var b = button.PointToScreen(new Point(button.Bounds.Width,button.Bounds.Height));
            var expected = new PixelRect(a,new PixelSize(b.X-a.X,b.Y-a.Y));
            var actual = await Task.Run(() => DesktopCapture.ReadControls(window,CancellationToken.None));
            if (!actual.Contains(expected))
                throw new IOException($"UI Automation expected {expected} got {string.Join(" / ",actual)}");
            var area = window.Bounds;
            var frame = new PixelSize(area.Width*2,area.Height*2);
            using var pixels = new SKBitmap(frame.Width,frame.Height,SKColorType.Bgra8888,SKAlphaType.Opaque);
            pixels.Erase(SKColors.Blue);
            var point = new PixelPoint((a.X-area.X)*2+10,(a.Y-area.Y)*2+10);
            var mapped = new PixelRect(point.X-10,point.Y-10,expected.Width*2,expected.Height*2);
            var scene = new SnapTargets([new(-1,area)],area,frame,true,new() { [0]=window });
            int refreshed = 0;
            var first = scene.LoadControls(point,() => refreshed++);
            if (scene.Hit(pixels,point)!=new PixelRect(frame))
                throw new IOException("Native hit unavailable while automation pending");
            scene.CancelControls();
            await first;
            if (refreshed!=0) throw new IOException("Cancelled hover refreshed picker");
            await scene.LoadControls(point,() => refreshed++);
            if (refreshed!=1 || scene.Hit(pixels,point)!=mapped)
                throw new IOException("Automation hover or 2x conversion failed");
            scene.Elements = false;
            if (scene.Hit(pixels,point)!=new PixelRect(frame))
                throw new IOException("Automation overrode F2 window mode");
            var stale = window with { ProcessId=0 };
            if ((await DesktopCapture.ReadControls(stale,CancellationToken.None)).Count!=0)
                throw new IOException("Stale window accepted");
            await CheckStalledWindow();
            await RegionPicker.CheckControlOverlay(host,expected);
            File.WriteAllText(Path.Combine(output,"controls.txt"),
                $"PASS windowless button {expected}, 2x {mapped}, native fallback, cancel, F2, stale PID, worker timeout, full-screen hover");
        }
        finally { host.Close(); }
    }

    private static async Task CheckStalledWindow()
    {
        // Keep a real window alive without pumping WM_GETOBJECT. Its owner is
        // separate from the picker so the desktop remains responsive.
        var created = new TaskCompletionSource<nint>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var owner = Task.Factory.StartNew(() => {
            var hwnd = CreateWindowExW(0x08000080,"STATIC","",0x90000000,-23000,-21000,300,150,0,0,0,0);
            created.SetResult(hwnd);
            try { release.Wait(TimeSpan.FromSeconds(6)); }
            finally { if (hwnd!=0) DestroyWindow(hwnd); }
        },TaskCreationOptions.LongRunning);
        try
        {
            var handle = await created.Task.WaitAsync(TimeSpan.FromSeconds(2));
            var windows = new Dictionary<int,SnapWindow>();
            DesktopCapture.WindowsBoxes(windows);
            var window = windows.Values.Single(w => w.Handle==handle);
            var worker = Task.Run(() => DesktopCapture.ReadControls(window,CancellationToken.None,450));
            await Task.Delay(100);
            if (worker.IsCompleted) throw new IOException("Stalled test provider did not block");
            try
            {
                await worker.WaitAsync(TimeSpan.FromSeconds(2));
                throw new IOException("Worker exceeded timeout without cancellation");
            }
            catch (OperationCanceledException) { }
        }
        finally { release.Set(); await owner; }
    }

    private static void Windows()
    {
        // Nonactivating, outside the desktop. No screen pixels are captured.
        var popup = CreateWindowExW(0x08000080,"STATIC","",0x90000000,-24000,-22000,320,180,0,0,0,0);
        if (popup == 0) throw new IOException("Cannot create snap fixture");
        try
        {
            if (CreateWindowExW(0,"STATIC","",0x50000000,35,20,120,60,popup,0,0,0) == 0)
                throw new IOException("Cannot create child fixture");
            var boxes = DesktopCapture.WindowsBoxes();
            int index = boxes.FindIndex(b => b.Parent == -1 && b.Rect == new PixelRect(-24000,-22000,320,180));
            if (index < 0 || !boxes.Any(b => b.Parent == index && b.Rect == new PixelRect(-23965,-21980,120,60)))
                throw new IOException("Windows parent or child not enumerated");
        }
        finally { DestroyWindow(popup); }
    }
}
