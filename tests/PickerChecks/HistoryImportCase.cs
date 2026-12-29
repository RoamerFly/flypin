#if CLASSIC_NATIVE
using System.IO.Compression;
using System.Security.Cryptography;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;
using static FlyPin.Desktop.TextFixtures;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckHistoryImport(IClassicDesktopStyleApplicationLifetime app)
    {
        string[] all=["archive","cancel","error"];
        var selected=Environment.GetEnvironmentVariable("FLYPIN_HISTORY_IMPORT")?.Split(',') ?? all;
        var initial=Portable.Data;
        if (selected.Except(all).Any() || selected.Distinct().Count()!=selected.Length ||
            initial!=Path.Combine(Path.GetFullPath(Root),"env","data") || Directory.EnumerateFileSystemEntries(initial).Any() ||
            testHistoryPicker!=null || reviewHistory!=null || canReactivate || tray!=null)
            throw new IOException("Requires an isolated empty history profile and a valid import case");

        foreach (string id in selected)
        {
            string path=Path.Combine(Root,"history-import-"+id);
            Portable.Data=Directory.CreateDirectory(Path.Combine(path,"env","data")).FullName;
            try { await CheckImportDialog(app,id,path); }
            finally
            {
                testHistoryPicker=null;
                reviewHistory?.Close();
                Portable.Data=initial;
            }
        }
    }

    private static void ImportFixture(string path,string note,bool large=false,bool unsupported=false)
    {
        using var raw=new SKBitmap(384,224,SKColorType.Bgra8888,SKAlphaType.Premul);
        if (large)
        {
            var random=new Random(51015);
            raw.Pixels=Enumerable.Range(0,raw.Width*raw.Height)
                .Select(_=>new SKColor(0xff000000u | (uint)random.Next(1<<24))).ToArray();
        }
        else raw.Erase(SKColors.Teal);
        var mark=LegacyReview.WriteMark(new PinMark(PinTool.Box,0xff44cc55,3,[new(21,18),new(85,68)]));
        if (unsupported) mark.SetElementValue("Kind","unknown-shape");
        var info=new XElement("ReviewInfo",new XElement("Captured",new DateTime(2020,4,22,10,35,12)),
            new XElement("Note",note),new XElement("Marks",mark));
        using var zip=new ZipArchive(File.Create(path),ZipArchiveMode.Create);
        using (var xml=zip.CreateEntry("review.xml").Open()) info.Save(xml);
        using var png=zip.CreateEntry("baseline.png",CompressionLevel.NoCompression).Open();
        png.Write(EditorInkRenderer.Png(raw));
    }

    private async Task CheckImportDialog(IClassicDesktopStyleApplicationLifetime app,string id,string path)
    {
        string home=Directory.CreateDirectory(Path.Combine(Portable.Data,"history")).FullName;
        string old=Directory.CreateDirectory(Path.Combine(path,"旧版 副本","env","data","history")).FullName;
        string file=Path.Combine(old,"2020-04-22_10-35-12-000_a173df27.flypin");
        string prior=Path.Combine(home,"2019-11-08_10-35-12-000_d854fc17.flypin");
        string baseline=Path.Combine(Portable.Data,"baseline.flypin");
        ImportFixture(prior,"本机原有记录");
        ImportFixture(file,"旧档 "+id,large:id=="cancel",unsupported:id=="error");
        if (id=="archive") File.Copy(file,baseline);
        if (id=="error") File.WriteAllBytes(Path.Combine(old,"损坏的压缩包.flypin"),[1,2,3]);
        static string Digest(string p)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p)));
        string[] Files(string folder)=>Directory.GetFiles(folder).Order(StringComparer.Ordinal)
            .Select(p=>Path.GetFileName(p)+" "+Digest(p)).ToArray();
        var before=Files(old);
        string hash=Digest(file),localHash=Digest(prior);
        int picks=0;
        testHistoryPicker=title=>
        {
            if (title!="选择包含 .flypin 文件的历史目录") throw new IOException("Unexpected history picker "+title);
            picks++;
            return id=="archive" && picks==1 ? null : old;
        };
        ShowReviewHistory();
        var dialog=reviewHistory!;
        T Named<T>(string name) where T:Control =>
            dialog.GetVisualDescendants().OfType<T>().Single(c=>c.Name==name);
        var list=Named<ListBox>("records");
        var detail=Named<TextBlock>("detail");
        var summary=Named<TextBlock>("count");
        var preview=Named<Image>("preview");
        Button Action(string label)=>dialog.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string==label);
        void Click(string label)
        {
            var button=Action(label);
            if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled) throw new IOException("Unavailable "+label);
            Press(button);
        }
        bool Selected(string expected)=>list.IsEnabled && list.SelectedItem is LegacyReview entry && entry.Path==expected;
        bool Status(string text)=>list.IsEnabled && detail.Text?.Contains(text,StringComparison.Ordinal)==true;
        await UntilText(()=>app.Windows.Contains(dialog) && Selected(prior),"local list "+id);
        Click("更多 ▾");
        if (id=="archive")
        {
            Click("选择历史目录");
            Check(picks==1 && Selected(prior) && !Action("导入本机").IsEffectivelyEnabled,
                "F05-15 cancel folder selection keeps local history");
        }
        Click("选择历史目录");
        await UntilText(()=>Selected(file) && (id=="error" ? Status("无法预览") : preview.Source!=null),
            "legacy preview "+id);
        Check(list.ItemCount==1 && Action("导入本机").IsEffectivelyEnabled &&
            !Action("重命名").IsEffectivelyEnabled && !Action("删除…").IsEffectivelyEnabled,
            "F05-15 external directory is read-only with import available "+id);
        if (id=="cancel")
        {
            // The real copy reports on the UI thread between writes. Respond
            // before it resumes to avoid races with disk speed and scheduling.
            foreach (bool escape in new[]{false,true})
            {
                int percent=0;
                bool staged=false;
                void OnProgress(object? sender,AvaloniaPropertyChangedEventArgs args)
                {
                    const string prefix="正在复制截图记录… ";
                    if (args.Property!=TextBlock.TextProperty || percent!=0 || detail.Text is not { } text ||
                        !text.StartsWith(prefix,StringComparison.Ordinal) || !text.EndsWith('%') ||
                        !int.TryParse(text[prefix.Length..^1],out int value) || value is <=0 or >=100) return;
                    percent=value;
                    staged=!list.IsEnabled && Directory.GetFiles(home,"*.tmp").Length==1 &&
                        Directory.GetFiles(home,"*.flypin").SequenceEqual([prior]);
                    if (escape) dialog.RaiseEvent(new KeyEventArgs { RoutedEvent=InputElement.KeyDownEvent,Key=Key.Escape });
                    else Click("取消导入");
                }
                detail.PropertyChanged+=OnProgress;
                try
                {
                    Click("导入本机");
                    await UntilText(()=>Status("已取消导入"),"cancel import "+detail.Text);
                }
                finally { detail.PropertyChanged-=OnProgress; }
                Check(staged && percent is >0 and <100 && Selected(file) && dialog.IsVisible &&
                    !Action("取消导入").IsVisible && Action("导入本机").IsEffectivelyEnabled &&
                    Directory.GetFiles(home).SequenceEqual([prior]) && Files(old).SequenceEqual(before),
                    $"F05-15 {(escape?"Esc":"cancel button")} stops at {percent}% with no partial file or list change");
            }
        }
        Click("导入本机");
        if (id=="error")
        {
            await UntilText(()=>Status("导入失败。"),"unsupported mark error");
            Check(detail.Text!.Contains("unknown-shape") && summary.Text!.Contains("1 个文件无法读取") &&
                Selected(file) && !Action("打开截图").IsEffectivelyEnabled && Directory.GetFiles(home).SequenceEqual([prior]),
                "F05-15 broken archive counted and unsupported annotation explained, no partial import");
        }
        else
        {
            await UntilText(()=>Status("已导入。"),"import success "+id);
            var imported=Directory.GetFiles(home).Single(p=>p!=prior);
            Check(Digest(imported)==hash && Selected(file),"F05-15 byte-identical local copy "+id);
            if (id=="archive")
            {
                Click("旧版基准");
                await UntilText(()=>Selected(baseline),"legacy baseline");
                Click("导入本机");
                await UntilText(()=>Status("本机已有相同记录"),"duplicate baseline");
                Check(Digest(baseline)==hash && Directory.GetFiles(home).Length==2 && Selected(baseline),
                    "F05-15 duplicate via legacy baseline keeps one copy and the read-only original");
            }
            Click("本机历史");
            await UntilText(()=>list.IsEnabled && list.ItemCount==2 && list.Items.OfType<LegacyReview>()
                .Any(x=>x.Path==imported && x.Note=="旧档 "+id),"return to local history");
            Check(!Action("导入本机").IsEffectivelyEnabled,"F05-15 no self-import from local history "+id);
        }
        Check(Files(old).SequenceEqual(before) && Digest(prior)==localHash,
            "F05-15 source directory and pre-existing local record SHA-256 unchanged "+id);
    }
}
#endif
