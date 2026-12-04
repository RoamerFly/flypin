using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal static class PinCards
{
    internal const int Header = 58, Row = 48, PageSize = 6;
    static readonly Font Title = new Font("Microsoft YaHei UI", 13, FontStyle.Bold);
    static readonly Font Body = new Font("Microsoft YaHei UI", 10);
    static readonly Font Value = new Font("Consolas", 11);
    static void Label(Graphics g, string text, Rectangle box, Font font, Color ink, bool right = false)
    {
        TextRenderer.DrawText(g, text, font, box, ink,
                              TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix |
                                  TextFormatFlags.SingleLine | (right ? TextFormatFlags.Right : TextFormatFlags.Left));
    }
    static void HeaderBar(Graphics g, int width, string title, string detail)
    {
        AuroraWindow.Sky(g, new Rectangle(0, 0, width, Header - 4));
        using (var shade = new SolidBrush(Color.FromArgb(105, Aurora.Night)))
            g.FillRectangle(shade, 0, 0, width, Header - 4);
        Label(g, title, new Rectangle(16, 0, width - 120, Header - 4), Title, Aurora.Light);
        Label(g, detail, new Rectangle(width - 115, 0, 99, Header - 4), Body, Aurora.Mint, true);
    }
    internal static Bitmap ColorCard(string input, Color color)
    {
        var card = new Bitmap(346, 288);
        var values = PinColor.Formats(color);
        using (var g = Graphics.FromImage(card)) using (var swatch = new SolidBrush(color)) using (
            var checker = new HatchBrush(HatchStyle.LargeCheckerBoard, Color.White,
                                         Color.Silver)) using (var line = new Pen(Aurora.Edge))
        {
            g.Clear(Aurora.Night);
            HeaderBar(g, card.Width, "颜色贴图", "");
            Rectangle patch = new Rectangle(0, Header - 4, card.Width, 62);
            g.FillRectangle(checker, patch);
            g.FillRectangle(swatch, patch);
            for (int i = 0; i < 5; i++)
            {
                int y = patch.Bottom + i * 34;
                Label(g, i == 0 ? "原始值" : PinColor.Names[i - 1], new Rectangle(14, y, 64, 34), Body, Aurora.Mint);
                Label(g, i == 0 ? input : values[i - 1], new Rectangle(82, y, 250, 34), Value, Aurora.Light);
                if (i != 4)
                    g.DrawLine(line, 16, y + 33, card.Width - 16, y + 33);
            }
        }
        return card;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ShellInfo
    {
        public IntPtr Icon;
        public int Index;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string Type;
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SHGetFileInfo(string path, uint attributes, out ShellInfo info, uint size, uint flags);
    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr icon);
    static void FileIcon(Graphics g, string path, bool folder, Rectangle area)
    {
        ShellInfo info;
        if (SHGetFileInfo(folder ? "folder" : "file" + Path.GetExtension(path), folder ? 16u : 128u, out info,
                          (uint)Marshal.SizeOf(typeof(ShellInfo)), 0x110) == IntPtr.Zero ||
            info.Icon == IntPtr.Zero)
            return;
        try
        {
            using (var icon = Icon.FromHandle(info.Icon)) g.DrawIcon(icon, area);
        }
        finally
        {
            DestroyIcon(info.Icon);
        }
    }
    static string FileSize(string path, bool folder)
    {
        if (folder)
            return "文件夹";
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists)
                return "找不到文件";
            double n = file.Length;
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            int i = 0;
            while (n >= 1024 && i < units.Length - 1)
            {
                n /= 1024;
                i++;
            }
            return n.ToString("0.##") + " " + units[i];
        }
        catch (IOException)
        {
            return "无法读取";
        }
        catch (UnauthorizedAccessException)
        {
            return "无法读取";
        }
    }
    internal static Bitmap FilesCard(string[] paths, int selected)
    {
        int start = selected / PageSize * PageSize, rows = Math.Min(PageSize, paths.Length - start);
        var card = new Bitmap(420, Header + Row * rows + 6);
        using (var g = Graphics.FromImage(card)) using (var active = new SolidBrush(Color.FromArgb(30, 79, 69)))
        {
            g.Clear(Aurora.Night);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            string count = paths.Length + " 项";
            if (paths.Length > PageSize)
                count = (start / PageSize + 1) + "/" + ((paths.Length - 1) / PageSize + 1) + " 页";
            HeaderBar(g, card.Width, "文件贴图", count);
            for (int i = 0; i < rows; i++)
            {
                string path = paths[start + i];
                int y = Header + i * Row;
                if (start + i == selected)
                    using (var rounded = Aurora.Rounded(new RectangleF(6, y + 2, 408, Row - 4), 8))
                        g.FillPath(active, rounded);
                bool folder = Directory.Exists(path);
                FileIcon(g, path, folder, new Rectangle(16, y + 11, 26, 26));
                string name = Path.GetFileName(path);
                Label(g, String.IsNullOrEmpty(name) ? path : name, new Rectangle(52, y, 254, Row), Body, Aurora.Light);
                Label(g, FileSize(path, folder), new Rectangle(306, y, 98, Row), Body, Aurora.Muted, true);
            }
        }
        return card;
    }
}
