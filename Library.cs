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
            MessageBox.Show("尚未保存截图历史。", "截图历史");
            return;
        }
        using (var dialog =
                   new Form { Text = "截图历史", Icon = Icon, ClientSize = new Size(710, 410),
                              StartPosition = FormStartPosition.CenterScreen, Font = Font, BackColor = Aurora.Panel })
        {
            var list =
                new ListBox { Dock = DockStyle.Left, Width = 210, BackColor = Aurora.Night, ForeColor = Aurora.Light };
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
            var b = new Bitmap(Math.Max(60, size.Width + 24), Math.Max(44, Math.Min(size.Height + 24, 32000)));
            using (var g = Graphics.FromImage(b))
            {
                g.Clear(Aurora.Night);
                TextRenderer.DrawText(g, text, font, new Rectangle(12, 12, b.Width - 24, b.Height - 24), Aurora.Light,
                                      TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            }
            return b;
        }
    }
}
