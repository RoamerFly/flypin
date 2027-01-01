using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task VerifyLinuxQuick(IClassicDesktopStyleApplicationLifetime app,CancellationToken token)
    {
        string home=Environment.GetEnvironmentVariable("HOME")!;
        string folder=Path.Combine(home,"Pictures");
        string blocked=Path.Combine(home,"occupied");
        string name="中文, 目标.png",target=Path.Combine(folder,name);
        bool shown=false;
        Opened+=(_,_)=>shown=true;
        async Task Wait(Func<bool> test,string phase)
        {
            while (!test())
            {
                if (token.IsCancellationRequested) throw new IOException($"timeout {phase} {Message.Text}");
                await Task.Delay(25);
            }
        }
        Window? Find(string title)=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title==title);
        static void Press(Window window,string label)=>window.GetVisualDescendants().OfType<Button>()
            .Single(b=>Equals(b.Content,label)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static SKBitmap Frame(int width,int height,SKColor color)
        {
            var frame=new SKBitmap(width,height,SKColorType.Bgra8888,SKAlphaType.Premul);
            frame.Erase(color);
            return frame;
        }
        File.WriteAllText(blocked,"keep");
        var opts=new QuickOptions(blocked,"retry.png",false,false);
        opts.Store();
        SetSource(Frame(204,110,SKColors.Green));
        await Wait(()=>Save.IsEnabled,"preview");
        QuickEditor(this,new RoutedEventArgs());
        await Wait(()=>Find("快速保存失败")!=null,"error");
        Press(Find("快速保存失败")!,"更改设置并重试");
        await Wait(()=>Find("快速保存设置")!=null,"settings");
        var settings=Find("快速保存设置")!;
        settings.GetVisualDescendants().OfType<TextBox>().Single(b=>b.Text==blocked).Text=folder;
        SetSource(Frame(95,70,SKColors.Blue));
        Press(settings,"保存设置");
        string retry=Path.Combine(folder,"retry.png");
        await Wait(()=>!savingImage && File.Exists(retry),"retry");
        if (shown || IsVisible || quickNotice!=null || quickLocation!=null || !Message.Text!.Contains(retry) ||
            source?.Width!=95 || File.ReadAllText(blocked)!="keep") throw new IOException("Retry/silent failure "+Message.Text);
        using var saved=SKBitmap.Decode(retry);
        if (saved.Width!=204 || saved.Height!=110 || saved.GetPixel(50,40)!=SKColors.Green)
            throw new IOException("Retry lost original snapshot");
        File.WriteAllText("retry.done","silent");
        await Wait(()=>File.Exists("begin"),"desktop ready");
        (opts with {Folder=folder,Template=name,Notify=true}).Store();
        using var image=Frame(224,112,SKColors.Gold);
        if (!await QuickWrite(this,image,new(224,112,0,"",92,false,true)) ||
            quickLocation!=target || quickNotice is not { IsVisible:true,ShowActivated:false,ShowInTaskbar:false } popup ||
            popup.Content is not Button button || AutomationProperties.GetHelpText(button)!=target || shown || IsVisible)
            throw new IOException("Unexpected notification "+Message.Text);
        int clicks=0;
        button.AddHandler(Button.ClickEvent,(_,_)=>clicks++,RoutingStrategies.Bubble,true);
        await Wait(()=>button.Bounds.Width>0,"button");
        await Task.Delay(110,token);
        using var pixels=new RenderTargetBitmap(PixelSize.FromSize(button.Bounds.Size,1),new Vector(96,96));
        pixels.Render(button);
        pixels.Save("quick.png",new PngBitmapEncoderOptions());
        File.WriteAllText("ready",target);
        await Wait(()=>File.Exists("selected"),"selection");
        if (clicks!=1 || quickNotice!=null || popup.IsVisible || shown || IsVisible || pinEditor!=null)
            throw new IOException("Wrong click count, stale notice or editor shown "+clicks);
        File.WriteAllText("done","clicked once, host hidden");
    }
}
