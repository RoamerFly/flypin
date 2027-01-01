using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // The scroll test seat also hosts window-only ScreenCast grants. No
    // scroll controller runs here. Only supply the first frame crop.
    private async Task CheckPortalLivePin(string folder,string mode)
    {
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(32));
        string At(string name)=>Path.Combine(folder,name);
        var task=ShareWindowPin(size=>size==new PixelSize(320,200) ? new PixelRect(20,20,280,160)
            : throw new IOException("Unexpected live stream "+size));
        async Task Wait(Func<bool> ready)
        {
            while (!ready())
            {
                if (task.IsCompleted) { await task; throw new IOException("Ended prematurely: "+Message.Text); }
                await Task.Delay(45,limit.Token);
            }
        }
        await Wait(()=>pins.Count==1 && pins.Single().IsLive);
        var pin=pins.Single();
        if (!pin.IsVisible || capturing || Message.Text!="正在共享窗口，最小化可能继续共享。按 F 定格或关闭贴图可停止共享。")
            throw new IOException("Live pin not ready: "+Message.Text);
        var menu=((Border)pin.Content!).ContextMenu!;
        var freeze=menu.Items.OfType<MenuItem>().Single(item=>item.Header as string=="转为图片贴图");
        if (!freeze.IsVisible) throw new IOException("No freeze command");
        var initial=pin.LivePng();
        File.WriteAllBytes(At("initial.png"),initial);
        File.WriteAllText(At("first"),"");
        await Wait(()=>pin.LiveReplacements>0 && !pin.LivePng().SequenceEqual(initial));
        var next=pin.LivePng();
        File.WriteAllBytes(At("next.png"),next);
        File.WriteAllText(At("updated"),"");
        await Wait(()=>File.Exists(At("end")));
        if (mode=="pin-menu")
        {
            menu.Open((Border)pin.Content!);
            try
            {
                await Wait(()=>freeze.Bounds.Width>0 && freeze.IsEffectivelyEnabled && freeze.IsEffectivelyVisible);
                freeze.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            }
            finally { if (menu.IsOpen) menu.Close(); }
        }
        if (mode=="pin-close") pin.Close();
        await task.WaitAsync(limit.Token);
        if (pin.IsLive || freeze.IsVisible || capturing || choosingLive!=null) throw new IOException("Live state leaked");
        if (mode=="pin-close")
        {
            if (pins.Count!=0 || pin.IsVisible || Message.Text!="已停止窗口共享。") throw new IOException("Pin close state: "+Message.Text);
        }
        else
        {
            var count=pin.LiveReplacements;
            await Task.Delay(550,limit.Token);
            if (!pin.IsVisible || count!=pin.LiveReplacements || !pin.LivePng().SequenceEqual(next) ||
                (mode=="pin-revoke" ? Message.Text?.StartsWith("已保留最后一帧。窗口共享已结束")!=true :
                    Message.Text!="已停止窗口共享，保留最后一帧。"))
                throw new IOException("Freeze mismatch: "+Message.Text);
            File.WriteAllBytes(At("frozen.png"),pin.LivePng());
            pin.Close();
        }
        File.WriteAllText(At("passed"),Message.Text);
    }

    // The same opt-in and crop injection as the private cast checks. The
    // producer and publisher of all pixels and cursor metadata are external.
    private async Task VerifyWindowScrollPointer(IClassicDesktopStyleApplicationLifetime desktop,string folder,string mode)
    {
        if (mode is not ("inside" or "outside" or "disabled" or "unsupported" or "stationary" or "pin-key" or "pin-menu" or "pin-close" or "pin-revoke") || Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            !HasWaylandWindow || Environment.GetEnvironmentVariable("DISPLAY")!=null ||
            Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")!="scroll-pointer" ||
            !WindowSharing.IsVisible || WindowSharing.IsChecked==true)
            throw new IOException("Private Wayland cursor desktop required");
        if (mode.StartsWith("pin-")) { await CheckPortalLivePin(folder,mode); return; }
        new LongCaptureSettings(LongTrimReverse:true,LongIncludeCursor:mode!="disabled").Store(Portable.Data);
        WindowSharing.IsChecked=true;
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(35));
        PixelRect Crop(PixelSize size)=>size==new PixelSize(320,200) ? new PixelRect(20,20,280,160) :
            throw new IOException("Wrong shared frame "+size);
        WindowCast? observed=null;
        async Task Stationary()
        {
            // Keep the sole session observable. Only the production toolbar
            // reads updates after the initial frame, including status 2.
            var area=Screens.All.Single().Bounds;
            Hide();
            try
            {
                await using var stream=await WindowCast.Open(limit.Token,scroll:true) ?? throw new IOException("No grant");
                using var first=await stream.Read(true,limit.Token) ?? throw new IOException("No initial frame");
                observed=stream;
                await UseSelection(first,area,Crop(new PixelSize(first.Width,first.Height)),false,false,stream);
            }
            finally { Show(); }
        }
        var capture=mode=="stationary" ? Stationary() : Capture(select:size=>Crop(size),horizontal:false);
        Window? bar=null;
        string Trace(string name)=>Path.Combine(folder,name);
        int[] sequence=[160,200,mode=="outside"?160:240,200];
        for (int step=0;step<sequence.Length;step++)
        {
            while (true)
            {
                await Task.Delay(45,limit.Token);
                if (capture.IsCompleted) { await capture; throw new IOException("Ended early "+Message.Text); }
                bar??=desktop.Windows.SingleOrDefault(w=>w.Title=="FlyPin 滚动截图" && w.IsVisible);
                if (bar==null) continue;
                if (bar.Title!="FlyPin 滚动截图") throw new IOException("Lost shared source "+bar.Title);
                var size=bar.GetVisualDescendants().OfType<TextBlock>().SingleOrDefault(t=>t.Name=="dimensions");
                if (size?.Text!=$"280 × {sequence[step]}" || !size.IsEffectivelyVisible) continue;
                if (step==0)
                {
                    var items=bar.GetVisualDescendants().OfType<StackPanel>()
                        .SelectMany(p=>p.ContextMenu?.Items.OfType<MenuItem>() ?? []).ToArray();
                    if (!items.Any(i=>i.Header is "反向滚动时裁去末端" && i.IsChecked && i.IsVisible && i.IsEnabled))
                        throw new IOException("Reverse trimming unavailable");
                    var pointer=items.Single(i=>i.Header is "长图保留一个鼠标指针");
                    if (mode is "disabled" or "unsupported" ? pointer.IsChecked : !pointer.IsChecked || !pointer.IsVisible || !pointer.IsEnabled)
                        throw new IOException($"Unexpected pointer UI {pointer.IsChecked}/{pointer.IsVisible}/{pointer.IsEnabled}");
                }
                File.WriteAllText(Trace("seen-"+step),size.Text);
                break;
            }
        }
        if (mode=="stationary")
        {
            foreach (var position in new[]{new PixelPoint(119,90),new PixelPoint(201,87)})
            {
                while (observed?.CursorOnly!=true || observed.ScrollCursor?.Position!=position)
                {
                    if (capture.IsCompleted) { await capture; throw new IOException("Ended before cursor-only update"); }
                    await Task.Delay(30,limit.Token);
                }
                if (observed.ScrollCursor?.Hotspot!=new PixelPoint(9,9))
                    throw new IOException("Lost cursor-only hotspot");
                File.WriteAllText(Trace("cursor-only-"+position.X),"2");
            }
        }
        await Task.Delay(500,limit.Token);
        if (bar==null) throw new IOException("Missing long capture toolbar");
        var done=bar.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="done");
        if (!done.IsEffectivelyEnabled || !done.IsEffectivelyVisible) throw new IOException("Done unavailable");
        done.Click+=(_,_)=>File.WriteAllText(Trace("clicked"),"done");
        var at=done.TranslatePoint(new Point(done.Bounds.Width/2,done.Bounds.Height/2),bar)!.Value;
        using var pixels=new RenderTargetBitmap(PixelSize.FromSize(bar.ClientSize,1),new Vector(96,96));
        pixels.Render(bar);
        pixels.Save(Trace("bar.png"),new PngBitmapEncoderOptions());
        File.WriteAllText(Trace("ready"),$"{Math.Round(at.X)} {Math.Round(at.Y)}");
        await capture.WaitAsync(limit.Token);
        if (!IsVisible || desktop.Windows.Contains(bar) || source is not { Width:280, Height:200 })
            throw new IOException("Expected completed 280x200 document in workbench");
        Folder.Text=folder;
        Stem.Text="scroll";
        Format.SelectedIndex=0;
        await pendingPreview.WaitAsync(limit.Token);
        WriteImage();
        if (LongCaptureSettings.Read(Portable.Data).LongIncludeCursor!=(mode!="disabled"))
            throw new IOException("Capture modified the long cursor preference");
    }
}
