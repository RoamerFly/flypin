using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FlyPin.Core;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private static bool ReviewEntryExists(string path, bool directory)
    {
        FileSystemInfo entry = directory ? new DirectoryInfo(path) : new FileInfo(path);
        if (entry.LinkTarget != null) throw new IOException("截图历史和旧版基准不能使用链接。");
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("截图历史和旧版基准不能使用链接。");
        if (((attributes & FileAttributes.Directory) != 0) != directory)
            throw new IOException(directory ? "截图历史目录被同名文件占用。" : "截图记录不能是目录。");
        return true;
    }

    private static string? FindLegacyBaseline(string folder)
    {
        folder = Path.GetFullPath(folder);
        if (!ReviewEntryExists(folder, true)) return null;
        string path = Path.Combine(folder, "baseline.flypin");
        return ReviewEntryExists(path, false) ? path : null;
    }

    private static async Task<(int Added, int Duplicates, bool? BaselineAdded)> StageReviews(
        string source, string data, string staging, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string? baseline = FindLegacyBaseline(source);
        var folder = Path.Combine(source, "history");
        bool hasHistory = ReviewEntryExists(folder, true);
        if (!hasHistory && baseline == null) return (0, 0, null);
        IEnumerable<string> Documents(string dir)
        {
            foreach (string path in Directory.EnumerateFileSystemEntries(dir, "*.flypin", new EnumerationOptions
            {
                MatchCasing = MatchCasing.CaseInsensitive, AttributesToSkip = 0,
                IgnoreInaccessible = false
            }))
            {
                token.ThrowIfCancellationRequested();
                if (!ReviewEntryExists(path, false)) throw new IOException("截图记录已变化，请重新检查。");
                yield return path;
            }
        }
        string target = Path.Combine(staging, "history");
        var existing = Path.Combine(data, "history");
        var known = new HashSet<string>(StringComparer.Ordinal);
        async Task Remember(string path)
        {
            token.ThrowIfCancellationRequested();
            await using var stream = File.OpenRead(path);
            known.Add(Convert.ToHexString(await SHA256.HashDataAsync(stream, token)));
        }
        // The local baseline slot is replaceable. Only durable history
        // entries count as already imported.
        if (ReviewEntryExists(existing, true))
            foreach (string path in Documents(existing)) await Remember(path);

        int added = 0, duplicates = 0;
        async Task<bool> Stage(string path)
        {
            token.ThrowIfCancellationRequested();
            bool imported = await LegacyReview.Import(path, target, token, known);
            if (imported) added++; else duplicates++;
            return imported;
        }
        try
        {
            // Preserve the named history entry if the legacy standalone
            // baseline is a byte-for-byte copy of one of those records.
            if (hasHistory)
                foreach (string path in Documents(folder)) await Stage(path);
            if (baseline != null && FindLegacyBaseline(source) == null)
                throw new IOException("旧版独立基准已变化，请重新检查。");
            bool? baselineAdded = baseline == null ? null : await Stage(baseline);
            token.ThrowIfCancellationRequested();
            return (added, duplicates, baselineAdded);
        }
        finally { File.Delete(target + ".import.lock"); }
    }

    private static string ProfileSource(string input, string data)
    {
        if (!Path.IsPathFullyQualified(input)) throw new IOException("请填写来源 FlyPin 的完整目录。");
        string source = Path.GetFullPath(input);
        if (Directory.Exists(Path.Combine(source, "env", "data")))
        {
            if (new DirectoryInfo(source).LinkTarget != null || new DirectoryInfo(Path.Combine(source, "env")).LinkTarget != null)
                throw new IOException("来源安装目录和 env 目录不能是链接。");
            source = Path.Combine(source, "env", "data");
        }
        if (!Directory.Exists(source) || new DirectoryInfo(source).LinkTarget != null)
            throw new IOException("请选择来源安装目录或其中的 env/data 目录。");
        static bool ContainsDirectory(string root, string folder)
        {
            string relative = Path.GetRelativePath(root, folder);
            return !Path.IsPathRooted(relative) && relative != ".." &&
                !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
        }
        // The source must not include the live profile, or reside inside it
        // (including the pending import and rollback directories).
        if (ContainsDirectory(source, data) || ContainsDirectory(data, source))
            throw new IOException("请选择与现用目录分开的来源资料副本。");
        return source;
    }

    private static Task<string> StageProfile(ProfileTransfer.Draft draft, string input, string data,
        bool settings, bool records, bool pins, CancellationToken token) =>
        StageProfileSource(draft, ProfileSource(input,data), data, settings, records, pins, token);

    private static async Task<string> StageProfileSource(ProfileTransfer.Draft draft, string source, string data,
        bool settings, bool records, bool pins, CancellationToken token)
    {
        string staging = draft.Staging;
        string session = "";
        IReadOnlyDictionary<string, byte[]>? preferences = null;
        int reviews = 0, positions = 0, sessions = 0, duplicates = 0;
        bool? baselineAdded = null;
        if (settings)
        {
            preferences = ProfilePreferences.Prepare(source, data, SettingsExport.Fields(source, explicitOnly: true));
            foreach (var (name, bytes) in preferences)
                await File.WriteAllBytesAsync(Path.Combine(staging, name), bytes, token);
            SettingsExport.ValidatePages(staging);
            if (File.Exists(Path.Combine(staging, "quick-save.json"))) _ = QuickExportFields(staging);
            if (File.Exists(Path.Combine(staging, ShortcutProfile.FileName)))
                ShortcutProfile.Parse(ShortcutProfile.Read(staging));
            if (File.Exists(Path.Combine(staging, ProfilePreferences.PinSessionFile)))
            {
                var effective = PinSessionSettings.ForImport(data, staging);
                session = $"\n迁移后贴图会话恢复{(effective.RestoreSession ? "开启" : "关闭")}，" +
                    $"关闭贴图前确认{(effective.ConfirmPinClose ? "开启" : "关闭")}。本机已有设置优先。";
            }
        }
        if (records)
        {
            foreach (var name in new[] { "capture-regions.txt", RegionHistoryStore.FileName })
                foreach (var root in new[] { data, source })
                    if (new FileInfo(Path.Combine(root,name)).LinkTarget != null)
                        throw new IOException("选区历史文件不能是链接。");
            positions = new RegionHistoryStore(data).MergeInto(source, staging);
            (reviews, duplicates, baselineAdded) = await StageReviews(source, data, staging, token);
        }
        string queue = "";
        if (pins) (sessions, queue) = PinWindow.ImportLegacyPins(source, data, draft, token);
        draft.Inspect(token);
        string changes = preferences == null ? "" : DescribeSettings(draft, preferences);
        return $"读取 {preferences?.Count ?? 0} 项配置、{sessions} 张未关闭贴图。新增 {reviews} 条截图记录、{positions} 个选区。"
            + (duplicates == 0 ? "" : $"跳过 {duplicates} 条重复记录。")
            + (baselineAdded switch
            {
                true => "\n新增记录中包含旧版独立基准，可在截图历史中打开。",
                false => "\n旧版独立基准与已有记录相同，已计入重复记录。",
                null => ""
            })
            + session
            + (changes.Length == 0 ? "" : "\n\n以下设置将在重启后更改\n" + changes + "\n")
            + (queue.Length == 0 ? "" : "\n" + queue) +
            $"\n共需变更 {draft.Count} 个文件，其中 {draft.Replacements} 个本机文件会先备份。";
    }

    private async void OpenProfileImport()
    {
        if (closed || capturing || pinExport || savingImage || CaptureDialog != null ||
            !IsEnabled || OwnedWindows.Any(w => w.IsVisible)) return;
        try { await ImportProfile(this); }
        catch (Exception error) { if (!closed) Report(error.Message); }
    }

    private async Task ImportProfile(Window owner)
    {
        var transfer = new ProfileTransfer(Portable.Data);
        var dialog = new Window { Title = "迁移 FlyPin 资料", Width = 570, Height = 460, MinWidth = 465,
            MinHeight = 365, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var path = new TextBox { PlaceholderText = "来源 FlyPin 目录或其中的 env/data" };
        ConfigureEditor(path);
        var browse = new Button { Content = "选择目录" };
        var row = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8, Children = { path, browse } };
        Grid.SetColumn(browse, 1);
        var settings = new CheckBox { Content = "外观、托盘设置、保存目录与收藏、截图偏好和快捷键" };
        var history = new CheckBox { Content = "合并截图历史、独立基准、复拍、标注和选区记忆", IsChecked = true };
        var pins = new CheckBox { Content = "恢复贴图与分组，合并最近关闭记录（本机优先）", IsChecked = true };
        var options = new StackPanel { Spacing = 6, Children = { row, settings, history, pins } };
        var note = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var hint = new TextBlock { TextWrapping = TextWrapping.Wrap,
            Text = "请先退出来源端 FlyPin。原资料保持不变。勾选偏好后，导入值将替换本机对应设置。模型密钥、登录启动项不会迁移。跨系统的外部路径需要重新定位。" };
        var action = new Button { Content = "检查副本",
            HotKey = new Avalonia.Input.KeyGesture(Avalonia.Input.Key.Enter, Avalonia.Input.KeyModifiers.Control) };
        action.Classes.Add("accent");
        var undo = new Button { Content = "撤销上次导入" };
        var cancel = new Button { Content = "关闭" };
        var actions = new WrapPanel { Children = { action, undo, cancel } };
        foreach (var item in actions.Children) item.Margin = new(0,0,8,0);
        var body = new StackPanel { Margin = new(22), Spacing = 16, Children = { hint, options, note, actions } };
        dialog.Content = new ScrollViewer { Content = body };
        ProfileTransfer.Draft? draft = null;
        CancellationTokenSource? checking = null;
        bool undoing = false;
        void Refresh()
        {
            bool pending = transfer.Pending;
            options.IsEnabled = checking == null && !pending && draft == null && !undoing;
            action.Content = pending ? "取消待办" : undoing ? "确认撤销" : draft == null ? "检查副本" : "确认导入";
            undo.IsVisible = !pending && !undoing && draft == null && transfer.CanUndo;
            cancel.Content = checking != null ? "停止" : draft != null || undoing ? "返回" : "关闭";
        }
        Refresh();
        if (transfer.Pending) note.Text = "已有待办。请正常退出并重新打开 FlyPin 生效，或取消待办。";
        browse.Click += async (_, _) =>
        {
            try
            {
                var picked = await dialog.StorageProvider.OpenFolderPickerAsync(new() { Title = "选择来源资料目录" });
                if (picked.FirstOrDefault()?.TryGetLocalPath() is string folder) path.Text = folder;
            }
            catch (Exception error) { note.Text = error.Message; }
        };
        undo.Click += (_, _) =>
        {
            undoing = true;
            note.Text = "下次启动时恢复导入前的设置、移除本次新增的记录和贴图。最近关闭记录如有变化，保留当前队列。已修改的文件会保留。";
            Refresh();
        };
        void Back()
        {
            if (checking != null) { checking.Cancel(); return; }
            if (draft == null && !undoing) { dialog.Close(false); return; }
            draft?.Dispose();
            draft = null;
            undoing = false;
            note.Text = "";
            Refresh();
        }
        DesktopKeys.AddMacCommand(dialog, action, Avalonia.Input.Key.Enter);
        cancel.Click += (_, _) => Back();
        dialog.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Escape) { e.Handled = true; Back(); } };
        dialog.Closing += (_, e) => { if (checking != null) { checking.Cancel(); e.Cancel = true; } };
        action.Click += async (_, _) =>
        {
            if (checking != null) return;
            try
            {
                if (transfer.Pending)
                {
                    transfer.CancelPending();
                    note.Text = "待办已取消，本机资料未改变。";
                }
                else if (undoing || draft != null)
                {
                    if (undoing) transfer.UndoOnRestart(); else draft!.Queue();
                    undoing = false;
                    draft = null;
                    note.Text = "待办已保存。请正常退出并重新打开 FlyPin 生效。";
                }
                else
                {
                    if (settings.IsChecked != true && history.IsChecked != true && pins.IsChecked != true)
                        throw new IOException("请至少选择一类资料。");
                    string input = path.Text?.Trim() ?? "", data = Portable.Data;
                    bool prefs = settings.IsChecked == true, records = history.IsChecked == true, includePins = pins.IsChecked == true;
                    using var cts = checking = new CancellationTokenSource();
                    action.IsEnabled = undo.IsEnabled = false;
                    Refresh();
                    note.Text = records ? "正在校验截图历史、独立基准、图片像素和标注…" : "正在校验所选资料…";
                    // Validate before Begin creates a staging directory. A rejected
                    // parent source must remain completely untouched.
                    var source = await Task.Run(() => ProfileSource(input, data), cts.Token);
                    cts.Token.ThrowIfCancellationRequested();
                    draft = transfer.Begin();
                    note.Text = await Task.Run(() => StageProfileSource(draft, source, data, prefs, records, includePins, cts.Token), cts.Token);
                    cts.Token.ThrowIfCancellationRequested();
                    if (draft.Count == 0)
                    {
                        draft.Dispose();
                        draft = null;
                        note.Text += "\n没有需要导入的变更。";
                    }
                }
            }
            catch (Exception error)
            {
                draft?.Dispose();
                draft = null;
                note.Text = error is OperationCanceledException ? "已停止检查。" : "未能迁移。" + error.Message;
            }
            finally
            {
                checking = null;
                action.IsEnabled = undo.IsEnabled = true;
                Refresh();
            }
        };
        dialog.Opened += (_, _) => path.Focus();
        try { await ShowSettingsDialog(dialog, owner); }
        finally { draft?.Dispose(); }
    }
}
