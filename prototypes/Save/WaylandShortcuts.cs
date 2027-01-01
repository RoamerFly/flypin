using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // Keep stable action IDs. The compositor chooses the keys and may grant
    // only a subset. No binding or portal grant is copied to another desktop.
    private static readonly string[] WaylandShortcutIds =
        ["capture", "pin-clipboard", "capture-custom", "restore-pin", "close-pins", "capture-copy"];
    private const string PortalStartup = "wayland-shortcuts-on-start";
    private ShortcutPortal? portalKeys;
    private CancellationTokenSource? bindingKeys;
    private IReadOnlyDictionary<string, string>? grantedKeys;
    // GNOME can report a binding even when another desktop command owns
    // the chord. Only an Activated signal confirms delivery for this grant.
    private readonly HashSet<string> receivedPortalKeys = new(StringComparer.Ordinal);
    private string? PortalGrantHint
    {
        get
        {
            if (portalPaused || portalKeys == null || grantedKeys == null || !PinInput.IsGnomeWayland(this))
                return null;
            int pending = grantedKeys.Keys.Count(id => !receivedPortalKeys.Contains(id));
            return pending == 0 ? null : $"系统已授权，{pending} 个按键待验证。若无响应，请检查冲突后重新注册。";
        }
    }
    private string portalNotice = "由桌面环境分配按键。若系统不支持，可使用下方命令自行设置。";
    private event Action? PortalKeysChanged;
    private bool requestKeysAtStartup;
    private bool waylandShortcutsReady, changingPortalKeys;
    private bool PortalKeysActive => (portalPaused || portalKeys != null) && grantedKeys is { Count: > 0 };
    private bool PortalKeysBusy => changingPortalKeys || bindingKeys != null;
    private int portalGeneration;

    private void SetupWaylandShortcuts()
    {
        waylandShortcutsReady = true;
        ReadShortcutProfile();
        requestKeysAtStartup = ReadSwitch(PortalStartup, "启动时申请系统快捷键");
        Closed += async (_, _) => { gnomePause?.Dispose(); await ReleasePortalKeys(); };
        _ = WatchPortalFullscreen();
        if (requestKeysAtStartup)
            Dispatcher.UIThread.Post(async () => { if (!closed) await RequestPortalKeys(this); });
    }

    // The same session belongs to both the tray and the settings panel.
    // An explicit retry binds a new session, with the latest saved hints.
    // Toggling this session must not opt the user into startup prompts.
    private async Task ChangeTrayPortalKeys(bool retry, Window? owner = null)
    {
        if (!waylandShortcutsReady || closed) return;
        if (bindingKeys != null)
        {
            if (!retry) bindingKeys.Cancel();
            return;
        }
        if (changingPortalKeys) return;
        await SetPortalKeys(owner ?? this,retry || !PortalKeysActive);
        if (!closed) TrayMessage(!portalPaused && grantedKeys is { Count: > 0 } accepted
            ? PortalGrantHint ?? $"系统已授权 {accepted.Count} 个全局快捷键。" : portalNotice);
    }

    private async Task SetPortalKeys(Window owner,bool enable)
    {
        if (!waylandShortcutsReady || closed || PortalKeysBusy) return;
        changingPortalKeys = true;
        try
        {
            PortalKeysChanged?.Invoke();
            if (portalKeys != null || portalPaused) await ReleasePortalKeys();
            if (closed) return;
            if (enable) await RequestPortalKeys(owner);
        }
        finally
        {
            changingPortalKeys = false;
            if (!closed) PortalKeysChanged?.Invoke();
            ReconcilePortalPause();
        }
    }

    private async Task RequestPortalKeys(Window owner,IReadOnlyDictionary<string,string>? resume=null)
    {
        if (closed || portalKeys != null || bindingKeys != null) return;
        int generation = ++portalGeneration;
        using var cancel = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        bindingKeys = cancel;
        void Cancel(object? sender, EventArgs e) => cancel.Cancel();
        owner.Closed += Cancel;
        portalNotice = "请在系统对话框中选择要启用的快捷键。";
        PortalKeysChanged?.Invoke();
        bool Current() => !closed && generation == portalGeneration;
        try
        {
            // Blank fields in the 1.0.1 preferences explicitly unbind an
            // action. Never ask the portal to allocate it a replacement.
            var commands = bindings.Values.Order().Where(i=>resume==null || resume.ContainsKey(WaylandShortcutIds[i]))
                .ToDictionary(i => WaylandShortcutIds[i],
                i => ShortcutProfile.Labels[i], StringComparer.Ordinal);
            if (commands.Count == 0)
            {
                portalNotice = "尚未设置快捷键。请先在“快捷键与动作”中填写并保存。";
                return;
            }
            var preferred = new Dictionary<string,string>(StringComparer.Ordinal);
            foreach (var (binding,index) in bindings)
                if (ShortcutPortal.PreferredTrigger(binding) is { } trigger)
                    preferred[WaylandShortcutIds[index]] = trigger;
            var session = await ShortcutPortal.Bind(owner, commands,
                id => Dispatcher.UIThread.Post(() => {
                    if (!Current() || portalKeys == null || grantedKeys?.ContainsKey(id) != true || EditingShortcut) return;
                    int action = Array.IndexOf(WaylandShortcutIds, id);
                    if (action < 0) return;
                    if (PinInput.IsGnomeWayland(this) && receivedPortalKeys.Add(id)) PortalKeysChanged?.Invoke();
                    if (PauseSharedScreen is { } pause) pause();
                    else InvokeShortcut(action);
                }),
                keys => Dispatcher.UIThread.Post(() => {
                    if (!Current() || portalKeys == null) return;
                    receivedPortalKeys.RemoveWhere(id => !keys.TryGetValue(id,out var next) ||
                        grantedKeys == null || !grantedKeys.TryGetValue(id,out var previous) || next != previous);
                    grantedKeys = keys;
                    PortalKeysChanged?.Invoke();
                }),
                () => Dispatcher.UIThread.Post(async () => {
                    if (Current()) await ReleasePortalKeys("桌面已结束快捷键会话。可重新申请或使用命令。");
                }), cancel.Token, preferred);

            if (!Current() || cancel.IsCancellationRequested || session.Bound.Count == 0)
            {
                await session.DisposeAsync();
                if (Current()) portalNotice = "未启用任何系统快捷键。可重新申请或使用命令。";
                return;
            }
            if (resume!=null && (resume.Count!=session.Bound.Count ||
                resume.Any(pair=>!session.Bound.TryGetValue(pair.Key,out var trigger) || pair.Value!=trigger)))
            {
                await session.DisposeAsync();
                portalNotice = "全屏结束后系统分配的按键已变化，请重新注册快捷键。";
                return;
            }
            portalKeys = session;
            grantedKeys = session.Bound;
        }
        catch (OperationCanceledException)
        {
            if (Current()) portalNotice = "已取消或超时。可在「系统快捷键」中重新申请或使用命令。";
        }
        catch (Exception error)
        {
            if (Current()) portalNotice = "未能启用系统快捷键。可改用「系统快捷键」中的命令。" + error.Message;
        }
        finally
        {
            owner.Closed -= Cancel;
            if (bindingKeys == cancel) bindingKeys = null;
            if (Current())
            {
                if (resume!=null)
                {
                    portalPaused=false;
                    if (portalKeys==null) grantedKeys=null;
                }
                PortalKeysChanged?.Invoke();
                ReconcilePortalPause();
                if (owner == this && portalKeys == null) Report(portalNotice);
            }
        }
    }

    private async Task ReleasePortalKeys(string notice = "本次会话的系统快捷键已停用。",bool pause=false)
    {
        ++portalGeneration;
        bindingKeys?.Cancel();
        var session = portalKeys;
        portalKeys = null;
        receivedPortalKeys.Clear();
        portalPaused = pause;
        if (!pause) grantedKeys = null;
        portalNotice = notice;
        if (!closed) PortalKeysChanged?.Invoke();
        if (session == null) return;
        try { await session.DisposeAsync(); }
        catch (Exception error) { if (!closed) Report("结束系统快捷键会话失败。" + error.Message); }
    }

    private Control PortalKeysPanel(Window dialog)
    {
        var label = new TextBlock { Text = "Wayland 系统快捷键", FontWeight = FontWeight.SemiBold };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var start = new CheckBox { Content = "启动 FlyPin 时自动申请系统快捷键", IsChecked = requestKeysAtStartup };
        start.Click += (_, _) => {
            requestKeysAtStartup = start.IsChecked == true;
            WriteSwitch(PortalStartup, requestKeysAtStartup, "启动时申请系统快捷键");
        };
        var toggle = new Button { MinWidth = 108 };
        void Refresh()
        {
            toggle.IsEnabled = !changingPortalKeys || bindingKeys != null;
            toggle.Content = bindingKeys != null ? "取消申请" : portalKeys == null && !portalPaused ? "向系统申请" : "停用本次会话";
            status.Text = portalPaused || grantedKeys == null ? portalNotice : grantedKeys.Count == 0
                ? "系统已移除所有按键。停用本次会话后可重新申请。"
                : string.Join("\n", WaylandShortcutIds.Select((id, i) =>
                    ShortcutProfile.Labels[i] + "　" + (!grantedKeys.TryGetValue(id, out var key) ? "未启用" :
                    string.IsNullOrWhiteSpace(key) ? "已授权，按键见系统设置" : key)));
            if (PortalGrantHint is { } hint) status.Text += "\n" + hint;
        }
        toggle.Click += async (_, _) => {
            if (bindingKeys != null) bindingKeys.Cancel();
            else if (portalKeys == null && !portalPaused) await RequestPortalKeys(dialog);
            else await ReleasePortalKeys();
        };
        PortalKeysChanged += Refresh;
        dialog.Closed += (_, _) => PortalKeysChanged -= Refresh;
        Refresh();
        var title = new Grid { ColumnDefinitions = new("*,Auto"), Children = { label, toggle } };
        Grid.SetColumn(toggle, 1);
        return new StackPanel { Spacing = 6, Children = { title, status, start, new Separator() } };
    }
}
