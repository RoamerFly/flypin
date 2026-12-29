#if CLASSIC_NATIVE
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;
using DBus = Tmds.DBus.Protocol;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckTextDocuments(IClassicDesktopStyleApplicationLifetime app)
    {
        if (app.MainWindow!=this || IsVisible || !workbench || source!=null || tray!=null || canReactivate ||
            registered.Count!=0 || OcrWindow.pinReadFixture!=null || Portable.Data!=Path.Combine(Root,"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any() ||
            Environment.GetEnvironmentVariable("FLYPIN_TEXT_DOCUMENTS") is not (null or "files"))
            throw new IOException("Text export requires the isolated empty workbench");
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(22));
        var token=deadline.Token;
        var image=new SKBitmap(320,144);
        image.Erase(SKColors.White);
        SetSource(image);
        OcrWindow.pinReadFixture=(_,_,_)=>Task.FromResult("待校对的原文");
        try
        {
            Show();
            await pendingPreview.WaitAsync(token);
            var read=workbenchCommands["识别图片文字"];
            read.BringIntoView();
            await InkUndoCase.Until(()=>read.IsEffectivelyVisible && read.IsEffectivelyEnabled,
                "workbench text command",token);
            read.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await InkUndoCase.Until(()=>OwnedWindows.OfType<OcrWindow>().Any(w=>w.IsVisible && w.Result=="待校对的原文"),
                "workbench OCR editor",token);
            var window=OwnedWindows.OfType<OcrWindow>().Single(w=>w.IsVisible);
            await window.Reading.WaitAsync(token);
            await window.CheckDocumentFiles(token);
        }
        finally
        {
            foreach (var window in OwnedWindows.OfType<OcrWindow>().ToArray()) window.Close();
            OcrWindow.pinReadFixture=null;
            Hide();
        }
    }
}

internal sealed partial class OcrWindow
{
    // 5aa87bb CaptureTools.cs:192-212. Intercept only the native file chooser
    // after entering the normal workbench editor. Independently read each file.
    internal async Task CheckDocumentFiles(CancellationToken token)
    {
        var folder=Directory.CreateDirectory(Path.Combine(Root,"校对 文档")).FullName;
        const string lines="  第一行 & <校对>  \n\n# 第二行\t价格 42 元\n第三行 📝\n";
        editor.Text=lines.ReplaceLineEndings(Environment.NewLine);
        editor.SelectionStart=2;
        editor.SelectionEnd=5;
        string text=Result;
        UpdateLayout();
        Check(exportText.IsEffectivelyVisible && exportText.IsEffectivelyEnabled &&
            exportText.Content as string=="导出文档…" && exportText.Flyout==null &&
            exportText.Width==115 && exportText.Height==37 && text.ReplaceLineEndings("\n")==lines &&
            editor.SelectedText=="第一行","F07-09 original direct export button and edited text with partial selection");
        string[] labels=["Word 文档","Markdown","文本文件"], patterns=["*.docx","*.md","*.txt"];
        async Task Pick(string? file,string? pattern)
        {
            int calls=0;
            FilePickerSaveOptions? options=null;
            DBus.VariantValue? portal=null;
            testTextPicker=(value,filters)=>
            {
                calls++;
                options=value;
                portal=filters;
                return (file,pattern);
            };
            exportText.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await InkUndoCase.Until(()=>!exportingText && exportText.IsEnabled,"text picker completion",token);
            testTextPicker=null;
            var types=options?.FileTypeChoices;
            if (calls!=1 || options?.Title!="导出识别文字" || options.SuggestedFileName!="识别文字.docx" ||
                options.DefaultExtension!="docx" || options.ShowOverwritePrompt!=true || types is not {Count:3} ||
                !types.Select(t=>t.Name).SequenceEqual(labels) ||
                !types.Select(t=>t.Patterns!.Single()).SequenceEqual(patterns))
                throw new IOException("F07-09 expected one Word, Markdown, text picker with Word default: "+Notice);
            if (DesktopCapture.UsesPortal)
            {
                if (portal is not {Count:3} filters) throw new IOException("Missing portal filters");
                var sent=FolderPortal.Options("text",null,options.SuggestedFileName,filters);
                if (FolderPortal.SelectedPattern(filters,sent["current_filter"])!="*.docx")
                    throw new IOException("Word is not the default portal filter");
                for (int i=0;i<3;i++)
                    if (filters.GetItem(i).GetItem(0).GetString()!=labels[i] ||
                        FolderPortal.SelectedPattern(filters,filters.GetItem(i))!=patterns[i])
                        throw new IOException("Wrong portal filter "+i);
            }
            if (Result!=text || editor.SelectedText!="第一行" || !IsVisible || !copy.IsEnabled)
                throw new IOException("F07-09 changed editor content or selection: "+Notice);
        }

        string before=Notice;
        await Pick(null,null);
        Check(Notice==before && lastTextFolder==null && !Directory.EnumerateFileSystemEntries(folder).Any(),
            "F07-09 cancel leaves text, selection, status and folder unchanged, Word first then Markdown and text");
        string stem=Path.Combine(folder,"识别文字"), word=stem+".docx";
        await Pick(stem,null);
        var wordBytes=File.ReadAllBytes(word);
        Check(Notice=="已导出 识别文字.docx" && lastTextFolder==folder && ReadDocument(word)==lines,
            "F07-09 default DOCX full text, Chinese, blank line, tab, XML characters, emoji and trailing paragraph");
        await Pick(word,"*.md");
        var expected=Encoding.UTF8.GetBytes(text);
        Check(Notice=="已导出 识别文字.md" && File.ReadAllBytes(stem+".md").SequenceEqual(expected) &&
            File.ReadAllBytes(word).SequenceEqual(wordBytes),
            "F07-09 Markdown selected with unchanged suggested Word suffix, full UTF-8 text without BOM, Word intact");
        await Pick(stem,"*.txt");
        Check(Notice=="已导出 识别文字.txt" && File.ReadAllBytes(stem+".txt").SequenceEqual(expected) &&
            !File.Exists(stem),"F07-09 text filter without suffix, exact Chinese UTF-8 bytes and newlines");
        string old=Path.Combine(folder,"同名.txt");
        File.WriteAllText(old,"原有内容");
        await Pick(Path.ChangeExtension(old,".docx"),"*.txt");
        Check(Notice.StartsWith("未能导出") && File.ReadAllText(old)=="原有内容" &&
            !File.Exists(Path.ChangeExtension(old,".docx")) && !Directory.EnumerateFiles(folder,".flypin-*").Any(),
            "F07-09 changed suffix cannot replace an unconfirmed existing file");
        await Pick(old,"*.txt");
        Check(Notice=="已导出 同名.txt" && File.ReadAllBytes(old).SequenceEqual(expected) &&
            Directory.GetFiles(folder).Length==4,"F07-09 explicitly confirmed filename can be replaced without losing edits");
    }

    private static string ReadDocument(string path)
    {
        using var archive=ZipFile.OpenRead(path);
        XElement Part(string name)
        {
            using var input=archive.GetEntry(name)?.Open() ?? throw new IOException("Missing DOCX part "+name);
            return XElement.Load(input,LoadOptions.PreserveWhitespace);
        }
        XNamespace word="http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        XNamespace links="http://schemas.openxmlformats.org/package/2006/relationships";
        XNamespace types="http://schemas.openxmlformats.org/package/2006/content-types";
        if (!Part("_rels/.rels").Elements(links+"Relationship").Any(r=>r.Attribute("Target")?.Value=="word/document.xml" &&
                r.Attribute("Type")?.Value=="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument") ||
            !Part("[Content_Types].xml").Elements(types+"Override").Any(t=>t.Attribute("PartName")?.Value=="/word/document.xml" &&
                t.Attribute("ContentType")?.Value=="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"))
            throw new IOException("Invalid DOCX main part");
        var body=Part("word/document.xml").Element(word+"body") ?? throw new IOException("Missing Word body");
        var paragraphs=body.Elements(word+"p").Select(p=>string.Concat(p.Descendants()
            .Where(e=>e.Name==word+"t" || e.Name==word+"tab")
            .Select(e=>e.Name==word+"tab" ? "\t" : e.Value)));
        return string.Join("\n",paragraphs);
    }
}
#endif
