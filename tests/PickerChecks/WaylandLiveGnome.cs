using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // Reuse the private test startup only. The picker supplies a fixed
    // rectangle relative to the source. Everything else is the real live pin.
    private async Task VerifyWindowScrollPointer(IClassicDesktopStyleApplicationLifetime desktop,string folder,string mode)
    {
        if (mode is not ("replace" or "minimize") || !HasWaylandWindow ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Environment.GetEnvironmentVariable("DISPLAY")!=null ||
            Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")!="flypin-mutter")
            throw new IOException("Requires private Mutter");
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(48));
        void Mark(string name,string data="")=>File.WriteAllText(Path.Combine(folder,name),data);
        var task=ShareWindowPin(size=>{
            Mark("size",size.ToString());
            // Mutter 46 pads a window stream to the monitor extent. The
            // selected crop stays inside the original 320 x 200 surface.
            return size.Width>=320 && size.Height>=200 ?
                new PixelRect(64,45,192,110) :
                throw new IOException("Unexpected live extent "+size);
        });
        async Task<byte[]> Frame(string name,SKColor expected)
        {
            string last="no pixel";
            for(int i=0;i<180 && !task.IsCompleted;i++)
            {
                if(pins.SingleOrDefault() is { IsVisible:true,IsLive:true } pin)
                {
                    var png=pin.LivePng();
                    using var image=SKBitmap.Decode(png);
                    var pixels=image.Pixels;
                    if(pixels.Length==21120 && pixels.All(c=>c==expected))
                    {
                        Mark(name,Message.Text??"");
                        return png;
                    }
                    last=pixels[0].ToString();
                }
                await Task.Delay(70,limit.Token);
            }
            if (task.IsCompleted) await task;
            throw new IOException($"{name} {last} {Message.Text}");
        }
        await Frame("initial",SKColors.Lime);
        await Frame("moved",SKColors.Red);
        var frozen=await Frame("covered",SKColors.Blue);
        var live=pins.Single();
        await task.WaitAsync(limit.Token);
        await Task.Delay(450,limit.Token);
        if (!live.IsVisible || live.IsLive || !frozen.SequenceEqual(live.LivePng()) ||
            Message.Text?.StartsWith("已保留最后一帧。")!=true || capturing || choosingLive!=null)
            throw new IOException("Missing final frame or notice: "+Message.Text);
        Mark("passed",Message.Text);
        live.Close();
    }
}
