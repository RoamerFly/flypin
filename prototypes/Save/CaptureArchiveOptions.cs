using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FlyPin.Core;

namespace FlyPin.Desktop;

[Flags]
internal enum ArchiveTrigger
{
    None = 0, Copy = 1, Pin = 2, Ocr = 4, Translate = 8, Save = 16, Long = 32, Edit = 64, All = 127
}

public partial class SaveWindow
{
    private sealed record CaptureArchiveOptions(bool Enabled, ArchiveTrigger Triggers, string Folder,
        string Template, bool Overwrite, int KeepDays)
    {
        // Preferences.xml stores the interval independently of whether cleanup
        // is enabled. KeepDays remains the sole gate for deleting old archives.
        public int RememberedDays { get; init; } = 7;
        internal int ConfiguredDays => KeepDays > 0 ? KeepDays : RememberedDays;
        internal CaptureArchiveOptions WithDays(int days) =>
            this with { KeepDays = days, RememberedDays = days > 0 ? days : ConfiguredDays };

        private static string FilePath => Path.Combine(Portable.Data, "capture-archive.json");
        internal static CaptureArchiveOptions Defaults =>
            new(false, ArchiveTrigger.All, "", QuickOptions.Defaults.Template, false, 0);
        private static readonly JsonSerializerOptions Json = new() {
            RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true,
            AllowDuplicateProperties = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        };

        internal QuickOptions Output() => new(string.IsNullOrWhiteSpace(Folder)
            ? Path.Combine(Portable.Data, "自动保存") : ResolvePlace(Folder), Template, Overwrite, false);

        private CaptureArchiveOptions Checked()
        {
            if ((Triggers & ~ArchiveTrigger.All) != 0 || KeepDays is < 0 or > 365 || RememberedDays is < 1 or > 365 ||
                Folder.Length > 4096 || Folder.Contains('\0') || Template.Length > 512)
                throw new InvalidDataException("自动留存设置无效，请重新设置。");
            if (Enabled && Triggers == ArchiveTrigger.None) throw new IOException("请至少勾选一个留存操作。");
            return this;
        }

        internal static CaptureArchiveOptions Read()
        {
            try
            {
                using var input = File.Open(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                if (input.Length > 65536) throw new InvalidDataException("自动留存设置过大。");
                return JsonSerializer.Deserialize<CaptureArchiveOptions>(input, Json)?.Checked()
                    ?? throw new InvalidDataException("自动留存设置为空。");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            catch (JsonException error) { throw new InvalidDataException("无法读取自动留存设置。", error); }

            // Only a missing override permits fallback. Legacy XML serializes a
            // flags enum as space-separated names. Never inherit directory cleanup.
            var old = LegacyPreferences.Load(Portable.Data);
            var flags = ArchiveTrigger.All;
            if (old.Value("AutoEvents") is string events)
            {
                var names = events.Replace(',', ' ').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (!Enum.TryParse(string.Join(',', names), out flags))
                    throw new InvalidDataException("旧版自动留存操作无法识别。");
            }
            return new CaptureArchiveOptions(old.Value("AutoSave") == "true" && flags != ArchiveTrigger.None,
                flags, old.Value("AutoFolder") ?? "", old.Value("AutoName") ?? Defaults.Template,
                old.Value("AutoOverwrite") == "true", 0).Checked();
        }

        internal void Store()
        {
            Checked();
            if (Enabled)
            {
                var output = Output();
                output.Name(320, 180, DateTime.Now);
                if (File.Exists(output.DirectoryPath())) throw new IOException("路径指向已有文件，请选择文件夹。");
            }
            Directory.CreateDirectory(Portable.Data);
            string temp = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(stream, this, Json);
                    stream.Flush(true);
                }
                File.Move(temp, FilePath, true);
            }
            finally { File.Delete(temp); }
        }
    }

    private async Task ConfigureArchive(Window owner)
    {
        var dialog = new Window { Title = "自动留存成品图", Width = 590, Height = 555, MinWidth = 390, MinHeight = 320,
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        CaptureArchiveOptions initial;
        string? warning = null;
        try { initial = CaptureArchiveOptions.Read(); }
        catch (Exception error) { warning = error.Message; initial = CaptureArchiveOptions.Defaults; }
        static TextBlock Note(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 13 };
        var enabled = new CheckBox { Content = "自动留存截图", IsChecked = initial.Enabled };
        var triggers = new WrapPanel();
        var choices = new Dictionary<ArchiveTrigger, CheckBox>();
        void Add(ArchiveTrigger action, string label)
        {
            var check = new CheckBox { Content = label, IsChecked = initial.Triggers.HasFlag(action), Margin = new(0,0,16,0) };
            choices.Add(action, check);
            triggers.Children.Add(check);
        }
        Add(ArchiveTrigger.Copy, "复制截图");
        Add(ArchiveTrigger.Pin, "创建贴图");
        Add(ArchiveTrigger.Ocr, "识别文字或表格");
        Add(ArchiveTrigger.Translate, "翻译截图");
        Add(ArchiveTrigger.Save, "手动或快速保存");
        Add(ArchiveTrigger.Long, "长截图");
        Add(ArchiveTrigger.Edit, "进入编辑器");
        var folder = new TextBox { Text = initial.Folder, MaxLength = 4096,
            PlaceholderText = Path.Combine(Portable.Data, "自动保存") };
        var choose = new Button { Content = "浏览…", Margin = new(8,0,0,0) };
        DockPanel.SetDock(choose, Dock.Right);
        var template = new TextBox { Text = initial.Template, MaxLength = 512 };
        var preview = Note("");
        var overwrite = new CheckBox { Content = "覆盖同名文件（默认自动编号）", IsChecked = initial.Overwrite };
        var cleanup = new CheckBox { Content = "清理超过", IsChecked = initial.KeepDays > 0 };
        var days = new TextBox { Width = 62, Margin = new(6,0,6,0), MaxLength = 3,
            Text = initial.ConfiguredDays.ToString(CultureInfo.InvariantCulture) };
        var dayLabel = Note("天的自动留存图片");
        dayLabel.VerticalAlignment = VerticalAlignment.Center;
        var retention = new WrapPanel { Children = { cleanup, days, dayLabel } };
        var options = new StackPanel { Spacing = 8, Children = {
            triggers, Note("留存目录（留空使用数据目录中的“自动保存”）"),
            new DockPanel { Children = { choose, folder } }, Note("文件名模板"), template,
            Note("可用 $yyyy-MM-dd_HH-mm-ss$、%width%、%height%、%uuid%。支持 PNG、JPEG、BMP、TIFF 和 GIF。"),
            preview, overwrite, retention, Note("默认永久保留。启用清理后，仅在成功留存时清理 FlyPin 登记的过期成品图，不清理其他文件。")
        } };
        var cancel = new Button { Content = "取消", IsCancel = true };
        var save = new Button { Content = "保存设置", IsDefault = true, Classes = { "accent" } };
        var feedback = Note(warning ?? "");
        var body = new ScrollViewer { Content = new StackPanel { Spacing = 10, Margin = new(0,0,12,0), Children = {
            enabled, Note("每次截图只在首次触发下列已勾选操作时留存一张图片。截图历史中的原图由“原图历史”单独管理。"), options
        } } };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, save } };
        Grid.SetRow(feedback, 1);
        Grid.SetRow(actions, 2);
        dialog.Content = new Grid { Margin = new(20), RowDefinitions = new("*,Auto,Auto"), RowSpacing = 10,
            Children = { body, feedback, actions } };
        CaptureArchiveOptions Draft()
        {
            var flags = ArchiveTrigger.None;
            foreach (var (action, check) in choices) if (check.IsChecked == true) flags |= action;
            int keep = 0;
            if (enabled.IsChecked == true && cleanup.IsChecked == true &&
                (!int.TryParse(days.Text, NumberStyles.None, CultureInfo.InvariantCulture, out keep)
                || keep is < 1 or > 365)) throw new IOException("保留天数请填 1 至 365 之间的整数。");
            string path = (folder.Text ?? "").Trim();
            return new(enabled.IsChecked == true, flags, Path.IsPathFullyQualified(path) ? StoredPlace(path) : path,
                template.Text ?? "", overwrite.IsChecked == true, keep)
                { RememberedDays = keep > 0 ? keep : initial.ConfiguredDays };
        }
        void Refresh()
        {
            options.IsEnabled = enabled.IsChecked == true;
            days.IsEnabled = cleanup.IsChecked == true;
            try
            {
                var current = Draft().Output();
                preview.Text = "预览   " + Path.Combine(current.DirectoryPath(), current.Name(320, 180, DateTime.Now));
            }
            catch (Exception error) { preview.Text = error.Message; }
        }
        enabled.IsCheckedChanged += (_, _) => Refresh();
        cleanup.IsCheckedChanged += (_, _) => Refresh();
        days.TextChanged += (_, _) => Refresh();
        folder.TextChanged += (_, _) => Refresh();
        template.TextChanged += (_, _) => Refresh();
        choose.Click += async (_, _) =>
        {
            try
            {
                var picked = await dialog.StorageProvider.OpenFolderPickerAsync(new() { Title = "选择自动留存目录" });
                if (picked.FirstOrDefault()?.TryGetLocalPath() is string path) folder.Text = path;
            }
            catch (Exception error) { feedback.Text = error.Message; }
        };
        bool storing = false;
        cancel.Click += (_, _) => dialog.Close(false);
        dialog.Closing += (_, e) => { if (storing) e.Cancel = true; };
        save.Click += async (_, _) =>
        {
            if (storing) return;
            try
            {
                var draft = Draft();
                storing = true;
                body.IsEnabled = actions.IsEnabled = false;
                await Task.Run(draft.Store);
                storing = false;
                dialog.Close(true);
            }
            catch (Exception error) { feedback.Text = error.Message; }
            finally { storing = false; body.IsEnabled = actions.IsEnabled = true; }
        };
        Refresh();
        await ShowSettingsDialog(dialog, owner);
    }
}
