using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using System.IO.Compression;

namespace FlyPin.Desktop;

internal sealed partial class PinWindow
{
    internal void PrepareOutputFixture()
    {
        CommitInk([new PinMark(PinTool.Cover,0xff003366,4,[new(30,18),new(84,42)]),
            new PinMark(PinTool.Highlight,0xff55cc77,3,[new(64.5f,75.25f),new(90,100),new(125,95)])]);
        SetEffects(new PinTransform(1,true,false,false,0,new(6,10,144,288)));
        ResizeTo(.5);
    }

    internal void VerifyOutputFixture()
    {
        if (marks.Length != 2 || marks[1].Points[0] != new MarkPoint(64.5f,75.25f) ||
            effects != new PinTransform(1,true,false,false,0,new(6,10,144,288)) || zoom != .5 || inkHidden)
            throw new IOException("Editable state mismatch");
        var original = Png();
        CommitInk([marks[0].Move(25,0,bitmap!.PixelSize),marks[1]]);
        if (Png().SequenceEqual(original)) throw new IOException("Moving cover did not change pixels");
        History(false);
        if (!Png().SequenceEqual(original)) throw new IOException("Undo did not restore cover");
    }

    internal void ClickOutput(string title)
    {
        var menu = ((Border)Content!).ContextMenu!.ItemsSource!.Cast<MenuItem>()
            .Single(item => item.Header as string == "保存图片");
        menu.Items.Cast<MenuItem>().Single(item => item.Header as string == title)
            .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    }
}

public partial class SaveWindow
{
    private async Task CheckExport(PinWindow pin,string output,string title,string name,
        CancellationToken token,bool cancel = false)
    {
        var parentImage = source;
        string? parentName = Stem.Text;
        byte[] initial = pin.Png();
        pin.ClickOutput(title);
        while (pinEditor == null && preparingPin) await Task.Delay(15,token);
        var editor = pinEditor ?? throw new IOException("No pin editor: "+Message.Text);
        await editor.pendingPreview.WaitAsync(token);
        if (!editor.IsVisible || editor.DesktopActions.IsVisible || editor.SourceActions.IsVisible ||
            editor.GlobalF1.IsVisible || !editor.CancelExport.IsVisible)
            throw new IOException("Pin export window not ready");
        if (cancel) editor.CancelExport.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        else
        {
            editor.Folder.Text = output;
            editor.Stem.Text = name;
            editor.Format.SelectedIndex = 0;
            await editor.pendingPreview.WaitAsync(token);
            await editor.SaveImageAsync();
            if (editor.IsVisible) throw new IOException("Pin save failed: "+editor.Message.Text);
        }
        while (pinEditor != null) await Task.Delay(15,token);
        if (source != parentImage || Stem.Text != parentName || !pin.IsVisible ||
            !pin.Png().SequenceEqual(initial)) throw new IOException("Parent changed");
    }

    private async Task VerifyPinOutput(string output)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var pin = new PinWindow(CopyPreview(source!),Report);
        AddPin(pin);
        pin.PrepareOutputFixture();
        byte[] initial = pin.Png();
        Task Export(string title,string name,bool cancel = false) =>
            CheckExport(pin,output,title,name,timeout.Token,cancel);
        await Export("当前视图另存为…","cancel",true);
        pin.VerifyOutputFixture();
        await Export("原图另存为…","pin-original");
        await Export("当前视图另存为…","pin-view");
        await Export("保存可编辑副本…","pin-layers.flypin");
        pin.Close();
        string path = Path.Combine(output,"pin-layers.flypin");
        var bytes = File.ReadAllBytes(path);
        string imported = Path.Combine(output,"导入副本");
        if (!await LegacyReview.Import(path,imported,timeout.Token) ||
            await LegacyReview.Import(path,imported,timeout.Token))
            throw new IOException("Editable import or deduplication failed");
        string copy = Directory.GetFiles(imported,"*.flypin").Single();
        if (!File.ReadAllBytes(copy).SequenceEqual(bytes)) throw new IOException("Imported bytes changed");
        var seed = LegacyReview.Inspect(path).Seed();
        if (!seed.Baseline.SequenceEqual(initial) || seed.Info.Element("PinVersion") != null)
            throw new IOException("Wrong flattened baseline");
        await OpenImageAsync(copy);
        var restored = pins.Single();
        restored.VerifyOutputFixture();
        if (!restored.Png().SequenceEqual(initial) || !File.ReadAllBytes(copy).SequenceEqual(bytes) || !File.ReadAllBytes(path).SequenceEqual(bytes))
            throw new IOException("Reopened state changed");
        restored.Close();
        var bad = Path.Combine(output,"invalid-layers.flypin");
        File.WriteAllBytes(bad,bytes);
        using (var zip = ZipFile.Open(bad,ZipArchiveMode.Update))
        {
            zip.GetEntry("pin.json")!.Delete();
            using var stream = zip.CreateEntry("pin.json").Open();
            stream.Write("{}"u8);
        }
        try { LegacyReview.OpenPin(bad,false); throw new IOException("Broken layers accepted"); }
        catch (InvalidDataException) { }
    }
}
