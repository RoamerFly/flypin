using System.IO.Compression;
using System.Text;
using System.Xml;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;

namespace FlyPin.Desktop;

internal sealed partial class OcrWindow
{
    private readonly Button exportText = new() { Content = "导出文档…", IsEnabled = false,
        HotKey = new KeyGesture(Key.S, KeyModifiers.Control) };
    private bool exportingText;
    private string? lastTextFolder;

    private Button TextExportButton()
    {
        MenuItem Format(string title, string extension)
        {
            var item = new MenuItem { Header = $"{title}  ({extension})" };
            item.Click += async (_, _) => await ExportText(title, extension);
            return item;
        }
        exportText.Flyout = new MenuFlyout { ItemsSource = new[] {
            Format("文本文件", ".txt"), Format("Markdown", ".md"), Format("Word 文档", ".docx")
        } };
        ToolTip.SetTip(exportText, "导出校对后的全部文字    Ctrl+S");
        return exportText;
    }

    private async Task<string?> PickTextFile(string format, string extension, CancellationToken token)
    {
        string title = "导出识别文字 · " + format;
        string name = "FlyPin_识别文字" + extension;
        string? initial = lastTextFolder != null && await SaveWindow.FolderAvailable(lastTextFolder, 500, token)
            ? lastTextFolder : null;
        token.ThrowIfCancellationRequested();
        if (DesktopCapture.UsesPortal)
        {
            var (available, path) = await FolderPortal.Choose(this, title, initial, token, name);
            if (available) return path;
            token.ThrowIfCancellationRequested();
        }
        using var start = initial == null ? null : await StorageProvider.TryGetFolderFromPathAsync(initial);
        token.ThrowIfCancellationRequested();
        using var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions {
            Title = title, SuggestedFileName = name, DefaultExtension = extension[1..],
            SuggestedStartLocation = start, ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType(format) { Patterns = ["*" + extension] }]
        });
        return file == null ? null : file.TryGetLocalPath() ?? throw new IOException("请使用本地可写目录。");
    }

    private async Task ExportText(string format, string extension)
    {
        if (closed || exportingText || !exportText.IsEnabled) return;
        string snapshot = Result;
        var token = lifetime.Token;
        exportingText = true;
        RefreshTextActions();
        try
        {
            string? path = await PickTextFile(format, extension, token);
            if (path == null || closed) return;
            // Never append or replace a suffix after the picker approved a destination.
            if (!Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase))
                throw new IOException($"请使用 {extension} 扩展名。");
            status.Text = "正在导出校对后的文字…";
            bool replaced = await Task.Run(() => SaveWindow.ExportOcrText(path, snapshot, token), token);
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
    internal static bool ExportOcrText(string path, string text, CancellationToken token = default)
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
        });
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
