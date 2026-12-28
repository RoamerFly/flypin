using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FlyPin.Core;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private static FilePickerFileType SettingsFileType => new("FlyPin 设置") { Patterns = ["*.xml"] };

    private static async Task<string> ExportSettings(Window owner)
    {
        byte[] xml = await Task.Run(() => SettingsExport.Create(Portable.Data));
        using var selected = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "导出常用设置", DefaultExtension = "xml", SuggestedFileName = "FlyPin-settings.xml",
            FileTypeChoices = [SettingsFileType], ShowOverwritePrompt = true
        });
        if (selected == null) return "";
        var path = selected.TryGetLocalPath();
        if (path == null || !Path.IsPathFullyQualified(path) ||
            !Path.GetExtension(path).Equals(".xml", StringComparison.OrdinalIgnoreCase))
            throw new IOException("请另存为本地 XML 文件。");
        string relative = Path.GetRelativePath(Portable.Data, path);
        if (!Path.IsPathRooted(relative) && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new IOException("请将备份保存在 FlyPin 数据目录以外。");
        ValidateStem(Path.GetFileNameWithoutExtension(path));
        await Task.Run(() => WriteConfirmedWorkbook(path, temp =>
        {
            using var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            file.Write(xml);
            file.Flush(true);
        }));
        return "已导出 " + Path.GetFileName(path);
    }

    internal static string PrepareSettingsPreview(ProfileTransfer.Draft draft, Stream source)
    {
        var files = ProfilePreferences.PrepareSettings(source);
        if (files.Count == 0) throw new InvalidDataException("文件中没有可导入的常用设置。");
        foreach (var (name, bytes) in files)
            File.WriteAllBytes(Path.Combine(draft.Staging, name), bytes);
        if (files.ContainsKey(ShortcutProfile.FileName))
            ShortcutProfile.Parse(ShortcutProfile.Read(draft.Staging));
        if (files.ContainsKey("quick-save.json")) _ = QuickExportFields(draft.Staging);
        SettingsExport.ValidatePages(draft.Staging);
        draft.Inspect(default);
        return DescribeSettings(draft, files);
    }

    private static string DescribeSettings(ProfileTransfer.Draft draft, IReadOnlyDictionary<string, byte[]> files)
    {
        var lines = new List<string>();
        foreach (string key in draft.Changes.Where(files.ContainsKey).Order(StringComparer.Ordinal))
        {
            string value = Encoding.UTF8.GetString(files[key]);
            string state = value == "1" ? "开启" : "关闭";
            switch (key)
            {
                case ProfilePreferences.PinSessionFile: break; // Already summarized with the pin import.
                case "image-save.xml":
                    var history = System.Xml.Linq.XElement.Parse(value);
                    lines.Add("图片保存　" + (history.Element("LastFolder")?.Value is { Length: > 0 } last ? last : "默认目录") +
                        $"，收藏 {history.Element("Favorites")?.Elements().Count() ?? 0} 项");
                    break;
                case "theme.txt":
                    lines.Add("主题　" + (value == "System" ? "跟随系统" : value == "Dark" ? "深色" : "浅色"));
                    break;
                case ProfilePreferences.DisplayPrivacyFile:
                    lines.Add("录制隐形　" + state + (DesktopWindowPrivacy.Supported ? "" : "（仅保存偏好，当前系统不支持）"));
                    break;
                case ProfilePreferences.CloseToTrayFile: lines.Add("关闭主窗口时收至托盘　" + state); break;
                case ProfilePreferences.OpenAsPinsFile: lines.Add("从文件管理器打开图片时直接贴图　" + state); break;
                case ProfilePreferences.RegionReleaseFile: lines.Add("松开鼠标后显示选区工具栏　" + state); break;
                case ProfilePreferences.GuideFile:
                    var guides = CaptureGuideSettings.Read(draft.Staging);
                    string mode = guides.GuideMode switch { 0 => "按住 Alt 显示", 1 => "始终显示", _ => "关闭" };
                    lines.Add($"截图辅助　辅助线{mode}，" + (guides.GuideMagnifier ? $"放大镜 {guides.MagnifierZoom} 倍" : "关闭放大镜"));
                    break;
                case ProfilePreferences.MouseFile:
                    var mouse = SelectionMouseSettings.Read(draft.Staging);
                    string ActionLabel(SelectionMouseAction action) => action switch
                    {
                        SelectionMouseAction.Copy => "复制", SelectionMouseAction.Pin => "贴图",
                        SelectionMouseAction.Save => "保存", SelectionMouseAction.Recognize => "识字",
                        SelectionMouseAction.QuickSave => "快速保存", SelectionMouseAction.Cancel => "取消",
                        _ => "无操作"
                    };
                    lines.Add($"选区鼠标　双击{ActionLabel(mouse.DoubleClick)}，中键{ActionLabel(mouse.MiddleClick)}");
                    break;
                case ProfilePreferences.ToolbarFile:
                    var toolbar = RegionToolbarSettings.Read(draft.Staging);
                    lines.Add("选区工具栏　" + (toolbar.TextButtons ? "文字" : "图标") + "按钮，含顺序和显示位置");
                    break;
                case ProfilePreferences.LongCaptureFile:
                    var scroll = LongCaptureSettings.Read(draft.Staging);
                    lines.Add("长截图　" + (scroll.LongHorizontal ? "横向" : "纵向") +
                        (scroll.LongTrimReverse ? "，反向滚动裁剪" : "，不裁剪反向滚动"));
                    break;
                case ProfilePreferences.OcrCopyFile: lines.Add("识字后直接复制　" + state); break;
                case "global-f1": lines.Add("全局快捷键　" + state); break;
                case "pause-fullscreen": lines.Add("全屏时暂停快捷键　" + state); break;
                case "history-limit.txt": lines.Add("原图历史上限　" + value); break;
                case "region-limit.txt": lines.Add("选区记忆上限　" + value); break;
                case ShortcutProfile.FileName:
                    var keys = ShortcutProfile.Read(draft.Staging);
                    for (int i = 0; i < keys.Length; i++)
                        lines.Add(ShortcutProfile.Labels[i] + "　" + (string.IsNullOrWhiteSpace(keys[i]) ? "未绑定" : keys[i]));
                    break;
                case "capture-setup.json":
                    var plan = CapturePlan.Read(draft.Staging);
                    string area = plan.Placement switch
                    {
                        0 => "自由框选", 1 => "固定尺寸", _ => $"坐标 ({plan.X}, {plan.Y})"
                    };
                    lines.Add($"自定义截图　{area}　{plan.Width} × {plan.Height}　延时 {plan.Seconds} 秒");
                    break;
                case "quick-save.json":
                    var save = JsonSerializer.Deserialize<QuickOptions>(value)!;
                    lines.Add("快速保存　" + (string.IsNullOrWhiteSpace(save.Folder) ? "桌面" : save.Folder));
                    lines.Add("文件名　" + save.Template);
                    lines.Add((save.Overwrite ? "同名时覆盖" : "同名时保留副本") +
                        (save.Notify ? "，保存后通知" : "，保存后不通知"));
                    break;
                default: throw new InvalidDataException("出现不支持的设置，已停止导入。");
            }
        }
        if (draft.Changes.Any(name => name is "history-limit.txt" or "region-limit.txt"))
            lines.Add("\n降低上限可能在日后清理时移除较早记录，撤销设置无法找回已清理的记录。");
        return string.Join("\n", lines);
    }

    private async Task<string> ImportSettings(Window owner, bool defaults)
    {
        var transfer = new ProfileTransfer(Portable.Data);
        if (transfer.Pending) return "已有待办，请先在“管理导入”中取消，或重启应用待办。";
        string title = defaults ? "恢复常用设置默认值" : "导入常用设置";
        using var selected = defaults ? null : (await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title, FileTypeFilter = [SettingsFileType], AllowMultiple = false
        })).FirstOrDefault();
        if (!defaults && selected == null) return "";
        using var draft = transfer.Begin();
        // Every new draft starts empty. Read first-run defaults through exactly the
        // same projection as export, before any files are written to the draft.
        using Stream input = defaults ? new MemoryStream(SettingsExport.Create(draft.Staging)) :
            await selected!.OpenReadAsync();
        string details = await Task.Run(() => PrepareSettingsPreview(draft, input));
        if (draft.Count == 0) return "常用设置相同，无需修改。";
        if (!owner.IsVisible || closed) return "";
        var cancel = new Button { Content = "取消", IsDefault = true, IsCancel = true };
        var apply = new Button { Content = "下次启动时应用" };
        apply.Classes.Add("accent");
        var changes = new ScrollViewer { Content = new TextBlock { Text = details, TextWrapping = TextWrapping.Wrap } };
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 10, Children = { cancel, apply } };
        var hint = new TextBlock { TextWrapping = TextWrapping.Wrap,
            Text = $"将更改 {draft.Count} 项配置。请核对快捷键和目录。原设置会先备份，可在“管理导入”中撤销最近一次导入。" };
        Grid.SetRow(changes, 1);
        Grid.SetRow(footer, 2);
        var dialog = new Window
        {
            Title = title, Width = 540, Height = 480, MinWidth = 380, MinHeight = 315,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new Grid { RowDefinitions = new("Auto,*,Auto"), RowSpacing = 16,
                Margin = new(22), Children = { hint, changes, footer } }
        };
        cancel.Click += (_, _) => dialog.Close(false);
        apply.Click += (_, _) => dialog.Close(true);
        dialog.Opened += (_, _) => cancel.Focus();
        if (!await ShowSettingsDialog(dialog, owner) || closed || !owner.IsVisible) return "";
        draft.Queue();
        return "已保存待办。退出并重新打开 FlyPin 生效。";
    }
}
