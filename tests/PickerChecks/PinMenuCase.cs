#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;
using static FlyPin.Desktop.TextFixtures;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private sealed class PinMenuCast : ILiveWindow
    {
        public CancellationToken Revoked => CancellationToken.None;
        public Task<SKBitmap?> Read(bool first,CancellationToken cancel) => Task.FromResult<SKBitmap?>(null);
        public ValueTask DisposeAsync()=>ValueTask.CompletedTask;
    }

    internal async Task CheckPinMenu(IClassicDesktopStyleApplicationLifetime app)
    {
        if (Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") || canReactivate || tray!=null ||
            pins.Count!=0 || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Requires empty isolated data and detached workbench");
        string[] all=["image","gif","live","text","color","file","layers","print","toolbar","grip"];
        var selected=Environment.GetEnvironmentVariable("FLYPIN_PIN_MENU")?.Split(',') ?? all;
        if (selected.Length==0 || selected.Except(all).Any()) throw new ArgumentException("Unknown menu case");
        pinSession=new PinSessionSettings(false,false);
        using var raw=new SKBitmap(320,180,SKColorType.Bgra8888,SKAlphaType.Premul);
        raw.Erase(SKColors.CadetBlue);
        byte[] png=EditorInkRenderer.Png(raw);
        await using var cast=new PinMenuCast();
        foreach (var id in selected)
        {
            PinWindow pin;
            if (id=="live") pin=PinWindow.FromWindow(raw,new PixelRect(0,0,320,180),Report);
            else if (id=="gif")
            {
                var gif=GifFrames.Open(Convert.FromHexString("47494638396102000100800000FF000000FF00"+
                    "21F904000A0000002C0000000002000100000202040A00"+
                    "21F904000A0000002C00000000020001000002024C0A003B")) ?? throw new IOException("GIF");
                pin=new PinWindow(gif.Decode(0),Report,frames:gif);
            }
            else if (id=="file")
            {
                var item=Path.Combine(Root,"示例.txt");
                File.WriteAllText(item,"FlyPin");
                pin=new PinWindow([item],Report,_=>throw new IOException("Unexpected file action"));
            }
            else if (id is "text" or "color") pin=new PinWindow(id=="text"?"周五完成标注与复核":"#4688ED",Report);
            else pin=PinWindow.FromReview(png,[],Report);
            AddPin(pin);
            var live=id=="live"?pin.Follow(cast,new PixelRect(0,0,320,180),new PixelSize(320,180)):null;
            try
            {
                await Task.Delay(90);
                if (id=="layers")
                {
                    pin.PrepareMenuDocument();
                    pin.TransformSelect("更多操作","保存可编辑副本…");
                    await UntilText(()=>pinEditor?.IsVisible==true,"layer editor");
                    var dialog=pinEditor!;
                    await dialog.pendingPreview;
                    Check(dialog.editableBytes!=null && dialog.LayerNotice.IsVisible && dialog.Owner==pin,
                        "F04-20 layer copy opens from More separately from original");
                    dialog.Folder.Text=Root;
                    dialog.Stem.Text="可编辑菜单";
                    dialog.Save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await UntilText(()=>pinEditor==null,"save layer copy");
                    var path=Path.Combine(Root,"可编辑菜单.flypin");
                    await OpenImageAsync(path);
                    var recovered=pins.Single(p=>p!=pin);
                    Check(recovered.IsVisible && app.Windows.Contains(recovered) &&
                        recovered.Png().SequenceEqual(pin.Png()),"F04-20 reopened transformed view matches visible result");
                    recovered.CheckMenuDocument();
                }
                else if (id=="print")
                {
                    var draft=new SKBitmap(103,51,SKColorType.Bgra8888,SKAlphaType.Premul);
                    draft.Erase(SKColors.Gold);
                    SetSource(draft);
                    int calls=0;
                    bool selectedPin=true;
                    TestPrintConfirmation=(owner,pixels,layout)=>
                    {
                        calls++;
                        selectedPin &= owner==pin && layout==null && pixels.Width==320 && pixels.Height==180 &&
                            pixels.GetPixel(51,27)==SKColors.CadetBlue;
                        return false;
                    };
                    pin.TransformPress(Key.P,KeyModifiers.Control);
                    pin.TransformSelect("更多操作","打印…");
                    Check(selectedPin && calls==2 && !printBusy && source==draft && source.GetPixel(51,27)==SKColors.Gold &&
                        pin.IsVisible && pin.IsEnabled && !IsVisible && pinEditor==null,
                        "F04-21 Ctrl+P and More print B, confirmation cancellation leaves A and B intact");
                }
                else if (id is "toolbar" or "grip") await pin.CheckMenuInk(id);
                else await pin.CheckMenuLayout(id);
            }
            finally
            {
                TestPrintConfirmation=null;
                pinEditor?.Close();
                foreach (var p in pins.ToArray()) p.ExitSession(false);
                if (live!=null) await live;
            }
        }
    }
}

internal sealed partial class PinWindow
{
    private static void MenuEvidence(Control control,string id)
    {
        control.UpdateLayout();
        var size=PixelSize.FromSize(control.Bounds.Size,1);
        if (size.Width<15 || size.Height<20) throw new IOException(id+" not laid out "+size);
        using var result=new RenderTargetBitmap(size,new Vector(96,96));
        result.Render(control);
        using var stream=File.Create(Path.Combine(Root,id+".png"));
        result.Save(stream,new PngBitmapEncoderOptions());
    }

    internal async Task CheckMenuLayout(string id)
    {
        var view=(Border)Content!;
        var menu=view.ContextMenu!;
        menu.Open(view);
        try
        {
            await Task.Delay(75);
            static string Labels(IEnumerable<object?> controls)=>string.Join("/",controls.OfType<Control>()
                .Where(c=>c.IsVisible).Select(c=>c is MenuItem item?item.Header as string:"|"));
            string prefix=id switch {
                "text"=>"复制原文/|/", "color"=>"复制色值/|/", "file"=>"文件操作/|/",
                "gif"=>"识别/翻译/翻译为/|/转为图片贴图/暂停动图/",
                "live"=>"识别/翻译/翻译为/|/转为图片贴图/",
                _=>"识别/翻译/翻译为/|/"
            };
            string expected=prefix+"图像处理/复制当前图像/当前图像另存为…/更多操作/|/"+
                (id=="image"?"标注/隐藏标注/":"")+"窗口阴影/窗口置顶/隐藏其他贴图/|/移动到贴图组/缩略图模式/设置标题/锁定/关闭/销毁";
            var actual=Labels(menu.Items);
            Check(menu.IsOpen && actual==expected,"F04-16 "+id+" "+actual);
            MenuEvidence(menu,"menu-"+id);
            MenuItem Item(string label)=>menu.Items.OfType<MenuItem>().Single(i=>i.Header as string==label);
            Check(Item("图像处理").IsEnabled==(id is not ("live" or "file")) &&
                Item("缩略图模式").IsEnabled==(id is not ("live" or "file")) &&
                Item("窗口阴影").IsChecked && Item("窗口置顶").IsChecked && !Item("锁定").IsChecked &&
                !Item("隐藏其他贴图").IsChecked && Item("移动到贴图组").Items.Count>=3,
                $"F04-16 {id} shadow={shadowItem.IsChecked} top={topItem.IsChecked} lock={lockItem.IsChecked} "+
                $"solo={solo.IsChecked} groups={groupsItem.Items.Count} effects={effectsMenu?.IsEnabled} crop={cropMenu?.IsEnabled}");
            var more=Labels(Item("更多操作").Items);
            Check(more.StartsWith("快速保存/打印…/鼠标穿透/|/",StringComparison.Ordinal) &&
                (layerOutput==null || layerOutput.IsEnabled==(id=="image")),
                "F04-16 "+id+" legacy More order then secondary features");
            if (id is "gif" or "image" or "live")
                Check(Labels(Item("识别").Items)=="文字/二维码 / 条码" &&
                    Labels(Item("翻译为").Items)==string.Join("/",LanguageService.Names),"F04-16 "+id+" recognition and target languages");
            if (id is not ("file" or "live"))
                Check(Labels(Item("图像处理").Items)=="向右旋转/向左旋转/水平翻转/垂直翻转/黑白/反色/提高亮度/降低亮度/重置处理/|/复制原图/原图另存为…/原始大小/切换原始视图    中键",
                    "F04-16 "+id+" effects group and original commands");
            if (id=="image")
                Check(!Item("标注").IsChecked && !Item("隐藏标注").IsEnabled,"F04-16 blank image cannot hide marks");
        }
        finally { menu.Close(); }
        if (id=="gif")
        {
            TransformPress(Key.Space);
            Check(toggle?.Header as string=="播放动图","F04-16 pause changes the GIF action");
            TransformPress(Key.F);
            RefreshPinMenu();
            Check(freeze?.IsVisible==false && toggle?.IsVisible==false && editInk?.IsVisible==true && layerOutput?.IsEnabled==true,
                "F04-16 freeze restores still-image menu");
        }
        if (id is "text" or "color")
        {
            var size=SnapshotSize;
            TransformPress(Key.D1);
            Check(SnapshotSize==new PixelSize(size.Height,size.Width) && textCard?.IsVisible==false && picture?.IsVisible==true,
                "F04-16 "+id+" card processing keeps original text payload");
            TransformPress(Key.D0);
            Check(SnapshotSize==size && textCard?.IsVisible==true && picture?.IsVisible==false,"F04-16 "+id+" reset restores card");
        }
    }

    internal void PrepareMenuDocument()
    {
        CommitInk([new PinMark(PinTool.Box,0xff4488bb,5,[new(26,32),new(83,101)])]);
        SetEffects(new PinTransform(3,true,true,false,1,new PinCrop(12,10,144,282)));
        ResizeTo(.5);
    }

    internal void CheckMenuDocument()
    {
        Check(effects==new PinTransform(3,true,true,false,1,new PinCrop(12,10,144,282)) &&
            zoom==.5 && marks.Length==1 && marks[0].Tool==PinTool.Box && marks[0].Width==5 && !inkHidden,
            "F04-20 editable copy retains crop, orientation, filters, zoom, annotation");
        var previous=Png();
        CommitInk([marks[0].Move(22,16,bitmap!.PixelSize)]);
        Check(!Png().SequenceEqual(previous),"F04-20 reopened mark still editable");
    }

    internal async Task CheckMenuInk(string id)
    {
        CommitInk([new PinMark(PinTool.Box,0xff4488bb,5,[new(26,32),new(83,101)])]);
        var originalPixels=Png();
        TransformPress(Key.Space);
        await Task.Delay(115);
        var bar=palette?.Child ?? throw new IOException("Palette missing");
        Button ButtonFor(string label)=>bar.GetVisualDescendants().OfType<Button>().Single(
            b=>AutomationProperties.GetName(b)==label);
        if (id=="grip")
        {
            var grip=ButtonFor("拖动工具栏");
            var top=grip.GetPresentationSource()?.RootVisual ?? throw new IOException("Palette detached");
            var point=grip.TranslatePoint(new Point(8,9),top)!.Value;
            using var mouse=new Pointer(709,PointerType.Mouse,true);
            var before=(palette!.HorizontalOffset,palette.VerticalOffset);
            grip.RaiseEvent(new PointerPressedEventArgs(grip,mouse,top,point,1,
                new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),0,1));
            point+=new Vector(28,-21);
            grip.RaiseEvent(new PointerEventArgs(PointerMovedEvent,grip,mouse,top,point,2,
                new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.Other),0));
            grip.RaiseEvent(new PointerReleasedEventArgs(grip,mouse,top,point,3,
                new(0,PointerUpdateKind.LeftButtonReleased),0,MouseButton.Left));
            Check(before!=(palette.HorizontalOffset,palette.VerticalOffset) && mouse.Captured==null && palette.IsOpen &&
                Png().SequenceEqual(originalPixels),"F04-22 grip motion offsets popup only and releases capture");
            TransformPress(Key.Space);
            return;
        }
        RefreshPinMenu();
        Check(editInk?.IsChecked==true && hideInk?.IsEnabled==true && hideInk.IsChecked==false,
            "F04-22 active annotation menu checked");
        MenuEvidence(bar,"toolbar");
        foreach(var (name,entries,choose,toolName) in new[] {
            ("矩形","矩形/椭圆/聚光灯/局部放大","局部放大","放大倍数"),
            ("画笔","画笔/高亮/荧光笔","高亮","自定义颜色"),
            ("箭头","箭头/折线/曲线","曲线","线宽"),
            ("文字","文字/水印","水印","不透明度 %"),
            ("马赛克","马赛克/实色遮挡","马赛克","块大小") })
        {
            var group=ButtonFor(name).ContextMenu!;
            Press(ButtonFor(name+"选项"));
            await Task.Delay(55);
            var items=group.Items.OfType<MenuItem>().ToArray();
            Check(group.IsOpen && string.Join("/",items.Select(m=>m.Header))==entries,"F04-22 "+name+" group");
            var choice=items.Single(m=>m.Header as string==choose);
            choice.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            group.Close();
            await Task.Delay(30);
            Check(choice.IsChecked && ButtonFor(choose).IsVisible && bar.GetVisualDescendants().OfType<Control>()
                .Any(c=>AutomationProperties.GetName(c)==toolName && c.IsEffectivelyVisible),"F04-22 "+choose+" inline "+toolName);
        }
        MenuEvidence(bar,"toolbar-mosaic");
        Press(ButtonFor("完成   空格"));
        Check(!Editing && !palette!.IsOpen && Png().SequenceEqual(originalPixels),"F04-22 Done excludes both palette rows from output");
        TransformPress(Key.H);
        RefreshPinMenu();
        Check(hideInk!.IsChecked && hideInk.Header as string=="隐藏标注" && !Png().SequenceEqual(originalPixels),
            "F04-22 H hides mark and checkmark retains legacy caption");
        TransformPress(Key.H);
        Check(Png().SequenceEqual(originalPixels),"F04-22 H restores marked view");
    }
}
#endif
