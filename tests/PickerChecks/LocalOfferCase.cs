#if CLASSIC_NATIVE
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Evidence = FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckLocalOfferCase(IClassicDesktopStyleApplicationLifetime app)
    {
        bool windows = OperatingSystem.IsWindows();
        if (windows) _ = ProfileTestDesktop.Require();
        if (app.MainWindow != this || !workbench || IsVisible || tray != null ||
            canReactivate || registered.Count != 0 || PortableLaunch.Managed || updateCheck || updateSourceFixture != null ||
            Portable.Data != Path.Combine(Evidence.Root, "env", "data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Requires a detached ordinary workbench and fresh profile.");
        string[] all = windows ? ["portable", "installed"] : ["portable"];
        var routes = Environment.GetEnvironmentVariable("FLYPIN_LOCAL_OFFER")?.Split(',') ?? all;
        if (routes.Except(all).Any() || routes.Distinct().Count() != routes.Length)
            throw new ArgumentException("Unknown or repeated local offer route.");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(22));
        Task Wait(Func<bool> ready, string step) => InkUndoCase.Until(ready, step, deadline.Token);
        static Button? Find(Window window, string text) => window.GetVisualDescendants().OfType<Button>()
            .SingleOrDefault(x => x.IsEffectivelyEnabled && x.IsEffectivelyVisible && Equals(x.Content, text));
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Task Tick(TimeSpan _) => Task.Delay(5, deadline.Token);
        var current = typeof(SaveWindow).Assembly.GetName().Version!.ToString(3);
        using var signer = RSA.Create(2048);
        ordinaryTestKey = signer.ExportParameters(false);
        ClassicUpdateWindow? dialog = null;
        try
        {
            foreach (var route in routes)
            {
                bool setup = route == "installed";
                string version = setup ? "99.2.3" : "99.2.2";
                string rid = System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier;
                string format = setup ? "nsis" : OperatingSystem.IsLinux() ? "tar.gz" : "zip";
                string asset = windows ? $"FlyPin-Desktop-{version}-Windows-x64-" + (setup ? "installer.exe" : "portable.zip")
                    : $"FlyPin-{version}-{rid}.{format}";
                string root = ordinaryTestRoot = Directory.CreateDirectory(Path.Combine(Evidence.Root, "本地更新 " + route)).FullName;
                if (setup) File.WriteAllText(Path.Combine(root, ".flypin-desktop-install"), "test");
                string incoming = Directory.CreateDirectory(Path.Combine(windows ? root : Portable.Data, "incoming")).FullName;
                string file = Path.Combine(incoming, asset);
                var bytes = new byte[4096];
                string hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
                var payload = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    schema = 2, product = "FlyPin", channel = "stable", version, minimumVersion = "0.0.0",
                    notes = "隔离本地候选 " + route, packages = new[] { new {
                        rid, format, asset, length = bytes.Length,
                        sha256 = hash, expandedBytes = bytes.Length, treeSha256 = hash
                    } }
                });
                var signature = signer.SignData(payload, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                string catalog = Path.Combine(incoming, "catalog.json");
                File.WriteAllBytes(catalog, JsonSerializer.SerializeToUtf8Bytes(new { payload, signature }));
                reviewedUpdate = false;
                if (!setup)
                {
                    foreach (bool enabled in new[] { false, true })
                    {
                        var preferences = new ClassicPreferences();
                        var editor = new PreferenceEditor(this, preferences);
                        editor.OpenLocalOfferDraft();
                        var settings = ShowSettingsDialog(preferences, this);
                        try
                        {
                            await Wait(() => preferences.IsVisible, "system preferences");
                            var toggle = preferences.Rows.GetVisualDescendants().OfType<ToggleButton>()
                                .Single(t => AutomationProperties.GetName(t) == "启动时检查更新");
                            if (!toggle.IsEffectivelyEnabled || toggle.IsChecked == enabled)
                                throw new IOException("Unavailable ordinary startup update switch.");
                            toggle.IsChecked = enabled;
                            Click(toggle);
                            Click(preferences.ApplyButton);
                            await Wait(() => settings.IsCompleted, "apply startup switch");
                            Evidence.Check(await settings && PortableLaunch.ReadStartupCheck(Portable.Data) == enabled,
                                "F12-08 " + rid + " ordinary System switch applies " + enabled);
                        }
                        finally { if (preferences.IsVisible) preferences.Close(false); }
                    }
                    bytes[0] = 1;
                    File.WriteAllBytes(file, bytes);
                    await ScheduleOrdinaryOffer(Tick);
                    Evidence.Check(!updateCheck && !reviewedUpdate && !UpdateNotice.IsVisible,
                        "F12-08 ordinary automatic check suppresses signed catalog with same-size corrupt package");
                    bytes[0] = 0;
                }
                File.WriteAllBytes(file, bytes);
                await ScheduleOrdinaryOffer(Tick);
                await Wait(() => app.Windows.OfType<ClassicUpdateWindow>().Any(w => w.IsVisible), "ordinary offer " + route);
                dialog = app.Windows.OfType<ClassicUpdateWindow>().Single(w => w.IsVisible);
                await Wait(() => Find(dialog, "跳过此版本") != null, "ordinary local version " + route);
                Evidence.Check(updateCheck && reviewedUpdate && UpdateNotice.IsVisible && offeredVersion == version &&
                    dialog.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible &&
                        t.Text == $"当前版本 {current}    ·    本地候选 {version}（完整包已校验）") &&
                    dialog.GetVisualDescendants().OfType<TextBox>().Any(t => t.IsReadOnly && t.IsEffectivelyVisible &&
                        t.Text is string notes && notes.Contains(asset) && notes.Contains("未检查线上版本")) &&
                    Find(dialog, "确认安装…") == null && Find(dialog, "下载更新") == null && Find(dialog, "重新检查") != null,
                    "F12-08 " + route + " verified local notice matches installed format without staging or network");
                await Evidence.Snap(dialog, "local-offer-" + route);
                Click(Find(dialog, "跳过此版本")!);
                await Wait(() => !updateCheck && !dialog.IsVisible, "skip local offer");
                Evidence.Check(dialog.AcceptedVersion == null && dialog.ImportedVersion == null &&
                    dialog.SkippedVersion == version && !UpdateNotice.IsVisible &&
                    PortableLaunch.ReadSkipped(Portable.Data, "") == version,
                    "F12-08 " + route + " ordinary skip stored without importing or restarting");
                if (setup || !windows)
                {
                    // A manual recheck reads the package again, never trusting the prior preview.
                    File.Delete(file);
                    CheckClassicUpdate();
                    await Wait(() => app.Windows.OfType<ClassicUpdateWindow>().Any(w => w.IsVisible), "manual ordinary check");
                    dialog = app.Windows.OfType<ClassicUpdateWindow>().Single(w => w.IsVisible);
                    await Wait(() => dialog.GetVisualDescendants().OfType<TextBlock>().Any(t =>
                        t.Text?.Contains("未找到 " + asset) == true), "manual missing package");
                    File.WriteAllBytes(file, bytes);
                    Click(Find(dialog, "重新检查")!);
                    await Wait(() => Find(dialog, "跳过此版本") != null, "manual local retry");
                    Click(Find(dialog, "关闭")!);
                    await Wait(() => !updateCheck, "close ordinary manual review");
                    Evidence.Check(dialog.AcceptedVersion == null && dialog.ImportedVersion == null &&
                        File.ReadAllBytes(file).SequenceEqual(bytes) && Directory.GetFiles(incoming).Length == 2,
                        "F12-08 manual retry checks repaired package without mutating inbox");
                }
            }
        }
        finally
        {
            if (dialog?.IsVisible == true) dialog.Close(false);
            ordinaryTestRoot = null;
            ordinaryTestKey = null;
        }
    }

    private sealed partial class PreferenceEditor
    {
        internal void OpenLocalOfferDraft()
        {
            unavailable["privacy"] = unavailable["menu"] = unavailable["documents"] = unavailable["login"] = "isolated";
            OpenDraft(new PreferenceDraft { Updates = StartupEnabled(), Look = DesktopTheme.Appearance,
                Theme = DesktopTheme.Index, Quick = QuickOptions.Defaults with { Folder = Evidence.Root } }, "系统");
        }
    }
}
#endif
