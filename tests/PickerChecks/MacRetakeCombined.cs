using Avalonia;
using SkiaSharp;
using System.Diagnostics;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task VerifyRetakeCombined(CancellationToken token)
    {
        var displays = DesktopCapture.Displays(Screens,false).Areas;
        var side = displays.Single(d => d.Position != default);
        var primary = displays.Single(d => d.Position == default);
        var desktop = DesktopCapture.Combined(displays);
        var size = MacPointer.CombinedFrame(displays,out var expanded) ?? throw new IOException("No combined desktop");
        if (expanded.Length != 1 || expanded[0] != primary) throw new IOException("Expected 1x primary and 2x side");
        using var peer = Process.Start(new ProcessStartInfo(Path.Combine(Directory.GetCurrentDirectory(),"mac-peer")) {
            UseShellExecute=false,RedirectStandardInput=true,RedirectStandardOutput=true
        }) ?? throw new IOException("Missing native window peer");
        int number = 0;
        async Task Change(string action,int scale)
        {
            if (action != "ready") await peer.StandardInput.WriteLineAsync(action);
            var line = await peer.StandardOutput.ReadLineAsync(token);
            Console.WriteLine($"peer {line}");
            if (line?.Split(' ') is not [var cmd,var id,var current,var backing] || cmd != action ||
                id != current || int.Parse(backing) != scale || number != 0 && int.Parse(id) != number)
                throw new IOException("Unexpected native window " + line);
            number = int.Parse(id);
        }
        async Task<SelectionDelivery> Edit(PixelRect crop,bool native)
        {
            using var image = await CaptureFrame(desktop,false,token) ?? throw new IOException("No combined capture");
            var box = MacPointer.DisplayPixels(desktop,size,crop);
            var scene = await SnapTargets.Read(desktop,size,token,false);
            var target = scene.LiveTarget(new(box.X+20,box.Y+20),box);
            if (target == null || target.Window.Handle != number || target.Window.Process != peer.Id)
                throw new IOException("Wrong combined window binding");
            using var tile = MacPointer.NativeSelection(image,desktop,displays,box,out var area,out var local);
            if (native != (tile != null)) throw new IOException("Wrong delivery scale");
            SelectionDelivery? delivery = null;
            await UseSelection(tile ?? image,native ? area : desktop,native ? local : box,null,false,null,
                directAction:RegionAction.Edit,deliver:value => delivery=value,
                snapWindow:target.MacSelection(desktop,size,area,local));
            return delivery ?? throw new IOException("No edit delivery");
        }
        async Task Reject(ReviewAnchor anchor)
        {
            var review = new ReviewCapture(null,anchor);
            try { await review.CheckWindow(displays,false,token); }
            catch (IOException error) when (error.Message.Contains("缩放比例不同") && review.Fixed == anchor)
            {
                Console.WriteLine($"Rejected {anchor.Selection} {error.Message}");
                return;
            }
            throw new IOException("A different backing scale was accepted");
        }
        try
        {
            await Change("ready",2);
            using var retina = await Edit(new(side.X+86,side.Y+180,152,100),false);
            if (retina.Anchor is not { ActiveWindow: not null } original || original.Display != desktop ||
                original.Selection.Size != new PixelSize(304,200)) throw new IOException("Invalid combined anchor");
            await Change("main",1);
            await Reject(original);
            var crop = new PixelRect(124,180,152,100);
            using var standard = await Edit(crop,true);
            if (standard.Anchor is not { ActiveWindow: { } target } anchor || anchor.Display != primary ||
                anchor.Selection != crop || target.Selected != crop || standard.Bounds != crop)
                throw new IOException("Lost native selection coordinates");
            var check = new ReviewCapture(null,anchor);
            await check.CheckWindow(displays,false,token);
            using var main = await CaptureFrame(primary,false,token) ?? throw new IOException("No native capture");
            await check.CheckWindow(displays,true,token);
            using var pixels = new SKBitmap();
            if (check.Fixed?.Selection != crop || !main.ExtractSubset(pixels,SKRectI.Create(crop.X,crop.Y,crop.Width,crop.Height)) ||
                pixels.GetPixel(10,10)==pixels.GetPixel(130,10) || !pixels.Pixels.SequenceEqual(standard.Image.Pixels))
                throw new IOException("Native retake pixels changed");
            await Change("return",2);
            await Reject(check.Fixed!);
            Console.WriteLine($"MULTI F05-18 COMBINED PASS {desktop} {size} NSWindow={number} 15200 pixels 1x; rejected 2x→1x and 1x→2x");
        }
        finally
        {
            peer.StandardInput.Close();
            if (!peer.HasExited)
            {
                try { await peer.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)); }
                catch (TimeoutException) { if (!peer.HasExited) peer.Kill(); }
            }
        }
    }
}
