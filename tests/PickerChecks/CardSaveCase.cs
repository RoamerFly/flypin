#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckCardSave(IClassicDesktopStyleApplicationLifetime app)
    {
        if (Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") || canReactivate || tray!=null ||
            IsVisible || pins.Count!=0 || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Card save requires a fresh, detached test profile");
        string[] all=["text","color","files"];
        var runs=Environment.GetEnvironmentVariable("FLYPIN_CARD_SAVE")?.Split(',') ?? all;
        if (runs.Except(all).Any() || runs.Distinct().Count()!=runs.Length)
            throw new ArgumentException("Unknown or repeated card save case");
        pinSession=new PinSessionSettings(false,false);
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(14));
        Task Wait(Func<bool> ready,string reason)=>InkUndoCase.Until(ready,reason,limit.Token);
        const string words="FlyPin 复核记录\n第二行   A-120";
        const string color="#3F8B72";
        foreach (string name in runs)
        {
            PinWindow pin;
            if (name=="files")
            {
                string folder=Directory.CreateDirectory(Path.Combine(Root,"sample-files")).FullName;
                var files=Enumerable.Range(1,8).Select(i=>Path.Combine(folder,$"文档-{i:00}.txt")).ToArray();
                foreach (var path in files) File.WriteAllText(path,"FlyPin");
                pin=new PinWindow(files,Report,_=>throw new IOException("Unexpected expansion"));
            }
            else pin=new PinWindow(name=="color"?color:words,Report);
            try
            {
                AddPin(pin);
                var shell=(Border)pin.Content!;
                var body=(Control)shell.Child!;
                await Wait(()=>pin.IsVisible && body.Bounds.Width>0,name+" surface");
                if (name=="files") pin.TransformPress(Key.PageDown);
                var size=pin.SnapshotSize;
                await Wait(()=>Math.Abs(body.Bounds.Height*pin.RenderScaling-size.Height)<=1.1,
                    name+" visible page");
                var menu=shell.ContextMenu!;
                var save=menu.Items.OfType<MenuItem>().Single(m=>m.Header as string=="当前图像另存为…");
                if (save.InputGesture is not { Key:Key.S,KeyModifiers:KeyModifiers.Control })
                    throw new IOException("Missing classic Ctrl+S gesture");
                var route=pin.ExportPin ?? throw new IOException("No card exporter");
                var calls=new List<(PinWindow,PinOutput)>();
                pin.ExportPin=(owner,mode)=>{ calls.Add((owner,mode)); route(owner,mode); };
                async Task<SaveWindow> AwaitSave(int index)
                {
                    await Wait(()=>pinEditor is { IsVisible:true } page && page.Save.IsEnabled,name+" save dialog");
                    var dialog=pinEditor!;
                    if (calls.Count!=index || calls[^1]!=(pin,PinOutput.View) || !dialog.classicImageSave ||
                        dialog.Owner!=pin || !app.Windows.Contains(dialog) || dialog.editableBytes!=null ||
                        dialog.source?.Width!=size.Width || dialog.source.Height!=size.Height)
                        throw new IOException(name+" wrong view, owner or physical size");
                    return dialog;
                }

                // A non-opaque preview checks the window alpha outside the card
                // visual. Cancel this probe, then save the ordinary view once.
                pin.ApplyPreferences(pinSession with { PinOpacity=80 });
                pin.TransformPress(Key.S,KeyModifiers.Control);
                var probe=await AwaitSave(1);
                Check(probe.source!.GetPixel(24,24).Alpha==204,
                    "F04-32 "+name+" Ctrl+S opens current card with 80% window opacity");
                probe.Close();
                await Wait(()=>pinEditor==null && pin.IsEnabled && !preparingPin,name+" cancel");
                pin.ApplyPreferences(pinSession);
                string target=Path.Combine(Root,name+".png");
                if (!pin.IsVisible || File.Exists(target)) throw new IOException("Cancel saved or closed the pin");

                // Render the live Viewbox independently of the export methods.
                pin.UpdateLayout();
                var card=body as Viewbox ?? body.GetVisualDescendants().OfType<Viewbox>().Single(v=>v.IsEffectivelyVisible);
                string?[] labels=card.GetVisualDescendants().OfType<TextBlock>()
                    .Where(t=>t.IsEffectivelyVisible).Select(t=>t.Text).ToArray();
                bool content=name switch
                {
                    "text"=>labels.Contains(words),
                    "color"=>labels.Contains(color) && labels.Contains("rgb(63, 139, 114)"),
                    _=>labels.Contains("2/2 页") && labels.Contains("文档-07.txt") &&
                       labels.Contains("文档-08.txt") && !labels.Contains("文档-01.txt") && size==new PixelSize(420,160)
                };
                if (!content) throw new IOException("Wrong visible card: "+string.Join(" / ",labels));
                string reference=Path.Combine(Root,name+"-view.png");
                using (var view=new RenderTargetBitmap(size,new Vector(96*size.Width/card.Bounds.Width,96*size.Height/card.Bounds.Height)))
                {
                    view.Render(card);
                    using var stream=File.Create(reference);
                    view.Save(stream,new PngBitmapEncoderOptions());
                }

                menu.Open(shell);
                try
                {
                    await Wait(()=>menu.IsOpen && save.IsEffectivelyVisible && save.IsEnabled,name+" context menu");
                    save.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                }
                finally { if (menu.IsOpen) menu.Close(); }
                var dialog=await AwaitSave(2);
                dialog.Folder.Text=Root;
                dialog.Stem.Text=name;
                dialog.Format.SelectedIndex=0;
                dialog.UpdatePreview();
                await dialog.pendingPreview.WaitAsync(limit.Token);
                dialog.Save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Wait(()=>pinEditor==null && File.Exists(target),name+" PNG commit");
                using var expected=SKBitmap.Decode(reference);
                using var saved=SKBitmap.Decode(target);
                if (saved.Width!=size.Width || saved.Height!=size.Height || expected.Width!=size.Width ||
                    expected.Height!=size.Height) throw new IOException("Card saved at wrong dimensions");
                for (int y=0;y<size.Height;y++)
                for (int x=0;x<size.Width;x++)
                {
                    var a=expected.GetPixel(x,y);
                    var b=saved.GetPixel(x,y);
                    if (a!=b) throw new IOException($"{name} pixel ({x},{y}) expected {a} saved {b}");
                }
                if (name=="color" && saved.GetPixel(170,84)!=new SKColor(63,139,114))
                    throw new IOException("Missing color swatch");
                Check(pin.IsVisible && !IsVisible && calls.Count==2 && saved.GetPixel(24,24).Alpha==255,
                    $"F04-32 {name} context PNG equals every displayed card pixel ({size.Width}x{size.Height})"+
                    (name=="files"?" on page 2 of 2, documents 07 and 08":""));
            }
            finally
            {
                pinEditor?.Close();
                pin.ExitSession(false);
            }
        }
    }
}
#endif
