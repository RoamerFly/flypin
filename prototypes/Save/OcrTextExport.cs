using System.IO.Compression;
using System.Text;
using System.Xml;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using DBus = Tmds.DBus.Protocol;

namespace FlyPin.Desktop;

internal sealed partial class OcrWindow
{
    private readonly Button exportText = new() { Content = "导出文档…", Width = 115, Height = 37, IsEnabled = false,
        HotKey = new KeyGesture(Key.S, KeyModifiers.Control) };
    private bool exportingText;
    private string? lastTextFolder;
#if CLASSIC_NATIVE
    private Func<FilePickerSaveOptions,DBus.VariantValue?,(string? File, string? Pattern)>? testTextPicker;
#endif

    private Button TextExportButton()
    {
        exportText.Click += async (_, _) => await ExportText();
        DesktopKeys.AddMacCommand(this, exportText, Key.S);
        ToolTip.SetTip(exportText, $"导出校对后的全部文字    {DesktopKeys.Label}+S");
        return exportText;
    }

    private static (string File, bool MayReplace)? TextTarget(string? path, string? pattern)
    {
        if (path == null) return null;
        if (!Path.IsPathFullyQualified(path) || Path.EndsInDirectorySeparator(path))
            throw new IOException("请使用本地可写目录。");
        string extension = Path.GetExtension(path).ToLowerInvariant();
        string selected = pattern switch { "*.md" => ".md", "*.txt" => ".txt", _ => ".docx" };
        // Some pickers leave Word's suggested suffix after a format change.
        // An adjusted destination never had its own overwrite confirmation.
        if (extension.Length == 0 || (extension == ".docx" && selected != ".docx"))
            return (Path.ChangeExtension(path, selected), false);
        if (extension is not (".docx" or ".md" or ".txt"))
            throw new IOException("请使用 .docx、.md 或 .txt 扩展名。");
        return (path, true);
    }

    private async Task<(string File, bool MayReplace)?> PickTextFile(CancellationToken token)
    {
        string? initial = lastTextFolder != null && await SaveWindow.FolderAvailable(lastTextFolder, 500, token)
            ? lastTextFolder : null;
        token.ThrowIfCancellationRequested();
        var options = new FilePickerSaveOptions {
            Title = "导出识别文字", SuggestedFileName = "识别文字.docx", DefaultExtension = "docx",
            ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType("Word 文档") { Patterns = ["*.docx"] },
                new FilePickerFileType("Markdown") { Patterns = ["*.md"] },
                new FilePickerFileType("文本文件") { Patterns = ["*.txt"] }]
        };
        DBus.VariantValue? filters = DesktopCapture.UsesPortal ? FolderPortal.SaveFilters(options.FileTypeChoices) : (DBus.VariantValue?)null;
#if CLASSIC_NATIVE
        var result = (testTextPicker ?? throw new IOException("Missing text export test picker"))(options, filters);
        return TextTarget(result.File, result.Pattern);
#else
        if (filters != null)
        {
            string? pattern = null;
            var (available, path) = await FolderPortal.Choose(this, options.Title, initial, token, options.SuggestedFileName,
                filters, value => pattern = value);
            if (available) return TextTarget(path, pattern);
            token.ThrowIfCancellationRequested();
        }
        using var start = initial == null ? null : await StorageProvider.TryGetFolderFromPathAsync(initial);
        token.ThrowIfCancellationRequested();
        options.SuggestedStartLocation = start;
        var result = await StorageProvider.SaveFilePickerWithResultAsync(options);
        using var file = result.File;
        if (file == null) return null;
        return TextTarget(file.TryGetLocalPath() ?? throw new IOException("请使用本地可写目录。"),
            result.SelectedFileType?.Patterns?.FirstOrDefault());
#endif
    }

    private async Task ExportText()
    {
        if (closed || exportingText || !exportText.IsEnabled) return;
        string snapshot = Result;
        var token = lifetime.Token;
        exportingText = true;
        RefreshTextActions();
        try
        {
            var pick = await PickTextFile(token);
            if (pick == null || closed) return;
            var (path, mayReplace) = pick.Value;
            status.Text = "正在导出校对后的文字…";
            bool replaced = await Task.Run(() => SaveWindow.ExportOcrText(path, snapshot, token, mayReplace), token);
            if (closed) return;
            lastTextFolder = Path.GetDirectoryName(path);
            status.Text = "已导出 " + Path.GetFileName(path) +
                (replaced ? "。Word 不支持的控制字符已替换为 �，编辑框原文不变。" : "") +
                (snapshot != Result ? " 导出后有新修改，请再次保存。" : "");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!closed) status.Text = "未能导出。" + error.Message + " 可换个文件名或目录重试。";
        }
        finally
        {
            exportingText = false;
            if (!closed) RefreshTextActions();
        }
    }
}

public partial class SaveWindow
{
    // As with Excel, the native picker confirms overwrites. Recheck the original
    // after encoding and only commit the completed file in its destination folder.
    internal static bool ExportOcrText(string path, string text, CancellationToken token = default, bool mayReplace = true)
    {
        token.ThrowIfCancellationRequested();
        string extension = Path.GetExtension(path).ToLowerInvariant();
        if (!Path.IsPathFullyQualified(path) || extension is not (".txt" or ".md" or ".docx"))
            throw new IOException("请选择本地 TXT、Markdown 或 Word 文档。");
        ValidateStem(Path.GetFileNameWithoutExtension(path));
        bool replaced = false;
        WriteConfirmedWorkbook(path, temp =>
        {
            token.ThrowIfCancellationRequested();
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (extension == ".docx") replaced = WriteOcrWord(stream, text, token);
                else
                {
                    using var writer = new StreamWriter(stream, new UTF8Encoding(false, true));
                    writer.Write(text);
                }
            }
            token.ThrowIfCancellationRequested();
        }, mayReplace);
        return replaced;
    }

    private static bool WriteOcrWord(Stream output, string text, CancellationToken token)
    {
        const string ns = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        void Part(string name, string value)
        {
            using var part = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
            part.Write(value);
        }
        Part("[Content_Types].xml", """
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
              <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
              <Default Extension="xml" ContentType="application/xml"/>
              <Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/>
            </Types>
            """);
        Part("_rels/.rels", """
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="r1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/>
            </Relationships>
            """);
        using var document = zip.CreateEntry("word/document.xml").Open();
        using var xml = XmlWriter.Create(document, new XmlWriterSettings { Encoding = new UTF8Encoding(false) });
        xml.WriteStartElement("w", "document", ns);
        xml.WriteStartElement("w", "body", ns);
        bool replaced = false;
        // Keep blank and trailing paragraphs, indentation, and valid surrogate pairs.
        foreach (string line in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            token.ThrowIfCancellationRequested();
            xml.WriteStartElement("w", "p", ns);
            xml.WriteStartElement("w", "r", ns);
            bool first = true;
            foreach (string fragment in line.Split('\t'))
            {
                if (!first) xml.WriteElementString("w", "tab", ns, "");
                first = false;
                char[]? clean = null;
                for (int i = 0; i < fragment.Length; i++)
                {
                    if (XmlConvert.IsXmlChar(fragment[i])) continue;
                    if (char.IsSurrogatePair(fragment, i)) { i++; continue; }
                    (clean ??= fragment.ToCharArray())[i] = '\uFFFD';
                    replaced = true;
                }
                xml.WriteStartElement("w", "t", ns);
                xml.WriteAttributeString("xml", "space", "http://www.w3.org/XML/1998/namespace", "preserve");
                xml.WriteString(clean == null ? fragment : new string(clean));
                xml.WriteEndElement();
            }
            xml.WriteEndElement();
            xml.WriteEndElement();
        }
        xml.WriteEndElement();
        xml.WriteEndElement();
        return replaced;
    }
}
