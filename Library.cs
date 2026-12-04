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
        using(var dialog=new HistoryWindow())
        {
            if(dialog.ShowDialog(this)!=DialogResult.OK) return;
            Replace(Review.Load(dialog.OpenFile),false);
            Reveal();
            status.Text="已从历史恢复，可继续编辑或复拍。";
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
