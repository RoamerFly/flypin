#if CLASSIC_NATIVE
using System.Buffers.Binary;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckFlatOutput(IClassicDesktopStyleApplicationLifetime app)
    {
        if (app.MainWindow!=this || !workbench || IsVisible || source!=null || tray!=null ||
            Portable.Data!=Path.Combine(Root,"env","data") || testCaptureOutput!=null)
            throw new IOException("Expected isolated workbench");
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(21));
        var token=deadline.Token;
        using var raw=new SKBitmap(260,170);
        using (var canvas=new SKCanvas(raw))
        using (var paint=new SKPaint { Color=SKColors.Teal })
        {
            canvas.Clear(SKColors.Yellow);
            canvas.DrawRect(30,20,200,120,paint);
            paint.Color=SKColors.Magenta;
            canvas.DrawRect(77,54,22,23,paint);
        }
        var marks=new PinMark[] { new(PinTool.Cover,0xff000000,3,[new(60,45),new(119,92)]) };
        using var visible=EditorInkRenderer.Render(raw,marks);
        LoadSelection(visible,raw,marks,null,null);
        Show();
        CropLayer.IsVisible=true;
        ApplyCrop(new PixelRect(30,20,200,120));
        Format.SelectedIndex=0;
        UpdatePreview();
        await pendingPreview.WaitAsync(token);
        using var expected=CurrentPixels() ?? throw new IOException("Missing cropped image");
        Check(expected.Width==200 && expected.Height==120 && expected.GetPixel(52,40)==SKColors.Black &&
            expected.GetPixel(7,7)==SKColors.Teal && !expected.Pixels.Contains(SKColors.Magenta) &&
            !expected.Pixels.Contains(SKColors.Yellow) && uncropped?.GetPixel(82,60)==SKColors.Magenta &&
            uncropped.GetPixel(0,0)==SKColors.Yellow && editorMarks.Length==1,
            "F02-25 marked original retained locally, both concealed regions absent from visible pixels");
        var dest=Directory.CreateDirectory(Path.Combine(Root,"shared")).FullName;
        void Inspect(byte[] bytes,string route)
        {
            // Require one complete PNG without sidecars, appended archives,
            // text, private chunks, embedded profiles or other extra data.
            using var png=SKBitmap.Decode(bytes);
            if (png is not { Width:200,Height:120 } || !png.Pixels.SequenceEqual(expected.Pixels))
                throw new IOException(route+" visible output mismatch "+png?.Width+"x"+png?.Height);
            int offset=8;
            var chunks=new List<string>();
            while (offset<=bytes.Length-12)
            {
                int length=BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(offset,4));
                string type=System.Text.Encoding.ASCII.GetString(bytes,offset+4,4);
                if (length<0 || length>bytes.Length-offset-12 ||
                    type is not ("IHDR" or "sBIT" or "sRGB" or "gAMA" or "pHYs" or "IDAT" or "IEND"))
                    throw new IOException(route+" unexpected data "+type);
                chunks.Add(type);
                offset+=12+length;
                if (type=="IEND") break;
            }
            Check(offset==bytes.Length && chunks.Last()=="IEND" && chunks.First()=="IHDR",
                "F02-25 "+route+" 24000 pixels identical, only "+string.Join(",",chunks));
            File.WriteAllBytes(Path.Combine(Root,route+".png"),bytes);
        }
        try
        {
            byte[]? copy=null;
            testCaptureOutput=bytes=>{copy=bytes; return Task.CompletedTask;};
            var key=new KeyEventArgs { Key=Key.C, RoutedEvent=KeyDownEvent,
                KeyModifiers=OperatingSystem.IsMacOS()?KeyModifiers.Meta:KeyModifiers.Control };
            if (!HandleOutputShortcut(key) || !key.Handled) throw new IOException("No copy action");
            while (copyingImageOutput) await Task.Delay(20,token);
            Inspect(copy ?? throw new IOException("No copy: "+Message.Text),"copy");
            Inspect((await BuildFeedback(0)).Image ?? throw new IOException("Missing feedback"),"feedback");
            var draft=new QuestionWindow(this);
            try { Inspect(draft.FlatAttachment(),"question"); }
            finally { draft.Close(); }
            ExportWorkbench();
            while (pinEditor is not { IsVisible:true }) await Task.Delay(20,token);
            var pane=pinEditor;
            pane.testCaptureOutput=_=>throw new IOException("Unexpected second copy");
            pane.Folder.Text=dest;
            pane.Stem.Text="public";
            pane.Format.SelectedIndex=0;
            pane.UpdatePreview();
            await pane.pendingPreview.WaitAsync(token);
            Check(pane.classicImageSave && pane.uncropped==null && pane.editableBytes==null &&
                !pane.LayerNotice.IsVisible && pane.editorMarks.Length==0,
                "F02-25 ordinary dialog receives only the flattened view");
            await pane.SaveImageAsync().WaitAsync(token);
            var path=Path.Combine(dest,"public.png");
            Check(Directory.EnumerateFileSystemEntries(dest).SequenceEqual([path]),
                "F02-25 exactly one saved image, no editable document or sidecar");
            Inspect(File.ReadAllBytes(path),"saved");
        }
        finally
        {
            testCaptureOutput=null;
            if (pinEditor is { IsVisible:true } opened) opened.Close();
            Hide();
        }
    }
}

public partial class QuestionWindow
{
    // Inspect only the serialized draft. No model connection or transmission.
    internal byte[] FlatAttachment() => pending.Single().Data.Tiles.Single().Blocks.SelectMany(b=>b).ToArray();
}
#endif
