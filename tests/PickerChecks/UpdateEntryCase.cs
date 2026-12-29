#if CLASSIC_NATIVE
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FlyPin.Updates;
using Evidence = FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckUpdateEntry(IClassicDesktopStyleApplicationLifetime app)
    {
        if (app.MainWindow != this || !workbench || IsVisible || canReactivate || tray != null ||
            registered.Count != 0 || portalKeys != null || updateCheck || settingsCaptures.Count != 0 || PortableLaunch.Managed ||
            Portable.Data != Path.Combine(Path.GetFullPath(Evidence.Root),"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Requires an isolated hidden workbench and fresh data");
        string[] all = ["tray","about"];
        var routes = Environment.GetEnvironmentVariable("FLYPIN_UPDATE_ENTRY")?.Split(',') ?? all;
        if (routes.Except(all).Any() || routes.Distinct().Count() != routes.Length)
            throw new ArgumentException("Unknown or repeated update entry");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(22));
        Task Wait(Func<bool> ready,string step) => InkUndoCase.Until(ready,step,deadline.Token);
        static Button? Find(Control parent,string text) => parent.GetVisualDescendants().OfType<Button>()
            .SingleOrDefault(b => b.Content as string == text && b.IsEffectivelyVisible && b.IsEffectivelyEnabled);
        static void Click(Control parent,string text) =>
            (Find(parent,text) ?? throw new IOException("Unavailable button " + text))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        string version = typeof(SaveWindow).Assembly.GetName().Version!.ToString(3);
        foreach (string route in routes)
        {
            int requests = 0;
            bool cancelled = false;
            string notes = "隔离版本说明 " + route + "\n保留原有截图设置";
            async Task<UpdatePreview?> Read(string address, string format, CancellationToken stop)
            {
                if (address != "" || format != "zip") throw new IOException("Unexpected update source");
                switch (++requests)
                {
                    case 1: return new(version,"0.0.0","","","current.zip",1,UpdateAction.Current,null);
                    case 2: throw new IOException("模拟清单不可用");
                    case 3:
                        try { await Task.Delay(Timeout.Infinite,stop); }
                        finally { cancelled = stop.IsCancellationRequested; }
                        throw new InvalidOperationException();
                    case 4: return new("99.2.1","0.0.0",notes,"隔离检查","preview.zip",1,UpdateAction.Stage,null);
                    default: throw new IOException("Unexpected duplicate update check");
                }
            }
            ClassicPreferences? prefs = null;
            PreferenceEditor? editor = null;
            ClassicUpdateWindow? dialog = null;
            Task<bool>? settings = null;
            var previous = app.Windows.Where(w => w.IsVisible).ToArray();
            updateSourceFixture = Read;
            try
            {
                if (route == "tray")
                {
                    var command = BuildClassicTrayMenu().Items.OfType<NativeMenuItem>().Single(i =>
                        i.Header == "检查更新…" && i.IsVisible && i.IsEnabled);
                    typeof(NativeMenuItem).GetMethods(BindingFlags.NonPublic|BindingFlags.Instance)
                        .Single(m => m.Name.EndsWith(".RaiseClicked",StringComparison.Ordinal)).Invoke(command,null);
                }
                else
                {
                    prefs = new ClassicPreferences();
                    editor = new PreferenceEditor(this,prefs);
                    editor.OpenUpdateDraft();
                    settings = ShowSettingsDialog(prefs,this);
                    await Wait(() => Find(prefs.Rows,"检查更新…") != null,"About update button");
                    Click(prefs.Rows,"检查更新…");
                }
                await Wait(() => app.Windows.OfType<ClassicUpdateWindow>().Any(w => w.IsVisible),
                    route + " update dialog " + lastUpdateFailure);
                dialog = app.Windows.OfType<ClassicUpdateWindow>().Single(w => w.IsVisible);
                bool Status(string text) => dialog.GetVisualDescendants().OfType<TextBlock>()
                    .Any(b => b.IsEffectivelyVisible && b.Text == text);
                await Wait(() => Status($"已是最新版（{version}）。"),route + " current version");
                Evidence.Check(updateCheck && reviewedUpdate && requests == 1 && !IsVisible &&
                    dialog.Title == "FlyPin 更新" && dialog.IsDialog && settingsCaptures.Last().Dialog == dialog &&
                    (prefs == null ? dialog.Owner is Window { Opacity: 0 } : dialog.Owner == prefs && prefs.IsVisible),
                    $"F12-09 {route} opens a single shared update modal with current version {version} and no update");
                Click(dialog,"重新检查");
                await Wait(() => Status("检查失败。模拟清单不可用"),route + " failed check");
                Evidence.Check(lastUpdateFailure == "检查失败。模拟清单不可用" && requests == 2,
                    $"F12-09 {route} failure visible in the same dialog and reported to the host");
                Click(dialog,"重新检查");
                await Wait(() => Find(dialog,"取消检查") != null && requests == 3,route + " pending check");
                Click(dialog,"取消检查");
                await Wait(() => cancelled && Status("已取消检查。可重试。"),route + " cancellation");
                Click(dialog,"重新检查");
                await Wait(() => Status($"当前版本 {version}    ·    可更新至 99.2.1"),route + " offered version");
                Evidence.Check(requests == 4 && dialog.GetVisualDescendants().OfType<TextBox>().Any(t =>
                    t.IsReadOnly && t.IsEffectivelyVisible && t.Text?.StartsWith(notes,StringComparison.Ordinal) == true) &&
                    Find(dialog,prefs == null ? "确认安装…" : "应用设置并继续…") != null,
                    $"F12-09 {route} cancellation returns to review with version 99.2.1, multiline notes and explicit confirmation");
                await Evidence.Snap(dialog,"update-entry-"+route);
                Click(dialog,"关闭");
                await Wait(() => !updateCheck && !dialog.IsVisible && (editor == null || editor.BackAtAbout),
                    route + " return from update modal");
                Evidence.Check(!IsVisible && !closed && !UpdateNotice.IsVisible && dialog.AcceptedVersion == null &&
                    dialog.ImportedVersion == null && dialog.SkippedVersion == null && requests == 4 &&
                    (prefs == null || !settings!.IsCompleted && Find(prefs.Rows,"检查更新…") != null),
                    $"F12-09 {route} close returns to caller without applying settings or starting an update");
            }
            finally
            {
                if (dialog?.IsVisible == true) dialog.Close(false);
                if (prefs?.IsVisible == true) prefs.Close(false);
                if (settings != null) await settings.WaitAsync(deadline.Token);
                updateSourceFixture = null;
            }
            Evidence.Check(!app.Windows.Any(w => w.IsVisible && !previous.Contains(w)) && settingsCaptures.Count == 0 &&
                !Directory.EnumerateFileSystemEntries(Portable.Data).Any(),
                $"F12-09 {route} no leftover modal, package or preference write");
        }
    }

    private sealed partial class PreferenceEditor
    {
        internal bool BackAtAbout => !busy && view.IsVisible && page == "关于";
        internal void OpenUpdateDraft()
        {
            unavailable["privacy"]=unavailable["login"]=unavailable["menu"]=unavailable["documents"]=null;
            OpenDraft(new PreferenceDraft { Quick=QuickOptions.Defaults with { Folder=Evidence.Root } },"关于");
        }
    }
}
#endif
