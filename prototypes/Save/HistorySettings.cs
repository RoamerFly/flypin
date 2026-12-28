using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SkiaSharp;
using FlyPin.Core;

namespace FlyPin.Desktop;

internal static class HistorySettings
{
    internal static int Parse(string text) => HistoryLimits.Parse(text);
    internal static string LimitFile(bool regions) => HistoryLimits.LimitFile(regions);
    internal static int Read(string data, bool regions = false) => HistoryLimits.Read(data, regions);
    internal static int ReadLegacy(string data, string key, int fallback) => HistoryLimits.ReadLegacy(data, key, fallback);
    internal static string? LegacyValue(string data, string key) => LegacyPreferences.Load(data).Value(key);
    internal static XElement? LegacyElement(string data, string key) => LegacyPreferences.Load(data).Element(key);

    internal static async Task Show(SaveWindow editor, Window owner, bool regions = false)
    {
        var dialog = new Window { Title = regions ? "截图历史 · 选区记忆" : "截图历史 · 自动保存", Width = 460, Height = regions ? 380 : 340,
            MinWidth = 380, MinHeight = 300, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var field = new TextBox { MaxLength = 16, Width = 115, HorizontalAlignment = HorizontalAlignment.Left };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        try { field.Text = Read(Portable.Data, regions).ToString(CultureInfo.InvariantCulture); }
        catch (Exception) { status.Text = "无法读取当前设置，已暂停此项功能。请重新填写。"; }
        var apply = new Button { Content = "保存" };
        apply.Classes.Add("accent");
        var cancel = new Button { Content = "取消" };
        var clear = new Button { Content = "清空选区记录", IsVisible = regions };
        bool confirming = false;
        clear.Click += async (_, _) => {
            if (!confirming)
            {
                confirming = true;
                clear.Content = "确认清空";
                status.Text = "仅清空新版选区坐标，保留旧版文件及截图。";
                return;
            }
            clear.IsEnabled = apply.IsEnabled = cancel.IsEnabled = false;
            try
            {
                await Task.Run(() => RegionHistory.Remember(Portable.Data, null));
                status.Text = "已清空选区记录。";
            }
            catch (Exception ex) { status.Text = ex.Message; }
            finally
            {
                confirming = false;
                clear.Content = "清空选区记录";
                clear.IsEnabled = apply.IsEnabled = cancel.IsEnabled = true;
            }
        };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Right, Children = { clear, cancel, apply } };
        var panel = new StackPanel { Margin = new Thickness(20), Spacing = 12, Children = {
            new TextBlock { Text = regions ? "保留最近多少个截图选区？" : "自动保留最近多少张普通截图和长截图？", FontSize = 17 },
            field, new TextBlock { TextWrapping = TextWrapping.Wrap, Text =
                regions ? "默认 100，最多 99999。设为 0 停止记忆和调用，不清除已有坐标。截图时按 R 查看上次选区，再按 R 回看更早的选区，Shift+R 反向切换，Enter 确认。只保留坐标，截图数量单独设置。" :
                "填写 0 关闭自动保存，已有记录保留。默认 100，最多 99999。历史包含编辑或遮挡前的原图。下次新增时清理超额自动记录，改名的自动截图移到回收站，其他自动截图永久删除。手动基准、复拍和导入记录不受影响。" },
            status, actions
        } };
        dialog.Content = new ScrollViewer { Content = panel };
        cancel.Click += (_, _) => dialog.Close();
        apply.Click += async (_, _) => {
            try
            {
                int value = Parse(field.Text ?? "");
                panel.IsEnabled = false;
                await Task.Run(() => LegacyReview.SaveLimit(Portable.Data, value, regions));
                dialog.Close();
            }
            catch (Exception ex) { status.Text = ex.Message; panel.IsEnabled = true; }
        };
        dialog.KeyDown += (_, e) => {
            if (e.Key == Avalonia.Input.Key.Escape && panel.IsEnabled) { e.Handled = true; dialog.Close(); }
        };
        await editor.ShowSettingsDialog(dialog, owner);
    }
}

internal sealed partial record LegacyReview
{
    private const string AutoSuffix = "--自动截图.flypin";

    internal static async Task SaveLimit(string data, int value, bool regions = false)
    {
        HistoryLimits.Validate(value);
        Directory.CreateDirectory(data);
        using var writer = regions ? await RegionWriter(data) :
            await AcquireWriter(System.IO.Path.Combine(data, "history"), CancellationToken.None);
        HistoryLimits.Write(data, value, regions);
    }

    internal static async Task Archive(string data, SKBitmap pixels, ReviewAnchor? anchor, CancellationToken cancel,
        PinMark[]? marks = null, string? note = null)
    {
        cancel.ThrowIfCancellationRequested();
        if (HistorySettings.Read(data) == 0) return;
        var now = DateTime.Now;
        DesktopCapture.CheckImageSize(pixels.Width, pixels.Height);
        using var png = ChatImage.EncodePng(pixels, pixels.Width, pixels.Height);
        var folder = System.IO.Path.Combine(data, "history");
        Directory.CreateDirectory(data);
        using var writer = await AcquireWriter(folder, cancel);
        int limit = HistorySettings.Read(data);
        if (limit == 0) return;
        if (Directory.CreateDirectory(folder).Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("无法自动管理链接目录。");
        // As in 1.0.1, only the local editable history holds the cropped
        // rectangle under its marks. Picture exports always use visible pixels.
        var layers = marks ?? [];
        PinWindow.CheckInkSize(layers);
        var info = new XElement("ReviewInfo", anchor?.Xml(), new XElement("Captured", now),
            new XElement("Note", note ?? ""), new XElement("Marks",layers.Select(WriteMark)));
        var created = WriteArchive(folder, now, info, png.ToArray(), null, cancel, automatic: true);
        // A rename changes only the suffix. Match the original automatic
        // identity in the archive before including user-labelled files.
        int keep = limit - 1;
        foreach (var old in Directory.EnumerateFiles(folder, "*.flypin", ScanOptions())
                     .Where(p => p != created.Path).OrderDescending(StringComparer.Ordinal))
        {
            string name = System.IO.Path.GetFileName(old);
            if (!AutomaticStem(name)) continue;
            bool renamed = !AutomaticName(name);
            if (!renamed && keep > 0) { keep--; continue; }
            try
            {
                using (var zip = Open(old))
                    if (zip.Entries.Count != 2 || (string?)Metadata(zip).Element("AutomaticFile") != name[..56] + AutoSuffix)
                        continue;
                if (keep > 0) { keep--; continue; }
                if (!renamed) File.Delete(old);
                else
                {
                    var trash = Directory.CreateDirectory(folder + "-trash");
                    if (trash.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("回收站不能使用链接目录。");
                    MoveNew(old,trash.FullName,name);
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or XmlException or FileNotFoundException) { }
        }
    }
}
