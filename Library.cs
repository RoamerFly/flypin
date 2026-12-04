using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

internal static class CaptureLibrary
{
    public static string Folder
    {
        get {
            return Path.Combine(Portable.Data, "history");
        }
    }
    public static string[] Files(string folder)
    {
        return !Directory.Exists(folder) ? new string[0]
                                         : Directory.GetFiles(folder, "*.flypin")
                                               .OrderByDescending(Path.GetFileName, StringComparer.Ordinal)
                                               .ToArray();
    }
    public static void Add(Review r, int limit, string folder)
    {
        if (limit == 0)
            return;
        string id =
            DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss-fff") + "_" + Guid.NewGuid().ToString("N").Substring(0, 8);
        r.Save(Path.Combine(folder, id + ".flypin"));
        foreach (string old in Files(folder).Skip(limit))
            File.Delete(old);
    }
}
internal partial class Workbench
{
    void History()
    {
        string[] files = CaptureLibrary.Files(CaptureLibrary.Folder);
        if (files.Length == 0)
        {
            JadeDialog.Show("尚未保存截图历史。", "截图历史");
            return;
        }
        using (var dialog =
                   new AuroraWindow { Banner = "截图历史", Padding = new Padding(10), Text = "截图历史", Icon = Icon, ClientSize = new Size(710, 410),
                              StartPosition = FormStartPosition.CenterScreen, Font = Font, BackColor = Aurora.Panel })
        {
            var list =
                new ListBox { Dock = DockStyle.Left, Width = 210, BackColor = Aurora.Night, ForeColor = Aurora.Light };
            AuroraWindow.DarkScrollbars(list);
            list.BorderStyle = BorderStyle.None;
            list.DrawMode = DrawMode.OwnerDrawFixed;
            list.ItemHeight = Math.Max(32, list.Font.Height + 12);
            list.DrawItem += (s, e) =>
            {
                if (e.Index < 0) return;
                bool selected = (e.State & DrawItemState.Selected) != 0;
                using (var bg = new SolidBrush(selected ? Color.FromArgb(32, 88, 75) : Aurora.Night))
                    e.Graphics.FillRectangle(bg, e.Bounds);
                var row = Rectangle.Inflate(e.Bounds, -8, 0);
                TextRenderer.DrawText(e.Graphics, list.GetItemText(list.Items[e.Index]), list.Font, row, selected ? Aurora.Mint : Aurora.Light, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                e.DrawFocusRectangle();
            };
            var preview = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom };
            var open = new SoftButton { Text = "打开这张截图", Primary = true, Dock = DockStyle.Bottom, Height = 42,
                                        DialogResult = DialogResult.OK };
            foreach (var file in files)
                list.Items.Add(Path.GetFileNameWithoutExtension(file).Split('_')[0] + "   " +
                               File.GetLastWriteTime(file).ToString("HH:mm:ss"));
            list.SelectedIndexChanged += (s, e) =>
            {
                if (preview.Image != null)
                {
                    preview.Image.Dispose();
                    preview.Image = null;
                }
                try
                {
                    using (var r = Review.Load(files[list.SelectedIndex])) preview.Image = r.Image(true);
                    open.Enabled = true;
                }
                catch (Exception ex)
                {
                    open.Enabled = false;
                    dialog.Text = "截图历史 · " + ex.Message;
                }
            };
            list.DoubleClick += (s, e) =>
            {
                if (open.Enabled)
                    dialog.DialogResult = DialogResult.OK;
            };
            dialog.Controls.Add(preview);
            dialog.Controls.Add(list);
            dialog.Controls.Add(open);
            list.SelectedIndex = 0;
            try
            {
                if (dialog.ShowDialog() == DialogResult.OK)
                {
                    Replace(Review.Load(files[list.SelectedIndex]), false);
                    Reveal();
                    status.Text = "已从历史恢复，可继续编辑或复拍。";
                }
            }
            finally
            {
                if (preview.Image != null)
                    preview.Image.Dispose();
            }
        }
    }
    static Bitmap TextCard(string text)
    {
        if (text.Length > 12000)
            throw new ArgumentException("文本贴图最多支持 12000 个字符。");
        using (var font = new Font("Microsoft YaHei UI", 13))
        {
            var size = TextRenderer.MeasureText(text, font, new Size(560, 0),
                                                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            const int header = 36;
            var b = new Bitmap(Math.Max(160, size.Width + 32), header + Math.Max(48, Math.Min(size.Height + 28, 32000)));
            using (var g = Graphics.FromImage(b))
            {
                g.Clear(Aurora.Night);
                AuroraWindow.Sky(g,new Rectangle(0,0,b.Width,header));
                TextRenderer.DrawText(g,"文字贴图",AuroraWindow.UiFont,new Rectangle(13,0,b.Width-26,header),
                    Aurora.Light,TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
                TextRenderer.DrawText(g, text, font, new Rectangle(16, header+14, b.Width - 32, b.Height - header-28), Aurora.Light,
                                      TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            }
            return b;
        }
    }
}
