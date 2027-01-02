using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using FlyPin.Core;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // Controls never mutate live preferences. A page can be rebuilt or the
    // entire draft replaced without losing edits on another page.
    private sealed record PreferenceDraft
    {
        public override string ToString() => "FlyPin 设置草稿";
        internal bool Tray = true, Privacy, Login, FileMenu, Documents, OpenPins, Updates = true;
        // Unsupported desktops keep the Windows preference for XML round trips.
        // It must never become the checked state of the disabled system switch.
        internal bool? PortablePrivacy;
        internal bool Global = true, Pause, ToolbarOnRelease = true, OcrCopy;
        internal int Theme = ThemePreference.SystemIndex, History = 100, Regions = 100;
        internal string SaveFolder = "", Model = "", Instructions = "";
        private LanguageService translation = new();
        internal LanguageService Translation
        {
            get => translation;
            set
            {
                // An imported provider switch bypasses the service picker.
                // Consent to save or remove one connection never transfers.
                if (translation.Custom != value.Custom) RememberTranslation = null;
                translation = value;
            }
        }
        internal bool? RememberTranslation;
        internal string VisionAddress = "", VisionKey = "";
        internal string[] Keys = [.. ShortcutProfile.Defaults];
        internal ClassicAppearance Look = new();
        internal CaptureGuideSettings Guides = new();
        internal LongCaptureSettings Scroll = new();
        internal RegionToolbarSettings Toolbar = RegionToolbarSettings.Defaults;
        internal SelectionMouseSettings Mouse = new();
        internal PinSessionSettings Pins = new(true, false);
        internal QuickOptions Quick = QuickOptions.Defaults;
        internal CaptureArchiveOptions Archive = CaptureArchiveOptions.Defaults;
        internal CapturePlan Plan = new();

        internal PreferenceDraft Copy() => this with
        {
            Keys = [.. Keys], Toolbar = Toolbar with { Items = [.. Toolbar.Items] }
        };

        internal void Validate()
        {
            Translation.Validate();
            if (VisionAddress.Length != 0 || VisionKey.Length != 0)
                _ = ChatConnection.Create(VisionAddress, Model, VisionKey);
            Look.Validate();
            Plan.Validate();
            HistoryLimits.Validate(History);
            HistoryLimits.Validate(Regions);
            _ = Toolbar.Encode();
            _ = ShortcutProfile.Parse(Keys);
            _ = Quick.Name(320, 180, DateTime.Now);
            if (Model.Length > 512 || Model.Any(char.IsControl) ||
                Instructions.Length > 4000 || Instructions.Contains('\0'))
                throw new InvalidDataException("请检查视觉识别页面中的模型和统一要求。");
        }
    }

    private sealed partial class PreferenceEditor(SaveWindow host, ClassicPreferences view)
    {
        private PreferenceDraft original = new(), draft = new();
        private readonly Dictionary<string, string?> unavailable = new();
        private readonly List<string> warnings = new();
        private static string Data => Portable.Data;

        private PreferenceDraft ReadPreferences()
        {
            T Read<T>(string label, Func<T> load, T fallback)
            {
                try { return load(); }
                catch (Exception e) { warnings.Add(label + "读取失败，未更改时会保留原文件。" + e.Message); return fallback; }
            }
            bool SystemOption(string key, Func<(bool Enabled, string? Unavailable)> get)
            {
                try
                {
                    var state = get();
                    unavailable[key] = state.Unavailable;
                    return state.Enabled;
                }
                catch (Exception e) { unavailable[key] = e.Message; return false; }
            }
            string Instructions()
            {
                var file = new FileInfo(Path.Combine(Data, "question-instructions.txt"));
                if (!file.Exists) return "";
                if (file.LinkTarget != null || file.Length > 16000)
                    throw new InvalidDataException("统一要求文件无效。");
                return File.ReadAllText(file.FullName, new UTF8Encoding(false, true)).Trim();
            }
            return new PreferenceDraft
            {
                Tray = Read("托盘", () => CloseToTrayPreference.Read(Data), true),
                Privacy = SystemOption("privacy", DesktopWindowPrivacy.State),
                PortablePrivacy = DesktopWindowPrivacy.Supported ? null :
                    Read<bool?>("录制隐形偏好", () => DesktopWindowPrivacy.Preference.Read(Data), null),
                Login = SystemOption("login", LoginStartup.Read),
                FileMenu = SystemOption("menu", FileManagerIntegration.Read),
                Documents = SystemOption("documents", FileManagerIntegration.ReadDocuments),
                OpenPins = Read("打开图片", () => OpenAsPins.Read(Data), false),
                Updates = Read("检查更新", StartupEnabled, true),
                Global = host.waylandShortcutsReady ? host.PortalKeysActive : host.GlobalF1.IsChecked == true,
                Pause = host.PauseFullscreen.IsChecked == true,
                ToolbarOnRelease = RegionReleasePreference.ShowToolbar(),
                OcrCopy = Read("识字复制", () => OcrCopyPreference.Read(Data), false),
                Theme = DesktopTheme.Index, Look = DesktopTheme.Appearance,
                History = Read("历史截图", () => HistorySettings.Read(Data), 100),
                Regions = Read("历史选区", () => HistorySettings.Read(Data, true), 100),
                SaveFolder = Read("PNG 默认保存目录", host.history.ConfiguredFolder, ""),
                Model = LanguageService.Vision?.Model ?? QuestionWindow.ReadModel(),
                VisionAddress = LanguageService.Vision?.Address.AbsoluteUri ?? "", VisionKey = LanguageService.Vision?.Token ?? "",
                Translation = LanguageService.Current,
                Instructions = Read("统一要求", Instructions, ""),
                Keys = Read("快捷键", () =>
                {
                    var keys = ShortcutProfile.Read(Data);
                    ShortcutProfile.Parse(keys);
                    return keys;
                }, ShortcutProfile.Defaults.ToArray()),
                Guides = Read("辅助线", () => CaptureGuideSettings.Read(Data), CaptureGuideSettings.Defaults),
                Scroll = Read("长截图", () => LongCaptureSettings.Read(Data), LongCaptureSettings.Defaults),
                Toolbar = Read("选区工具栏", () => RegionToolbarSettings.Read(Data), RegionToolbarSettings.Defaults),
                Mouse = Read("鼠标", () => SelectionMouseSettings.Read(Data), SelectionMouseSettings.Defaults),
                Pins = Read("贴图", () => PinSessionSettings.Load(Data), new PinSessionSettings(true, false)),
                Quick = Read("快速保存", QuickOptions.Read, QuickOptions.Defaults),
                Archive = Read("自动留存", CaptureArchiveOptions.Read, CaptureArchiveOptions.Defaults),
                Plan = Read("自定义截图", () => CapturePlan.Read(Data), new CapturePlan())
            };
        }

        private static void Replace(string path, byte[] bytes)
        {
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes);
                    stream.Flush(true);
                }
                File.Move(temp, path, true);
            }
            finally { File.Delete(temp); }
        }

        // Only touched files participate. Validate first and reverse completed
        // writes in reverse order if a registration, shortcut or write fails.
        private Task Commit() => CommitPreferences(LoginStartup.Set);

        private async Task CommitPreferences(Action<bool> setLogin)
        {
            var old = original;
            var next = draft;
            var undo = new Stack<Action>();
            void Save(string name, Action<string> write)
            {
                Directory.CreateDirectory(Data);
                string path = Path.Combine(Data, name);
                var file = new FileInfo(path);
                if (file.LinkTarget != null || Directory.Exists(path) ||
                    file.Exists && (file.Attributes.HasFlag(FileAttributes.ReparsePoint) || file.Length > 8_388_608))
                    throw new IOException("无法安全写入设置文件 " + name);
                byte[]? before = file.Exists ? File.ReadAllBytes(path) : null;
                write(path);
                undo.Push(() => { if (before == null) File.Delete(path); else Replace(path, before); });
            }
            void Change(bool before, bool after, Action<bool> set)
            {
                if (before == after) return;
                set(after);
                undo.Push(() => set(before));
            }
            try
            {
                if (old.Translation.Options != next.Translation.Options)
                    Save(LanguageService.ChoicesFile, p => Replace(p, JsonSerializer.SerializeToUtf8Bytes(next.Translation.Options)));
                if (old.Look != next.Look) Save(ClassicAppearance.FileName, p => Replace(p, JsonSerializer.SerializeToUtf8Bytes(next.Look)));
                if (old.Theme != next.Theme) Save("theme.txt", _ => ThemePreference.Write(Data, next.Theme));
                if (old.Tray != next.Tray) Save(ProfilePreferences.CloseToTrayFile, _ => CloseToTrayPreference.Write(Data, next.Tray));
                if (old.OpenPins != next.OpenPins) Save(ProfilePreferences.OpenAsPinsFile, _ => OpenAsPins.Write(Data, next.OpenPins));
                if (old.ToolbarOnRelease != next.ToolbarOnRelease) Save(ProfilePreferences.RegionReleaseFile, _ => RegionReleasePreference.Write(Data, next.ToolbarOnRelease));
                if (old.OcrCopy != next.OcrCopy) Save(ProfilePreferences.OcrCopyFile, _ => OcrCopyPreference.Write(Data, next.OcrCopy));
                if (old.Scroll != next.Scroll) Save(LongCaptureSettings.FileName, _ => next.Scroll.Store(Data));
                if (old.Guides != next.Guides) Save(CaptureGuideSettings.FileName, _ => next.Guides.Store(Data));
                if (old.Mouse != next.Mouse) Save(SelectionMouseSettings.FileName, _ => next.Mouse.Store(Data));
                if (old.Toolbar.Encode() != next.Toolbar.Encode()) Save(ProfilePreferences.ToolbarFile, _ => next.Toolbar.Store(Data));
                if (old.Pins != next.Pins) Save(ProfilePreferences.PinSessionFile, _ => next.Pins.Store(Data));
                if (old.Plan != next.Plan) Save("capture-setup.json", _ => next.Plan.Write(Data));
                if (old.Quick != next.Quick) Save("quick-save.json", _ => next.Quick.Store());
                if (old.Archive != next.Archive) Save("capture-archive.json", _ => next.Archive.Store());
                if (old.Model != next.Model) Save("question-model.txt", p => Replace(p, Encoding.UTF8.GetBytes(next.Model.Trim())));
                if (old.Instructions != next.Instructions) Save("question-instructions.txt", p => Replace(p, Encoding.UTF8.GetBytes(next.Instructions.Trim())));
                if (StartupOffersAvailable && old.Updates != next.Updates)
                    Save("update-startup.txt", _ => PortableLaunch.SaveStartupCheck(Data, next.Updates));
                if (old.History != next.History)
                {
                    await LegacyReview.SaveLimit(Data, next.History);
                    undo.Push(() => HistoryLimits.Write(Data, old.History, false));
                }
                if (old.Regions != next.Regions)
                {
                    await LegacyReview.SaveLimit(Data, next.Regions, true);
                    undo.Push(() => HistoryLimits.Write(Data, old.Regions, true));
                }
                if (old.SaveFolder != next.SaveFolder)
                    undo.Push(host.history.SetDefaultFolder(next.SaveFolder));
                if (unavailable.GetValueOrDefault("login") == null) Change(old.Login, next.Login, setLogin);
                if (unavailable.GetValueOrDefault("menu") == null) Change(old.FileMenu, next.FileMenu, FileManagerIntegration.Set);
                if (unavailable.GetValueOrDefault("documents") == null) Change(old.Documents, next.Documents, enabled => FileManagerIntegration.Documents(enabled));
                if (!DesktopWindowPrivacy.Supported)
                {
                    if (next.PortablePrivacy is bool privacy && old.PortablePrivacy != privacy)
                        Save(ProfilePreferences.DisplayPrivacyFile, _ => DesktopWindowPrivacy.Preference.Write(Data, privacy));
                }
                else if (unavailable.GetValueOrDefault("privacy") == null)
                    Change(old.Privacy, next.Privacy, enabled => DesktopWindowPrivacy.Set(view, enabled));
                if (!old.Keys.SequenceEqual(next.Keys))
                {
                    var previous = host.bindings;
                    Save(ShortcutProfile.FileName, _ => host.ApplyBindings(next.Keys));
                    if (host.waylandShortcutsReady)
                        undo.Push(() => { host.bindings = previous; host.RefreshTrayShortcuts(); });
                }
                if (next.RememberTranslation is bool remember)
                {
                    // Commit the protected record last. On a vault failure
                    // restore the old reference along with all other settings.
                    var service=next.Translation;
                    string profile=Data, id=remember ? Guid.NewGuid().ToString("N") : "";
                    Save(QuestionVault.TranslationRef(service.Custom),p=>
                    {
                        if (remember) Replace(p,Encoding.UTF8.GetBytes(id));
                        else File.Delete(p);
                    });
                    await Task.Run(()=>QuestionVault.SaveTranslation(profile,service,id));
                    next.RememberTranslation=null;
                }
            }
            catch (Exception error)
            {
                var failures = new List<string>();
                while (undo.TryPop(out var revert))
                    try { revert(); } catch (Exception failure) { failures.Add(failure.Message); }
                if (failures.Count > 0) throw new IOException(error.Message + " 部分更改未能还原。" + string.Join(" ", failures), error);
                throw;
            }
            LanguageService.Current = next.Translation;
            if (next.VisionAddress != old.VisionAddress || next.Model != old.Model || next.VisionKey != old.VisionKey)
                LanguageService.Vision = next.VisionAddress.Length != 0 &&
                    (!QuestionModel.Presets.Any(p => p.Endpoint == next.VisionAddress) || next.VisionKey.Length > 0)
                    ? ChatConnection.Create(next.VisionAddress, next.Model, next.VisionKey) : null;
            original = next.Copy();
            if ((host.GlobalF1.IsVisible || host.CanPausePortal) && old.Pause != next.Pause)
                host.PauseFullscreen.IsChecked = next.Pause;
            if (host.GlobalF1.IsVisible && old.Global != next.Global) host.GlobalF1.IsChecked = next.Global;
            DesktopTheme.Appearance = next.Look;
            if (host.workbench && old.Look.EditorSky != next.Look.EditorSky)
                host.workbenchSky.InvalidateVisual();
            if (old.Theme != next.Theme && Application.Current is { } app) DesktopTheme.Apply(app, next.Theme);
            if (old.SaveFolder != next.SaveFolder) host.Folder.Text = ResolvePlace(next.SaveFolder);
            if (old.Pins != next.Pins) host.ApplyPinSessionSettings(next.Pins);
        }
    }
}
