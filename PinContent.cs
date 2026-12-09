using System;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

internal partial class Workbench
{
    internal static readonly string[] PinImageExtensions = { ".jpg", ".jpeg", ".bmp", ".png", ".gif", ".tif", ".tiff", ".ico" };
    internal static bool IsPinImagePath(string path)
    {
        return PinImageExtensions.Contains(Path.GetExtension(path),StringComparer.OrdinalIgnoreCase);
    }
    static Bitmap ImageFile(string path)
    {
        if (!IsPinImagePath(path) || !File.Exists(path))
            return null;
        try
        {
            using (var file = File.OpenRead(path)) using (var image = Image.FromStream(file, true, true))
            {
                if (ImageAnimator.CanAnimate(image))
                    return null;
                return new Bitmap(image);
            }
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (OutOfMemoryException)
        {
            return null;
        } // GDI+ also reports unsupported formats this way.
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }
    internal Pin PinImageFile(string path)
    {
        if (string.Equals(Path.GetExtension(path),".gif",StringComparison.OrdinalIgnoreCase))
        {
            PinAnimation gif=null;
            try
            {
                var bytes=PinAnimation.Read(path);
                if (bytes!=null) gif=new PinAnimation(bytes);
                if (gif!=null)
                {
                    var pin=AddPin(gif.Snapshot());
                    pin.ConfigureAnimation(gif,false);
                    gif=null;
                    pin.Show();
                    status.Text="GIF 已置顶。可从右键菜单暂停或定格。";
                    return pin;
                }
            }
            catch (ArgumentException) { }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (System.Runtime.InteropServices.ExternalException) { }
            finally { if (gif!=null) gif.Dispose(); }
        }
        var image=ImageFile(path);
        return image==null ? null : PinImage(image);
    }
    void ChooseImagePins()
    {
        string patterns=string.Join(";",PinImageExtensions.Select(extension=>"*"+extension));
        using (var picker = new OpenFileDialog { Title="选择要置顶的图片", Filter="图片文件|"+patterns,
                                                Multiselect=true, CheckFileExists=true, RestoreDirectory=true })
        {
            if (picker.ShowDialog(Visible ? this : null)==DialogResult.OK)
                PinImageFiles(picker.FileNames);
        }
    }

    void PinImageFiles(string[] paths)
    {
        var work=Screen.FromPoint(Cursor.Position).WorkingArea;
        var anchor=Point.Empty;
        int opened=0;
        string firstUnreadable=null;
        foreach (string path in paths)
        {
            var pin=PinImageFile(path);
            if (pin==null)
            {
                if(firstUnreadable==null) firstUnreadable=Path.GetFileName(path);
                continue;
            }
            if(opened==0) anchor=pin.Location;
            else
            {
                int offset=(opened%8)*28;
                int right=Math.Max(work.Left,work.Right-pin.Width);
                int bottom=Math.Max(work.Top,work.Bottom-pin.Height);
                pin.Location=new Point(Math.Max(work.Left,Math.Min(right,anchor.X+offset)),
                                       Math.Max(work.Top,Math.Min(bottom,anchor.Y+offset)));
            }
            opened++;
        }
        status.Text="已置顶 "+opened+" 张图片。";
        if(firstUnreadable!=null)
            JadeDialog.Show(Visible ? this : null,status.Text+"\n有 "+(paths.Length-opened)+
                            " 个文件无法读取。\n"+firstUnreadable,"图片贴图");
    }

    internal Pin PinData(IDataObject data)
    {
        if (data != null && data.GetDataPresent(DataFormats.FileDrop))
        {
            var paths = data.GetData(DataFormats.FileDrop) as string[];
            if (paths != null && paths.Length > 0)
            {
                if (paths.Length == 1)
                {
                    var image = PinImageFile(paths[0]);
                    if (image != null) return image;
                }
                var files = AddPin(PinCards.FilesCard(paths, 0));
                files.ConfigureFiles(paths, 0);
                files.Show();
                status.Text = "右键文件可打开、复制或查看所在位置。";
                return files;
            }
        }
        var clipboardImage = ClipboardPicture(data);
        if (clipboardImage != null) return PinImage(clipboardImage);
        if (data != null)
        {
            var value = data.GetData(DataFormats.UnicodeText) as string ?? data.GetData(DataFormats.Text) as string;
            if (!String.IsNullOrEmpty(value))
            {
                Color color;
                if (!PinColor.TryParse(value, out color))
                {
                    var text = AddPin(TextCard(value));
                    text.ConfigureText(value);
                    text.Show();
                    status.Text = "文字已置顶，按 Ctrl+C 可取回原文。";
                    return text;
                }
                value = value.Trim();
                var pin = AddPin(PinCards.ColorCard(value, color));
                pin.ConfigureColor(value, color);
                pin.Show();
                status.Text = "颜色已置顶，右键可复制不同格式的色值。";
                return pin;
            }
        }
        throw new InvalidOperationException("剪贴板中没有可以贴出的图片、文字或文件。");
    }
    internal static Bitmap ClipboardPicture(IDataObject data)
    {
        if (data == null) return null;
        if (data.GetDataPresent("PNG", false))
        {
            var raw = data.GetData("PNG", false);
            var bytes = raw as byte[];
            using (var wrapped = bytes == null ? null : new MemoryStream(bytes, false))
            {
                var stream = wrapped ?? raw as Stream;
                if (stream != null && stream.CanSeek)
                {
                    long position = stream.Position;
                    try
                    {
                        stream.Position = 0;
                        using (var png = new Bitmap(stream)) return (Bitmap)png.Clone();
                    }
                    catch (ArgumentException)
                    {
                    }
                    finally
                    {
                        stream.Position = position;
                    }
                }
            }
        }
        if (data.GetDataPresent(DataFormats.Bitmap))
        {
            var image = data.GetData(DataFormats.Bitmap) as Image;
            if (image != null)
                return new Bitmap(image);
        }
        return null;
    }
}

internal sealed partial class Pin
{
    string[] files;
    int selectedFile;
    string colorText;
    string plainText;
    internal void ConfigureText(string value)
    {
        plainText = value;
        Text = "文字贴图";
        var item = new ToolStripMenuItem("复制原文") { ShortcutKeyDisplayString = "Ctrl+C" };
        item.Click += (s, e) => Guard(() => Clipboard.SetText(plainText));
        copyImageItem.ShortcutKeyDisplayString = "";
        menu.Items.Insert(0, item);
        RoundCard();
    }
    void RoundCard()
    {
        if (files == null && colorText == null && plainText == null)
            return;
        if (ClientSize.Width < 1 || ClientSize.Height < 1)
            return;
        using (var shape = Aurora.Rounded(ClientRectangle, (float)Math.Min(12, 10 * Zoom)))
        {
            var old = Region;
            Region = new Region(shape);
            if (old != null)
                old.Dispose();
        }
    }
    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        RoundCard();
    }
    ToolStripMenuItem ContentMenu(string label)
    {
        var group = new ToolStripMenuItem(label);
        group.DropDown.Renderer = menu.Renderer;
        menu.Items.Insert(0, group);
        menu.Items.Insert(1, new ToolStripSeparator());
        return group;
    }
    internal void ConfigureColor(string value, Color color)
    {
        colorText = value;
        RoundCard();
        Text = "颜色贴图 · " + value;
        var group = ContentMenu("复制色值");
        ActionItem(group.DropDownItems, "原始值　" + value, "Ctrl+C", () => Clipboard.SetText(value));
        var values = PinColor.Formats(color);
        for (int i = 0; i < values.Length; i++)
        {
            string output = values[i];
            ActionItem(group.DropDownItems, PinColor.Names[i] + "　" + output, "", () => Clipboard.SetText(output));
        }
        copyImageItem.ShortcutKeyDisplayString = "";
    }
    internal void ConfigureFiles(string[] paths, int index)
    {
        files = (string[])paths.Clone();
        RoundCard();
        selectedFile = Math.Max(0, Math.Min(files.Length - 1, index));
        Text = "文件贴图";
        var group = ContentMenu("文件操作");
        var open =
            ActionItem(group.DropDownItems, "打开选中项", "",
                       () => Process.Start(new ProcessStartInfo(files[selectedFile]) { UseShellExecute = true }));
        var reveal = ActionItem(group.DropDownItems, "在资源管理器中查看", "",
                                () => Process.Start("explorer.exe", "/select,\"" + files[selectedFile] + "\""));
        var copy = ActionItem(group.DropDownItems, "复制选中文件", "Ctrl+C", () => CopyFiles(false));
        ActionItem(group.DropDownItems, "复制选中路径", "", () => Clipboard.SetText(files[selectedFile]));
        if (paths.Length > 1)
        {
            ActionItem(group.DropDownItems, "复制全部文件", "", () => CopyFiles(true));
            ActionItem(group.DropDownItems, "复制全部路径", "",
                       () => Clipboard.SetText(String.Join(Environment.NewLine, files)));
        }
        var previous = ActionItem(group.DropDownItems, "上一页", "PgUp", () => TurnPage(-1));
        var next = ActionItem(group.DropDownItems, "下一页", "PgDn", () => TurnPage(1));
        group.DropDownOpening += (s, e) =>
        {
            string selected = files[selectedFile];
            open.Enabled = reveal.Enabled = copy.Enabled = File.Exists(selected) || Directory.Exists(selected);
            previous.Visible = next.Visible = files.Length > PinCards.PageSize;
            previous.Enabled = selectedFile >= PinCards.PageSize;
            next.Enabled = (selectedFile / PinCards.PageSize + 1) * PinCards.PageSize < files.Length;
        };
        copyImageItem.ShortcutKeyDisplayString = "";
    }
    internal DataObject FilePayload(bool all)
    {
        var paths = all ? files : new[] { files[selectedFile] };
        foreach (string path in paths)
            if (!File.Exists(path) && !Directory.Exists(path))
                throw new FileNotFoundException("原位置找不到文件：" + path);
        var list = new StringCollection();
        list.AddRange(paths);
        var data = new DataObject();
        data.SetFileDropList(list);
        return data;
    }
    void CopyFiles(bool all)
    {
        Clipboard.SetDataObject(FilePayload(all), true, 5, 70);
    }
    void TurnPage(int step)
    {
        int page = selectedFile / PinCards.PageSize + step;
        if (page >= 0 && page <= (files.Length - 1) / PinCards.PageSize)
            SelectFile(page * PinCards.PageSize);
    }
    void SelectFile(int index)
    {
        if (index == selectedFile || index < 0 || index >= files.Length)
            return;
        double scale = Zoom;
        var next = PinCards.FilesCard(files, index);
        original.Dispose();
        original = next;
        selectedFile = index;
        ResizeView(scale);
    }
}
