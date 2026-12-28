using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FlyPin.Core;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private sealed partial class PreferenceEditor
    {
        internal async Task ChangeHistoryCaps(int images, int areas)
        {
            original = new PreferenceDraft { History = HistorySettings.Read(Data), Regions = HistorySettings.Read(Data,true) };
            draft = original.Copy() with { History = images, Regions = areas };
            draft.Validate();
            await CommitPreferences(_ => throw new IOException("Unexpected login action"));
        }
    }

    internal async Task VerifyRetention(IClassicDesktopStyleApplicationLifetime app, CancellationToken token)
    {
        void Check(bool ok,string text) => ClassicDesktopCheck.Check(ok,text);
        string data = Portable.Data;
        if (data != Path.Combine(ClassicDesktopCheck.Root,"env","data")) throw new IOException("Expected private data");
        var output = Directory.CreateDirectory(Path.Combine(ClassicDesktopCheck.Root,"export")).FullName;
        var old = DateTime.UtcNow.AddDays(-5);
        using var image = new SKBitmap(80,60,SKColorType.Bgra8888,SKAlphaType.Premul);
        image.Erase(SKColors.DarkGreen);
        using var encoded = image.Encode(SKEncodedImageFormat.Png,100);
        byte[] png = encoded.ToArray();
        string Example(string file,bool managed=true)
        {
            string path = Path.Combine(output,file);
            File.WriteAllBytes(path,png);
            File.SetLastWriteTimeUtc(path,old);
            if (managed) CaptureArchiveRetention.Record(data,path,30);
            return path;
        }
        string expired = Example("已过期.png"), changed = Example("已被修改.png"), external = Example("其他程序.png",false);
        byte[] replacement = [..png,1,2,3];
        File.WriteAllBytes(changed,replacement);
        File.SetLastWriteTimeUtc(changed,old);
        Check(CaptureArchiveOptions.Read().KeepDays==0,"F03-22 no retention limit by default");
        async Task Save(string name,int days,string folder)
        {
            new CaptureArchiveOptions(true,ArchiveTrigger.Save,folder,name,false,days).Store();
            var ticket = NewArchiveTicket() ?? throw new IOException("Expected archive action");
            ticket.Save(ArchiveTrigger.Save,image);
            while (pendingArchives!=0) await Task.Delay(20,token);
        }
        await Save("关闭清理.png",0,output);
        Check(File.Exists(expired) && File.Exists(Path.Combine(output,"关闭清理.png")),"F03-22 keep all when off");
        await Save("写入失败.png",1,Path.Combine(external,"child"));
        Check(File.Exists(expired) && File.ReadAllBytes(external).SequenceEqual(png),"F03-22 failed export preserves eligible capture");
        await Save("新留存.png",1,output);
        Check(!File.Exists(expired) && File.Exists(Path.Combine(output,"新留存.png")),"F03-22 successful capture prunes eligible file");
        Check(File.ReadAllBytes(changed).SequenceEqual(replacement) && File.ReadAllBytes(external).SequenceEqual(png),
            "F03-22 modified and unrelated PNGs protected");
        string imported = Path.Combine(data,"capture-regions.txt");
        const string source = "10,20,80,60\n";
        File.WriteAllText(imported,source);
        var history = Path.Combine(data,"history");
        await LegacyReview.Archive(data,image,null,token);
        var item = LegacyReview.Scan(history,token).Item1.Single();
        string exported = Path.Combine(output,"手动备份.flypin");
        File.Copy(item.Path,exported);
        var copy = File.ReadAllBytes(exported);
        ClearLocalHistory();
        await Task.Delay(120,token);
        var dialog = app.Windows.Single(w=>w.Title=="清除本地记录" && w.IsVisible);
        var fields = dialog.GetVisualDescendants().OfType<CheckBox>().ToArray();
        fields[0].IsChecked = fields[1].IsChecked = true;
        dialog.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string=="清除所选记录")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        for (int n=0; n<120 && !File.Exists(Path.Combine(data,RegionHistory.FileName)); n++) await Task.Delay(20,token);
        Check(File.Exists(Path.Combine(data,RegionHistory.FileName)) &&
            !File.Exists(item.Path) && !new RegionHistoryStore(data).Read(100).Any(),
            "F05-06 clear local content and areas together");
        Check(File.ReadAllBytes(exported).SequenceEqual(copy) && File.ReadAllText(imported)==source &&
            File.ReadAllBytes(external).SequenceEqual(png),"F05-06 exported files and migration source unchanged");
    }

    internal async Task VerifyRecall(IClassicDesktopStyleApplicationLifetime app, CancellationToken token)
    {
        string data = Portable.Data;
        if (data != Path.Combine(ClassicDesktopCheck.Root,"env","data")) throw new IOException("Use a private profile");
        void Check(bool ok,string text) => ClassicDesktopCheck.Check(ok,text);
        Check(HistorySettings.Read(data)==100 && HistorySettings.Read(data,true)==100,"F05-05 initial caps");
        var screen = new PixelRect(0,0,1024,640);
        var space = new RegionSpace(screen,screen.Size,[screen],"win");
        var older = new PixelRect(52,54,120,110);
        var last = new PixelRect(150,130,325,210);
        var source = Path.Combine(data,"capture-regions.txt");
        const string legacy = "52,54,120,110\n";
        File.WriteAllText(source,legacy);
        Check(RegionHistory.Load(data,space).Areas.SequenceEqual([older]),"F01-30 legacy rectangle");
        var mask = new CaptureShape(CaptureShapeMode.Ellipse,last.Size,[]);
        var v2 = new RegionHistoryStore(data);
        v2.Remember(space.Entry(last).Stored with {Shape=mask.Encode()},100);
        v2.Remember(space.Entry(last).Stored,100);
        var edit = new PreferenceEditor(this,new ClassicPreferences());
        foreach (var (content,positions) in new[] {(1,0),(0,1),(99999,100),(100,99999),(100,100)})
        {
            await edit.ChangeHistoryCaps(content,positions);
            Check(HistorySettings.Read(data)==content && HistorySettings.Read(data,true)==positions,
                $"F05-05 independent disk values {content} and {positions}");
            if (positions == 0)
            {
                var before = File.ReadAllBytes(Path.Combine(data,RegionHistory.FileName));
                await RegionHistory.Remember(data,space.Entry(older));
                Check(RegionHistory.Load(data,space).Areas.Length==0 &&
                    before.SequenceEqual(File.ReadAllBytes(Path.Combine(data,RegionHistory.FileName))),"F01-30 disabled preserves file");
            }
            if (positions == 1) Check(RegionHistory.Load(data,space).Areas.SequenceEqual([last]),"F01-30 cap 1");
        }
        Check(RegionHistory.Load(data,space).Areas.SequenceEqual([last,older]),"F01-30 mask and rectangle share one position");
        using var frame = new SKBitmap(screen.Width,screen.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
        frame.Erase(SKColors.Crimson);
        SelectionDelivery? delivered = null;
        await UseSelection(frame,screen,last,null,false,null,space:space,shape:mask,
            directAction:RegionAction.Edit,deliver:result=>delivered=result);
        using (delivered) Check(delivered!=null && delivered.Image.GetPixel(0,0).Alpha==0 &&
            delivered.Image.GetPixel(150,95)==SKColors.Crimson,"F05-04 first capture still masked");
        Check(v2.Read(100).Select(r=>r.Shape).All(s=>s==null) && File.ReadAllText(source)==legacy,
            "F05-04 remembers only bounds and keeps migration source");
        var stored = LegacyReview.Scan(Path.Combine(data,"history"),token).Item1.Single();
        byte[] original = File.ReadAllBytes(stored.Path);
        frame.Erase(SKColors.Teal);
        var region = await RegionPicker.CheckRecallWindow(app,frame,screen,RegionHistory.Load(data,space),last,older,token);
        delivered = null;
        await UseSelection(frame,screen,region,null,false,null,space:space,directAction:RegionAction.Edit,deliver:x=>delivered=x);
        using (delivered) Check(delivered!=null && delivered.Image.GetPixel(0,0)==SKColors.Teal &&
            delivered.Image.GetPixel(150,95)==SKColors.Teal && original.SequenceEqual(File.ReadAllBytes(stored.Path)),
            "F05-03 fresh pixels from current frame and intact historical capture");
        using var archived = SKBitmap.Decode(stored.WorkbenchData().Seed.Baseline);
        Check(archived.GetPixel(0,0).Alpha==0 && archived.GetPixel(150,95)==SKColors.Crimson,"F05-04 original remains an ellipse");
    }
}

internal sealed partial class RegionPicker
{
    internal static async Task<PixelRect> CheckRecallWindow(IClassicDesktopStyleApplicationLifetime app, SKBitmap frame,
        PixelRect screen, RegionHistory history, PixelRect last, PixelRect older, CancellationToken stop)
    {
        void Check(bool ok,string step) => ClassicDesktopCheck.Check(ok,step);
        CaptureShape? mask = null;
        RegionAction? chosen = null;
        var result = Select(frame,screen,picked:x=>mask=x,action:x=>chosen=x,history:history,revoked:stop);
        Window? Host() => app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="选择截图区域");
        while (Host()==null && !result.IsCompleted) await Task.Delay(15,stop);
        var host = Host() ?? throw new IOException("No region selector");
        try
        {
            await Task.Delay(100,stop);
            var p = host.GetVisualDescendants().OfType<RegionPicker>().Single();
            void Press(Key key,KeyModifiers mods=KeyModifiers.None) =>
                p.RaiseEvent(new KeyEventArgs { Key=key,KeyModifiers=mods,RoutedEvent=KeyDownEvent });
            Press(Key.R);
            Check(p.recalled==last && p.mode==CaptureShapeMode.Rectangle && p.shape==null && p.Child?.IsVisible==true,
                "F05-04 R stages the bounding rectangle with toolbar");
            Press(Key.R);
            Check(p.recalled==older,"F01-30 R traverses older positions");
            Press(Key.R,KeyModifiers.Shift);
            Check(p.recalled==last,"F01-30 Shift R returns to newer position");
            p.UseTool(PinTool.Arrow);
            var layer = p.ink ?? throw new IOException("missing layer");
            Check(layer.Begin(new(180,160)) && layer.End(new(236,221)),"F01-30 draw before switching");
            p.UseTool(null);
            async Task Answer(string label)
            {
                Press(Key.R);
                await Task.Delay(125,stop);
                var confirm = app.Windows.Single(w=>w.Title=="切换选区" && w.IsVisible);
                confirm.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string==label)
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                for (int i=0; i<50 && p.reviewingText; i++) await Task.Delay(20,stop);
            }
            await Answer("否");
            Check(p.recalled==last && p.ink?.Marks.Length==1 && p.regionIndex==0,"F01-30 decline keeps markup and index");
            await Answer("是");
            Check(p.recalled==older && p.ink==null && p.regionIndex==1,"F01-30 accept removes markup once");
            Press(Key.R);
            Press(Key.Enter);
            Check(await result.WaitAsync(stop)==last && mask==null && chosen==RegionAction.Copy,
                "F05-03 wrap, accept rectangle and route to copy");
            return last;
        }
        finally { if (host.IsVisible) host.Close(); }
    }
}
