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
    internal async Task CheckPinList(IClassicDesktopStyleApplicationLifetime app)
    {
        if (Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") || canReactivate || tray!=null ||
            pins.Count!=0 || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Pin list requires a fresh isolated profile without a live tray");
        string[] all=["list","files"];
        var runs=Environment.GetEnvironmentVariable("FLYPIN_PIN_LIST")?.Split(',') ?? all;
        if (runs.Except(all).Any() || runs.Distinct().Count()!=runs.Length)
            throw new ArgumentException("Unknown or repeated pin list case");
        pinSession=new PinSessionSettings(false,false);
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(13));
        Task Wait(Func<bool> condition,string reason)=>InkUndoCase.Until(condition,reason,limit.Token);
        foreach (var run in runs)
        {
            try
            {
                if (run=="files")
                {
                    var items=Enumerable.Range(1,7).Select(i=>Path.Combine(Root,$"附件 {i}.txt")).ToArray();
                    items[2]=Directory.CreateDirectory(Path.Combine(Root,"附件 3")).FullName;
                    for (int i=0;i<items.Length;i++)
                        if (i is not (2 or 5)) File.WriteAllText(items[i],"FlyPin");
                    var outputs=new List<string>();
                    var file=new PinWindow(items,Report,_=>throw new IOException("Unexpected expansion"))
                        { TestPathOutput=outputs.Add };
                    AddPin(file);
                    await Wait(()=>file.IsVisible && file.Bounds.Height>0,"file card");
                    await file.CheckPathSelection(items,outputs,limit.Token);
                    continue;
                }

                // Keep the very same NativeMenu while pins and names change.
                var trayMenu=BuildClassicTrayMenu();
                NativeMenuItem Top(string name)=>trayMenu.Items.OfType<NativeMenuItem>().Single(x=>x.Header==name);
                var list=Top("当前贴图（0）");
                NativeMenuItem[] Entries()=>list.Menu!.Items.OfType<NativeMenuItem>().ToArray();
                var clicked=typeof(NativeMenuItem).GetMethods(BindingFlags.NonPublic|BindingFlags.Instance)
                    .Single(m=>m.Name.EndsWith(".RaiseClicked",StringComparison.Ordinal));
                void Click(NativeMenuItem entry)
                {
                    if (!entry.IsEnabled || !entry.IsVisible) throw new IOException("Unavailable "+entry.Header);
                    clicked.Invoke(entry,null);
                }

                int number=pinNumber+1;
                using var pixels=new SKBitmap(190,96,SKColorType.Bgra8888,SKAlphaType.Premul);
                pixels.Erase(SKColors.Teal);
                var image=new PinWindow(CopyPreview(pixels),Report);
                var text=new PinWindow("周五复核",Report);
                var color=new PinWindow("#3868ED",Report);
                AddPin(image);
                AddPin(text);
                AddPin(color);
                await Wait(()=>Entries().Length==3 && pins.All(p=>p.IsVisible && p.Bounds.Width>0),"cached pin list");
                string original=$"贴图 {number} · 190 × 96";
                Check(list.Header=="当前贴图（3）" && list.IsEnabled &&
                    Entries().Select(x=>x.Header).SequenceEqual(new[]{original,"文字贴图","颜色贴图 · #3868ED"}),
                    "F04-27 initial names in creation order: "+string.Join("/",Entries().Select(x=>x.Header)));

                async Task Rename(string before,string input,bool accept)
                {
                    image.TransformPress(Key.F2);
                    Window? Dialog()=>app.Windows.SingleOrDefault(w=>w.Owner==image && w.Title=="设置标题" && w.IsVisible);
                    await Wait(()=>Dialog()?.GetVisualDescendants().OfType<TextBox>().Any(t=>t.Bounds.Width>0)==true,
                        "F2 pin title dialog");
                    var dialog=Dialog()!;
                    var field=dialog.GetVisualDescendants().OfType<TextBox>().Single();
                    var buttons=dialog.GetVisualDescendants().OfType<Button>().ToArray();
                    if (field.Text!=before || field.AcceptsReturn || !buttons.Any(x=>x.IsDefault && x.Content as string=="确定") ||
                        !buttons.Any(x=>x.IsCancel && x.Content as string=="取消") ||
                        !dialog.GetVisualDescendants().OfType<TextBlock>().Any(x=>x.Text=="贴图标题"))
                        throw new IOException("F2 title, label, prefill or buttons");
                    if (before==original) await Snap(dialog,"pin-list-title");
                    field.Text=input;
                    buttons.Single(x=>accept?x.IsDefault:x.IsCancel).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await Wait(()=>!dialog.IsVisible && image.IsEnabled && CaptureDialog==null,"F2 return to pin");
                }
                const string title="设计稿 · 首屏";
                await Rename(original,"  "+title+"  ",true);
                await Wait(()=>Entries()[0].Header==title,"cached F2 name");
                await Rename(title,"  ",true);
                await Rename(title,"取消后的标题",false);
                Check(image.DisplayTitle==title && Entries()[0].Header==title && !IsVisible,
                    "F04-27 F2 trims, prefills the last title, ignores blank input and cancellation");
                Click(Entries()[0]);
                await Wait(()=>!image.IsVisible && !Entries()[0].IsChecked,"hide renamed item");
                Check(text.IsVisible && color.IsVisible && Entries()[0].Header==title &&
                    Top("隐藏全部贴图").IsEnabled,"F04-27 renamed entry targets its own window while mixed");
                Click(Entries()[0]);
                await Wait(()=>image.IsVisible && Entries()[0].IsChecked,"show renamed item");
                Click(Entries()[1]);
                await Wait(()=>!text.IsVisible && !Entries()[1].IsChecked,"second item hidden");
                Click(Top("隐藏全部贴图"));
                await Wait(()=>pins.All(p=>!p.IsVisible) && Entries().All(i=>!i.IsChecked),"mixed menu hides all");
                Click(Top("显示全部贴图"));
                await Wait(()=>pins.All(p=>p.IsVisible) && Entries().All(i=>i.IsChecked),"same menu shows all");
                Check(Entries()[0].Header==title && list.Header=="当前贴图（3）" && !IsVisible,
                    "F04-27 native menu click routes preserve the F2 title across individual and mixed hide/show");
            }
            finally
            {
                foreach (var pin in pins.ToArray())
                {
                    foreach (var modal in pin.OwnedWindows.ToArray()) modal.Close();
                    pin.ExitSession(false);
                }
                refreshTrayPins=refreshTrayPassThrough=refreshTrayShortcuts=null;
            }
        }
    }
}

internal sealed partial class PinWindow
{
    internal async Task CheckPathSelection(string[] files,List<string> outputs,CancellationToken token)
    {
        Task Wait(Func<bool> condition,string reason)=>InkUndoCase.Until(condition,reason,token);
        var card=(Border)Content!;
        var menu=card.ContextMenu!;
        var ops=menu.Items.OfType<MenuItem>().Single(m=>m.Header as string=="文件操作");
        string reveal=OperatingSystem.IsWindows()?"在资源管理器中查看":OperatingSystem.IsMacOS()?"在访达中查看":"打开所在目录";
        string[] labels=["打开选中项",reveal,"复制选中文件","复制选中路径","复制全部文件","复制全部路径","上一页","下一页"];
        var actions=ops.Items.OfType<MenuItem>().ToArray();
        if (!actions.Select(x=>x.Header as string).SequenceEqual(labels))
            throw new IOException("Unexpected file menu order");
        Border Row(int index)=>card.GetVisualDescendants().OfType<Border>()
            .Single(b=>b.IsEffectivelyVisible && ToolTip.GetTip(b) as string==files[index]);
        async Task Copy(int index,bool all=false)
        {
            menu.Open(card);
            try
            {
                await Wait(()=>menu.IsOpen && ops.IsEffectivelyVisible && ops.Bounds.Width>0,"file menu");
                ops.IsSubMenuOpen=true;
                bool present=index!=5;
                await Wait(()=>ops.IsSubMenuOpen && actions[3].Bounds.Width>0 && actions[0].IsEnabled==present,
                    "file submenu at row "+(index+1));
                if (selected!=index || actions.Take(3).Any(x=>x.IsEnabled!=present) ||
                    actions[6].IsEnabled!=(index==6) || actions[7].IsEnabled!=(index!=6))
                    throw new IOException($"File {index+1} selected={selected}, open={actions[0].IsEnabled}");
                var path=actions[all?5:3];
                if (!path.IsEnabled || !path.IsVisible) throw new IOException("Unavailable path command");
                int count=outputs.Count;
                path.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                if (outputs.Count!=count+1 || outputs[^1]!=(all?string.Join(Environment.NewLine,files):files[index]))
                    throw new IOException("Unexpected path output at "+index);
            }
            finally { menu.Close(); }
        }
        var missing=Row(5);
        if (!missing.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.Text=="找不到文件"))
            throw new IOException("Missing file row not marked");
        using (var input=new InkEditInput(missing,p=>new Point(p.X,p.Y))) input.Click(14,12);
        await Copy(5);
        Check(outputs.Single()==files[5],"F04-31 sixth row missing, file commands disabled, selected path still available");
        TransformPress(Key.PageDown);
        UpdateLayout();
        _=Row(6);
        await Copy(6);
        await Copy(6,true);
        Check(outputs.Count==3,"F04-31 PgDn targets seventh row, all paths include missing row and folder in original order");
        TransformPress(Key.PageUp);
        UpdateLayout();
        _=Row(0);
        await Copy(0);
        Check(outputs.Count==4,"F04-31 PgUp points the path command back to the first file");
    }
}
#endif
