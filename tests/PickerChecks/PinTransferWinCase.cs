#if CLASSIC_NATIVE
using System.Reflection;
using MicroCom.Runtime;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // Exercise both Win32 data converters on our own in-memory object. A
    // private desktop shares the user's clipboard, so never open it here.
    internal async Task CheckPinTransferWin(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        if (!OperatingSystem.IsWindows() || app.MainWindow!=this || !workbench || canReactivate ||
            tray!=null || pins.Count!=0 || registered.Count!=0 || app.Windows.Any(w=>w.IsVisible) ||
            Portable.Data!=Path.Combine(Root,"env","data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Requires a fresh private Windows profile");
        var id=Environment.GetEnvironmentVariable("FLYPIN_PIN_TRANSFER_WIN");
        string kind=id switch {
            "alpha" or "file"=>"image", "multi" or "folder"=>"files",
            "text"=>"text", "color"=>"color", _=>throw new ArgumentException("Unknown Win32 transfer case") };
        var editor=new SaveWindow();
        try
        {
            editor.Show();
            string image=Path.Combine(Root,"半透明 样图.png"),file=Path.Combine(Root,"说明.txt");
            string[]? files=id switch {
                "file"=>[image], "multi"=>[image,file],
                "folder"=>[Directory.CreateDirectory(Path.Combine(Root,"样例 目录")).FullName], _=>null };
            string words=id switch { "text"=>"FlyPin 清单\r\n第二行", "color"=>"#147FC2", _=>"低优先级文字" };
            using var pixels=new SKBitmap(130,90,SKColorType.Bgra8888,SKAlphaType.Premul);
            pixels.Erase(SKColors.Teal);
            pixels.SetPixel(0,0,SKColors.Transparent);
            pixels.SetPixel(70,55,new SKColor(128,64,32,128));
            var png=EditorInkRenderer.Png(pixels);
            if (files?.Contains(image)==true) File.WriteAllBytes(image,png);
            if (files?.Contains(file)==true) File.WriteAllText(file,"FlyPin");
            var platform=Assembly.Load("Avalonia.Win32");
            object Wrap(string name,object data)=>Activator.CreateInstance(platform.GetType("Avalonia.Win32."+name,true)!,
                BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic,null,[data],null)
                ?? throw new IOException("Win32 converter unavailable");
            async Task Transfer()
            {
                using var source=new DataTransfer();
                using var bitmap=new Bitmap(new MemoryStream(png));
                var item=DataTransferItem.CreateText(words);
                if (id is "alpha" or "multi" or "folder") item.SetBitmap(bitmap);
                source.Add(item);
                if (files!=null)
                {
                    foreach (var path in files)
                    {
                        IStorageItem? local=Directory.Exists(path)
                            ? await editor.StorageProvider.TryGetFolderFromPathAsync(new Uri(path))
                            : await editor.StorageProvider.TryGetFileFromPathAsync(new Uri(path));
                        if (local==null) throw new IOException("Test storage unavailable");
                        if (path==files[0]) item.SetFile(local);
                        else source.Add(DataTransferItem.CreateFile(local));
                    }
                }
                using var outbound=(IDisposable)Wrap("DataTransferToOleDataObjectWrapper",source);
                // The inbound converter clones a native COM reference. Keep the
                // private data object leased until all returned media are copied.
                var contract=platform.GetType("Avalonia.Win32.Win32Com.IDataObject",true)!;
                using var lease=(MicroComRuntime.LeasedNativePointerForCall)typeof(MicroComRuntime)
                    .GetMethod(nameof(MicroComRuntime.LeaseNativePointerForCall))!.MakeGenericMethod(contract)
                    .Invoke(null,[outbound])!;
                using var proxy=(IDisposable)MicroComRuntime.CreateProxyFor(contract,lease.IntPtr,false);
                using var received=(IAsyncDataTransfer)Wrap("OleDataObjectToDataTransferWrapper",proxy);
                await editor.PasteFromTransfer(received,files==null ? null : Root);
            }
            await Transfer();
            await Task.Yield();
            Check(editor.pins.Count==1 && editor.pins[0].IsVisible &&
                editor.pins[0].MatchesPinContent(kind,files,words),
                $"F04-29 {id} Windows OLE -> {kind} after disposal, {editor.Message.Text}");
        }
        finally { editor.EndRoute(); }
    }
}
#endif
