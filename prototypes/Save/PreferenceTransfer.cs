using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Avalonia.Platform.Storage;
using FlyPin.Core;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private sealed partial class PreferenceEditor
    {
        private static readonly string[] PreferenceKeys =
            ["CaptureKey", "PinKey", "DelayKey", "RestoreKey", "ClosePinsKey", "CopyKey"];

        // Standalone XML is deliberately an allowlist. Do not serialize the
        // view model, login registrations, cleanup policies, or AI instructions.
        private byte[] ExportDraft()
        {
            if (pendingColor != null) throw new InvalidDataException("请检查标注颜色。");
            draft.Validate();
            var style = draft.Look;
            var plan = draft.Plan;
            var root = new XElement("Preferences",
                new XElement("Theme", draft.Theme switch { 1 => "Light", 2 => "Dark", _ => "System" }),
                new XElement("CloseToTray", draft.Tray), new XElement("Hotkeys", draft.Global),
                new XElement("PauseFullscreen", draft.Pause), new XElement("OcrDirectCopy", draft.OcrCopy),
                new XElement(ProfilePreferences.DisplayPrivacyField, draft.Privacy),
                new XElement(ProfilePreferences.OpenAsPinsField, draft.OpenPins),
                new XElement(ProfilePreferences.RegionReleaseField, draft.ToolbarOnRelease),
                new XElement("HistoryLimit", draft.History), new XElement("RegionHistoryLimit", draft.Regions),
                PreferenceKeys.Select((k, i) => new XElement(k, draft.Keys[i])),
                new XElement("CaptureSetup", new XElement("Placement", plan.Placement),
                    new XElement("X", plan.X), new XElement("Y", plan.Y), new XElement("Width", plan.Width),
                    new XElement("Height", plan.Height), new XElement("LockRatio", plan.LockRatio),
                    new XElement("DelaySeconds", plan.Seconds)),
                new XElement("QuickFolder", draft.Quick.Folder), new XElement("QuickName", draft.Quick.Template),
                new XElement("QuickOverwrite", draft.Quick.Overwrite), new XElement("QuickNotify", draft.Quick.Notify),
                new XElement("FlyPinCaptureGuides", JsonSerializer.Serialize(draft.Guides)),
                new XElement("FlyPinSelectionMouse", JsonSerializer.Serialize(draft.Mouse)),
                new XElement("FlyPinRegionToolbar", draft.Toolbar.Encode()),
                new XElement("FlyPinLongCapture", JsonSerializer.Serialize(draft.Scroll)),
                new XElement("Animations", style.Animations), new XElement("EditorSky", style.EditorSky),
                new XElement("InkArgb", style.InkArgb), new XElement("ArrowWidth", style.ArrowWidth),
                new XElement("BoxWidth", style.BoxWidth), new XElement("PenWidth", style.PenWidth),
                new XElement("MosaicSize", style.MosaicSize), new XElement("TextPixels", style.TextPixels),
                new XElement("FeedbackFormat", style.FeedbackFormat),
                new XElement("DoubleClickPin", draft.Pins.DoubleClickCloses), new XElement("PinOpacity", draft.Pins.PinOpacity));
            using var output = new MemoryStream();
            root.Save(output);
            output.Position = 0;
            _ = ProfilePreferences.PrepareSettings(output);
            return output.ToArray();
        }

        private async Task ImportDraft()
        {
            using var selected = (await view.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "导入配置", FileTypeFilter = [SettingsFileType], AllowMultiple = false
            })).FirstOrDefault();
            if (selected == null) return;
            using var input = await selected.OpenReadAsync();
            var next = draft.Copy();
            await Task.Run(() => LoadDraft(input, next));
            draft = next;
            pendingColor = null;
            Display("系统");
            Feedback("已载入草稿，请核对快捷键、截图与保存选项，点击应用设置后生效。");
        }

        private static void LoadDraft(Stream input, PreferenceDraft next)
        {
            using var reader = XmlReader.Create(input, new XmlReaderSettings
            {
                XmlResolver = null, DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 8_388_608
            });
            var xml = XDocument.Load(reader).Root ?? throw new InvalidDataException("配置文件为空。");
            using var normalized = new MemoryStream();
            xml.Save(normalized);
            normalized.Position = 0;
            var files = ProfilePreferences.PrepareSettings(normalized);
            string? Field(string name)
            {
                if (xml.Elements(name).Take(2).Count() > 1 || xml.Element(name)?.HasElements == true)
                    throw new InvalidDataException("配置字段重复或无效。" + name);
                return xml.Element(name)?.Value;
            }
            var before = next.Look;
            next.Look = ClassicAppearance.FromFields(Field, before);
            if (Field("DoubleClickPin") is string close)
                next.Pins = next.Pins with { DoubleClickCloses = XmlConvert.ToBoolean(close.Trim()) };
            if (Field("PinOpacity") is string opacity)
            {
                int value = XmlConvert.ToInt32(opacity.Trim());
                if (value is < 20 or > 100) throw new InvalidDataException("贴图不透明度应为 20–100%。");
                next.Pins = next.Pins with { PinOpacity = value };
            }
            if (files.Count == 0 && before == next.Look && Field("DoubleClickPin") == null && Field("PinOpacity") == null)
                throw new InvalidDataException("文件中没有可导入的常用设置。");

            // Readers only see fixed filenames from the checked projection.
            var temp = Directory.CreateTempSubdirectory("FlyPin-settings-");
            string path = temp.FullName;
            try
            {
                foreach (var (name, bytes) in files) File.WriteAllBytes(Path.Combine(path, name), bytes);
                bool Flag(string key, bool previous) => files.TryGetValue(key, out var bytes) ? bytes[0] == '1' : previous;
                next.Global = Flag("global-f1", next.Global);
                next.Pause = Flag("pause-fullscreen", next.Pause);
                next.Tray = Flag(ProfilePreferences.CloseToTrayFile, next.Tray);
                next.OpenPins = Flag(ProfilePreferences.OpenAsPinsFile, next.OpenPins);
                next.ToolbarOnRelease = Flag(ProfilePreferences.RegionReleaseFile, next.ToolbarOnRelease);
                next.OcrCopy = Flag(ProfilePreferences.OcrCopyFile, next.OcrCopy);
                if (DesktopWindowPrivacy.Supported) next.Privacy = Flag(ProfilePreferences.DisplayPrivacyFile, next.Privacy);
                if (files.ContainsKey("theme.txt")) next.Theme = ThemePreference.Read(path);
                if (files.ContainsKey(HistoryLimits.LimitFile(false))) next.History = HistoryLimits.Read(path);
                if (files.ContainsKey(HistoryLimits.LimitFile(true))) next.Regions = HistoryLimits.Read(path, true);
                if (files.ContainsKey("capture-setup.json")) next.Plan = CapturePlan.Read(path);
                if (files.ContainsKey(ProfilePreferences.GuideFile)) next.Guides = CaptureGuideSettings.Read(path);
                if (files.ContainsKey(ProfilePreferences.MouseFile)) next.Mouse = SelectionMouseSettings.Read(path);
                if (files.ContainsKey(ProfilePreferences.ToolbarFile)) next.Toolbar = RegionToolbarSettings.Read(path);
                if (files.ContainsKey(ProfilePreferences.LongCaptureFile)) next.Scroll = LongCaptureSettings.Read(path);
                if (files.TryGetValue("quick-save.json", out var quick))
                    next.Quick = JsonSerializer.Deserialize<QuickOptions>(quick) ?? throw new InvalidDataException("快速保存配置为空。");
                if (files.ContainsKey(ShortcutProfile.FileName))
                {
                    var keys = ShortcutProfile.Read(path);
                    for (int i = 0; i < keys.Length; i++)
                        if (xml.Element(PreferenceKeys[i]) != null) next.Keys[i] = keys[i];
                }
                next.Validate();
            }
            finally
            {
                foreach (string file in files.Keys) File.Delete(Path.Combine(path, file));
                temp.Delete();
            }
        }
    }
}
