#if CLASSIC_NATIVE
using System.Reflection;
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
    internal async Task CheckPinMedia(IClassicDesktopStyleApplicationLifetime app)
    {
        if (Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") || !workbench || IsVisible ||
            canReactivate || tray!=null || pins.Count!=0 || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Pin media requires an isolated profile without a live tray");
        string[] all=["open","gif"];
        var runs=Environment.GetEnvironmentVariable("FLYPIN_PIN_MEDIA")?.Split(',') ?? all;
        if (runs.Except(all).Any() || runs.Distinct().Count()!=runs.Length)
            throw new ArgumentException("Unknown or duplicate pin media case");
        pinSession=new PinSessionSettings(false,false);
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(14));
        Task Wait(Func<bool> ready,string why)=>InkUndoCase.Until(ready,why,limit.Token);
        // Two opaque pixels. The short red frame advances to a long green one.
        byte[] gif=Convert.FromHexString("47494638396102000100800000FF000000FF00"+
            "21F904000A0000002C0000000002000100000202040A00"+
            "21F90400D00700002C00000000020001000002024C0A003B");
        string animated=Path.Combine(Root,"第二帧 green.gif");
        File.WriteAllBytes(animated,gif);
        const string open="打开图片为贴图…";
        Window? Notice()=>app.Windows.SingleOrDefault(w=>w.Title=="图片贴图" && w.IsVisible);
        async Task Select(bool board,string[] paths,string expected)
        {
            int picked=0;
            bool multi=false;
            TestPinSelection=options=>
            {
                picked++;
                multi=options.Title=="选择要置顶的图片" && options.AllowMultiple &&
                    options.FileTypeFilter?.Single().Patterns is { } types &&
                    types.Contains("*.png") && types.Contains("*.gif");
                return paths;
            };
            if (board)
            {
                Show();
                await Wait(()=>IsVisible && Bounds.Width>0,"workbench visible");
                var button=this.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string==open);
                if (!button.IsEffectivelyVisible || !button.IsEnabled) throw new IOException("No board pin button");
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            else
            {
                if (IsVisible) Hide();
                var entry=BuildClassicTrayMenu().Items.OfType<NativeMenuItem>().Single(i=>i.Header==open);
                if (!entry.IsEnabled || !entry.IsVisible) throw new IOException("No tray pin command");
                typeof(NativeMenuItem).GetMethods(BindingFlags.NonPublic|BindingFlags.Instance)
                    .Single(m=>m.Name.EndsWith(".RaiseClicked",StringComparison.Ordinal)).Invoke(entry,null);
            }
            await Wait(()=>Notice()?.GetVisualDescendants().OfType<Button>().Any(b=>b.IsDefault)==true,
                "pin failure notice "+expected);
            var notice=Notice()!;
            string text=notice.GetVisualDescendants().OfType<TextBlock>().Select(b=>b.Text)
                .FirstOrDefault(t=>t?.Contains(expected)==true) ?? throw new IOException("Expected "+expected+" in "+Message.Text);
            if (!multi || picked!=1 || IsVisible!=board || (notice.Owner==this)!=board ||
                !text.Contains(Path.GetFileName(paths[^1])) || !text.Contains($"已置顶 {pins.Count} 张图片。"))
                throw new IOException($"Incorrect picker, owner or summary for {board}: {text}");
            notice.GetVisualDescendants().OfType<Button>().Single(b=>b.IsDefault)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Wait(()=>!pastingPins && CaptureDialog==null && Notice()==null,"return from notice");
        }
        void ClosePins()
        {
            foreach (var pin in pins.ToArray()) pin.ExitSession(false);
        }
        try
        {
            foreach (var run in runs)
            {
                if (run=="open")
                {
                    var still=Path.Combine(Root,"静图 sample.png");
                    var broken=Path.Combine(Root,"不可读 broken.png");
                    using var pixels=new SKBitmap(146,81,SKColorType.Bgra8888,SKAlphaType.Premul);
                    pixels.Erase(SKColors.Orange);
                    File.WriteAllBytes(still,EditorInkRenderer.Png(pixels));
                    File.WriteAllBytes(broken,[1,2,3]);
                    foreach (bool board in new[]{false,true})
                    {
                        await Select(board,[still,animated,broken],"有 1 个文件无法读取。");
                        await Wait(()=>pins.Count==2 && pins.All(p=>p.IsVisible && p.Bounds.Width>0),"both media pins");
                        using var png=SKBitmap.Decode(pins[0].Png());
                        var first=pins[0];
                        var second=pins[1];
                        string route=board?"workbench":"tray";
                        Check(png is { Width:146,Height:81 } && png.GetPixel(70,30)==SKColors.Orange &&
                            !first.MediaAnimation && second.MediaAnimation && second.SnapshotSize==new PixelSize(2,1) &&
                            IsVisible==board,"F04-28 "+route+" multi-select opens exact still and GIF; notice names broken PNG");
                        if (!DesktopCapture.UsesPortal)
                        {
                            bool Offset()=>second.Position.X-first.Position.X==28 && second.Position.Y-first.Position.Y==28;
                            await Wait(Offset,"pin offset "+route+" "+first.Position+" / "+second.Position);
                            Check(Offset(),"F04-28 "+route+" second pin offset (+28,+28) from first");
                        }
                        else if (Environment.GetEnvironmentVariable("FLYPIN_GNOME_PIN_CASE")=="batch")
                        {
                            if (Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
                                !HasWaylandWindow || Root!=Environment.GetEnvironmentVariable("FLYPIN_ORDER_ROOT"))
                                throw new IOException("Expected private GNOME observer");
                            string pending=Path.Combine(Root,"request");
                            File.WriteAllText(pending,System.Text.Json.JsonSerializer.Serialize(new {
                                route,pid=Environment.ProcessId,a=first.Title,b=second.Title }));
                            File.Move(pending,Path.Combine(Root,"expect"),true);
                            string answer=Path.Combine(Root,"offset-"+route);
                            await Wait(()=>File.Exists(answer),"native GNOME pin placement "+route);
                            Check(File.ReadAllText(answer)=="28,28","F04-28 "+route+" GNOME real offset (+28,+28)");
                        }
                        else File.AppendAllText(Path.Combine(Root,"checks.txt"),"Wayland: global placement not observable\n");
                        ClosePins();
                    }
                    Hide();
                    continue;
                }

                var current=await PinWindow.LoadPicture(animated,Report,()=>closed) ?? throw new IOException("GIF missing");
                AddPin(current);
                await Wait(()=>current.MediaSecondFrame,"GIF second frame");
                var copied=current.CheckPausedMedia();
                static void Green(byte[] png)
                {
                    using var decoded=SKBitmap.Decode(png);
                    if (decoded is not { Width:2,Height:1 } || decoded.GetPixel(0,0)!=SKColors.Lime ||
                        decoded.GetPixel(1,0)!=SKColors.Lime) throw new IOException("Output differs from paused green frame");
                }
                foreach (var png in copied) Green(png);
                Check(copied.Count==2,"F04-33 frozen-only annotation and layers blocked; Ctrl+C and menu copy green frame 2");
                current.SavePausedMedia();
                await Wait(()=>pinEditor is { IsVisible:true } editor && editor.Save.IsEnabled,"paused GIF export");
                var dialog=pinEditor!;
                if (dialog.Owner!=current || !dialog.classicImageSave) throw new IOException("Wrong GIF save owner");
                dialog.Folder.Text=Root;
                dialog.Stem.Text="paused-frame";
                dialog.Format.SelectedIndex=0;
                dialog.UpdatePreview();
                await dialog.pendingPreview.WaitAsync(limit.Token);
                dialog.Save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var saved=Path.Combine(Root,"paused-frame.png");
                await Wait(()=>pinEditor==null && File.Exists(saved),"save paused PNG");
                Green(File.ReadAllBytes(saved));
                Check(current.MediaStillPaused && current.IsVisible,"F04-33 PNG contains frame 2, save returns to paused animation");
                ClosePins();

                // Only the GIF canvas descriptor changes. The two frame buffers stay 2 x 1.
                var canvas=Path.Combine(Root,"画布超限.gif");
                var large=(byte[])gif.Clone();
                large[6]=0xA1; large[7]=0x0F; large[8]=0xA0; large[9]=0x0F;
                File.WriteAllBytes(canvas,large);
                await Select(false,[canvas],"1600 万像素");
                Check(pins.Count==0,"F04-33 4001 x 4000 canvas refused with limit and filename");
                string padded=Path.Combine(Root,"体积超限.gif");
                using (var stream=File.Create(padded))
                {
                    stream.Write(gif);
                    stream.SetLength(32L*1024*1024+1);
                }
                try { await Select(false,[padded],"32 MiB"); }
                finally { using var stream=File.OpenWrite(padded); stream.SetLength(gif.Length); }
                Check(pins.Count==0,"F04-33 32 MiB + 1 byte GIF refused with limit and filename");
            }
        }
        finally
        {
            Notice()?.Close();
            pinEditor?.Close();
            ClosePins();
            TestPinSelection=null;
            refreshTrayPins=refreshTrayPassThrough=refreshTrayShortcuts=null;
            if (IsVisible) Hide();
        }
    }
}

internal sealed partial class PinWindow
{
    internal bool MediaAnimation=>animation!=null;
    internal bool MediaSecondFrame=>animation!=null && frame==1 && !decoding;
    internal bool MediaStillPaused=>MediaSecondFrame && paused && playback?.IsEnabled==false;
    private MenuItem MediaCommand(string name)=>((Border)Content!).ContextMenu!.Items.OfType<MenuItem>()
        .Single(item=>item.Header as string==name && item.IsVisible && item.IsEnabled);
    internal List<byte[]> CheckPausedMedia()
    {
        var copied=new List<byte[]>();
        photo=photo with { Copy=(_,bytes)=>{ copied.Add(bytes); return Task.CompletedTask; } };
        textCopyFixture=_=>throw new IOException("Unexpected text copy");
        MediaCommand("暂停动图").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        RefreshPinMenu();
        if (!MediaStillPaused || toggle?.Header as string!="播放动图" || editInk?.IsVisible!=false ||
            layerOutput?.IsEnabled!=false) throw new IOException("Animation controls not protected");
        editInk.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        if (Editing) throw new IOException("Unfrozen animation entered annotation");
        try { ExportSnapshot(PinOutput.Layers); throw new InvalidOperationException("Animation exported as editable"); }
        catch (IOException error) when (error.Message.Contains("定格")) { }
        TransformPress(Key.C,KeyModifiers.Control);
        MediaCommand("复制当前图像").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        return copied;
    }
    internal void SavePausedMedia()=>MediaCommand("当前图像另存为…").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
}
#endif
