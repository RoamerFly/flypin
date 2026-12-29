#if CLASSIC_NATIVE
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckJoinFlow(IClassicDesktopStyleApplicationLifetime app)
    {
        if (app.MainWindow != this || IsVisible || canReactivate || source!=null || tray!=null ||
            !workbench || !CanJoin || registered.Count!=0 || Portable.Data!=Path.Combine(Root,"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any()) throw new IOException("Fresh profile required");
        string part=Environment.GetEnvironmentVariable("FLYPIN_JOIN_FLOW") ?? "";
        if (part is not ("entry" or "limits")) throw new IOException("Choose one join operation");
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        Task Wait(Func<bool> ok,string reason)=>InkUndoCase.Until(ok,reason,timeout.Token);
        string Make(string name,int width,int height,SKColor color)
        {
            using var image=new SKBitmap(width,height,SKColorType.Bgra8888,SKAlphaType.Premul);
            image.Erase(color);
            image.SetPixel(width-1,height-1,SKColors.Transparent);
            var file=Path.Combine(Root,name+".png");
            File.WriteAllBytes(file,EditorInkRenderer.Png(image));
            return file;
        }
        var a=Make("最后 Z",44,18,SKColors.Orange);
        var b=Make("最先 A",13,38,SKColors.Teal);
        Window? Prompt()=>app.Windows.SingleOrDefault(w=>w.Title=="多图拼接" && w.IsVisible);
        async Task Select(bool trayEntry,string[] images,bool horizontal)
        {
            int calls=0;
            bool valid=false;
            testJoinSelection=options=>
            {
                calls++;
                valid=options.AllowMultiple && options.Title=="打开图片 / 多图拼接" && IsVisible!=trayEntry &&
                    options.FileTypeFilter?.Single().Patterns?.Contains("*.tiff")==true && Prompt()==null;
                return images;
            };
            if (trayEntry)
            {
                var item=BuildClassicTrayMenu().Items.OfType<NativeMenuItem>()
                    .Single(i=>i.Header=="打开图片 / 多图拼接…");
                typeof(NativeMenuItem).GetMethods(BindingFlags.NonPublic|BindingFlags.Instance)
                    .Single(m=>m.Name.EndsWith(".RaiseClicked",StringComparison.Ordinal)).Invoke(item,null);
            }
            else
            {
                var button=workbenchCommands["多图拼接…"];
                if (!IsVisible || !button.IsEffectivelyEnabled) throw new IOException("Missing workbench join command");
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            await Wait(()=>calls==1 && (images.Length==0 ? !joiningImages :
                Prompt()?.GetVisualDescendants().OfType<Button>().Any(x=>x.IsDefault && x.Bounds.Width>0)==true),
                "first the picker, then the choice");
            if (!valid || IsVisible==trayEntry) throw new IOException("Unexpected window or file filter");
            if (images.Length==0) return;
            var dialog=Prompt()!;
            var buttons=dialog.GetVisualDescendants().OfType<Button>().ToArray();
            var yes=buttons.Single(x=>x.Content as string=="是");
            var no=buttons.Single(x=>x.Content as string=="否");
            if (Math.Abs(dialog.ClientSize.Width-410)*dialog.RenderScaling>1.001 || dialog.CanResize || !yes.IsDefault || !no.IsCancel ||
                yes.Width!=85 || no.Width!=76 || no.Bounds.X>=yes.Bounds.X || dialog.ShowInTaskbar ||
                !dialog.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.Text=="纵向拼接？选择“否”可横向拼接。") ||
                dialog.GetVisualDescendants().OfType<ListBox>().Any()) throw new IOException($"Unexpected choice layout {dialog.ClientSize}, {no.Bounds} {yes.Bounds}, {dialog.ShowInTaskbar}");
            if (part=="entry" && images.Length==1) await Snap(dialog,"join-choice");
            (horizontal ? no : yes).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Wait(()=>!dialog.IsVisible,"close direction question");
        }
        try
        {
            if (part=="entry")
            {
                await Select(true,[],false);
                Check(!IsVisible && !joiningImages && source==null && Prompt()==null,
                    "F06-20 cancel from hidden tray leaves workbench and choice hidden");
                await Select(true,[a],false);
                await Wait(()=>!joiningImages && IsVisible && source!=null,"one file reaches workbench");
                Check(source is { Width:44,Height:18 } && source.GetPixel(12,9)==SKColors.Orange &&
                    source.GetPixel(43,17)==SKColors.White && CaptureDialog==null && !classicImageSave,
                    "F06-20 tray single file, choose Yes and open workbench with alpha flattened on white");
                await pendingPreview.WaitAsync(timeout.Token);
                await Select(false,[a,b,a],true);
                await Wait(()=>!joiningImages && source?.Width==101,"three delivered panels");
                var output=source!;
                for (int y=0;y<38;y++)
                    for (int x=0;x<101;x++)
                    {
                        bool mid=x>=44 && x<57;
                        int rel=x-(x<44?0:mid?44:57);
                        var expected=mid ? (rel==12 && y==37 ? SKColors.White : SKColors.Teal) :
                            y>=18 || (y==17 && rel==43) ? SKColors.White : SKColors.Orange;
                        if (output.GetPixel(x,y)!=expected) throw new IOException($"Join mismatch {x},{y}");
                    }
                File.WriteAllBytes(Path.Combine(Root,"join.png"),EditorInkRenderer.Png(output));
                Check(output.Height==38 && IsVisible && !classicImageSave && CaptureDialog==null,
                    "F06-20/21 workbench No, retains order and duplicate, 3838 pixels, both seams, padding and transparency");
                return;
            }
            CheckJoinSize(32000,1000);
            CheckJoinSize(1000,32000);
            CheckJoinSize(8000,4000);
            Check(true,"F06-21 exact 32000 on each axis and 32 million area accepted by production bounds");
            Show();
            SetSource(DesktopCapture.ReadImage(a));
            await pendingPreview.WaitAsync(timeout.Token);
            var before=source;
            var broken=Path.Combine(Root,"破损.png");
            File.WriteAllBytes(broken,[0,1,2]);
            async Task Refuse(string[] selection,bool horizontal,string message)
            {
                await Select(false,selection,horizontal);
                await Wait(()=>Prompt()?.GetVisualDescendants().OfType<TextBlock>()
                    .Any(t=>t.Text?.Contains(message)==true)==true,"expected visible error "+message);
                var ok=Prompt()!.GetVisualDescendants().OfType<Button>().Single(x=>x.IsDefault);
                ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Wait(()=>!joiningImages && CaptureDialog==null,"return to original");
                Check(source==before && source?.GetPixel(4,4)==SKColors.Orange && IsVisible,
                    "F06-21 visible rejection and original retained "+message);
            }
            await Refuse([a,broken,b],false,"破损.png");
            await Refuse([Make("高",1,31983,SKColors.Lime),a],false,"32000");
            await Refuse([Make("宽",31957,1,SKColors.Lime),a],true,"32000");
            await Refuse([Make("八千",8000,1,SKColors.Blue),Make("四千",1,4000,SKColors.Teal)],false,"3200 万");
        }
        finally { testJoinSelection=null; Hide(); }
    }
}
#endif
