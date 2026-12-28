using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private bool failAfterFirstChunk;

    internal async Task CheckSaveRetry(IClassicDesktopStyleApplicationLifetime app)
    {
        if (Portable.Data!=Path.Combine(Root,"env","data") || IsVisible || tray!=null)
            throw new IOException("Isolated retry profile required");
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(14));
        string home=Directory.CreateDirectory(Path.Combine(Root,"保存 测试")).FullName;
        string file=Path.Combine(home,"笔记 中文.png");
        await File.WriteAllTextAsync(file,"before");
        var history=ImageSaveHistory.Load();
        using var image=new SKBitmap(180,100,SKColorType.Bgra8888,SKAlphaType.Premul);
        image.Erase(SKColors.AliceBlue);
        image.SetPixel(0,0,SKColors.DarkGreen);
        async Task Wait(Func<bool> ready)
        {
            while(!ready()) await Task.Delay(20,stop.Token);
        }
        async Task<Window> Dialog(string title)
        {
            Window? Get()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title==title);
            await Wait(()=>Get()!=null);
            await Task.Delay(70,stop.Token);
            return Get() ?? throw new IOException("Lost "+title);
        }
        static Button ButtonAt(Window window,string text) =>
            window.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string==text);
        static void Click(Window window,string label) =>
            ButtonAt(window,label).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var task=ShowImageSave(image,null);
        var editor=(SaveWindow)await Dialog("保存图片");
        editor.copyDialog=(_,_)=>Task.FromResult(false);
        editor.Format.SelectedIndex=0;
        editor.Folder.Text=home;
        editor.Stem.Text="笔记 中文.png";
        editor.Flip(true);
        await editor.pendingPreview.WaitAsync(stop.Token);
        await Wait(()=>editor.Save.IsEnabled && editor.encoded!=null);
        var encoded=editor.encoded;
        bool Draft() => editor.IsVisible && pinEditor==editor && editor.Save.IsEnabled && editor.flipX &&
                        !editor.savingImage && editor.encoded==encoded && !task.IsCompleted && !IsVisible;
        bool Clean() => !Directory.EnumerateFiles(home,".flypin-*.tmp").Any() &&
                        editor.interruptedWrites.Count==0 && ImageSaveHistory.Load().LastFolder==history.LastFolder;
        const string title="保存图片 · 同名文件";
        DateTime when=File.GetLastWriteTimeUtc(file);
        var saving=editor.SaveImageAsync();
        var conflict=await Dialog(title);
        Check(ButtonAt(conflict,"覆盖").IsEnabled,"F03-18 writable destination can request replacement");
        // Same byte length and timestamp: replacing a changed target would lose edits.
        await File.WriteAllTextAsync(file,"edited");
        File.SetLastWriteTimeUtc(file,when);
        Click(conflict,"覆盖");
        await saving.WaitAsync(stop.Token);
        Check(Draft() && Clean() && File.ReadAllText(file)=="edited" && editor.Message.Text!.Contains("已变更"),
            "F03-18 same-size concurrent edit survives overwrite; dialog and layers retained "+editor.Message.Text);
        var attrs=File.GetAttributes(file);
        try
        {
            File.SetAttributes(file,attrs|FileAttributes.ReadOnly);
            saving=editor.SaveImageAsync();
            conflict=await Dialog(title);
            Check(!ButtonAt(conflict,"覆盖").IsEnabled && ButtonAt(conflict,"保留两份").IsEnabled,
                "F03-18 read-only file cannot be overwritten");
            Click(conflict,"取消");
            await saving.WaitAsync(stop.Token);
            Check(Draft() && Clean() && File.ReadAllText(file)=="edited","F03-18 refused overwrite is lossless");
        }
        finally { File.SetAttributes(file,attrs); }
        editor.failAfterFirstChunk=true;
        saving=editor.SaveImageAsync();
        Click(await Dialog(title),"覆盖");
        await saving.WaitAsync(stop.Token);
        Check(Draft() && Clean() && !editor.failAfterFirstChunk && File.ReadAllText(file)=="edited" &&
            editor.Message.Text!.Contains("空间不足"),"F03-18 disk-full error after actual partial write leaves original and exact retry draft");
        string folder=Path.Combine(home,"另存 目录");
        editor.Folder.Text=folder;
        saving=editor.SaveImageAsync();
        Click(await Dialog("创建保存目录"),"取消");
        await saving.WaitAsync(stop.Token);
        Check(Draft() && Clean() && !Directory.Exists(folder),"F03-18 cancelled directory creation writes nothing");
        saving=editor.SaveImageAsync();
        Click(await Dialog("创建保存目录"),"创建目录");
        await saving.WaitAsync(stop.Token);
        await task.WaitAsync(stop.Token);
        string final=Path.Combine(folder,"笔记 中文.png");
        Check(!IsVisible && pinEditor==null && File.ReadAllText(file)=="edited" &&
            Directory.GetFiles(folder).SequenceEqual([final]) && File.ReadAllBytes(final).SequenceEqual(encoded!),
            "F03-07/18 accepted directory and retry deliver original edited PNG exactly once");
        var saved=ImageSaveHistory.Load();
        Check(SameFolder(saved.LastFolder,folder) && saved.LastFormat==".png",
            "F03-07 committed path and format after successful retry only");
        foreach(string bad in new[]{"CON","nul.txt","LPT2","COM².jpg","../image","d:\\test","a:b","a?b","sub/name"})
        {
            try { ValidateStem(bad); throw new InvalidOperationException("Accepted "+bad); }
            catch(IOException) { }
        }
        Check(true,"F03-07 rejects platform-reserved names and path segments");
    }
}
