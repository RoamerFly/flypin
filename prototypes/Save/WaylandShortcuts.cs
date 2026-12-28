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
    private string portalNotice = "由桌面环境分配按键。若系统不支持，可使用下方命令自行设置。";
    private event Action? PortalKeysChanged;
    private bool requestKeysAtStartup;
    private int portalGeneration;

    private void SetupWaylandShortcuts()
    {
        requestKeysAtStartup = ReadSwitch(PortalStartup, "启动时申请系统快捷键");
        Closed += async (_, _) => await ReleasePortalKeys();
        if (requestKeysAtStartup)
            Dispatcher.UIThread.Post(async () => { if (!closed) await RequestPortalKeys(this); });
    }

    private async Task RequestPortalKeys(Window owner)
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
            var commands = WaylandShortcutIds.Select((id, i) => (id, label: ShortcutProfile.Labels[i]))
                .ToDictionary(p => p.id, p => p.label, StringComparer.Ordinal);
            var session = await ShortcutPortal.Bind(owner, commands,
                id => Dispatcher.UIThread.Post(() => {
                    if (!Current() || portalKeys == null || grantedKeys?.ContainsKey(id) != true) return;
                    int action = Array.IndexOf(WaylandShortcutIds, id);
                    if (action < 0) return;
                    if (PauseSharedScreen is { } pause) pause();
                    else InvokeShortcut(action);
                }),
                keys => Dispatcher.UIThread.Post(() => {
                    if (!Current() || portalKeys == null) return;
                    grantedKeys = keys;
                    PortalKeysChanged?.Invoke();
                }),
                () => Dispatcher.UIThread.Post(async () => {
                    if (Current()) await ReleasePortalKeys("桌面已结束快捷键会话。可重新申请或使用命令。");
                }), cancel.Token);

            if (!Current() || cancel.IsCancellationRequested || session.Bound.Count == 0)
            {
                await session.DisposeAsync();
                if (Current()) portalNotice = "未启用任何系统快捷键。可重新申请或使用命令。";
                return;
            }
            portalKeys = session;
            grantedKeys = session.Bound;
        }
        catch (OperationCanceledException)
        {
            if (Current()) portalNotice = "已取消或超时。可重新申请或使用下方命令。";
        }
        catch (Exception error)
        {
            if (Current()) portalNotice = "未能启用系统快捷键。可改用下方命令。" + error.Message;
        }
        finally
        {
            owner.Closed -= Cancel;
            if (bindingKeys == cancel) bindingKeys = null;
            if (Current())
            {
                PortalKeysChanged?.Invoke();
                if (owner == this && portalKeys == null) Report(portalNotice);
            }
        }
    }

    private async Task ReleasePortalKeys(string notice = "本次会话的系统快捷键已停用。")
    {
        ++portalGeneration;
        bindingKeys?.Cancel();
        var session = portalKeys;
        portalKeys = null;
        grantedKeys = null;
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
            toggle.Content = bindingKeys != null ? "取消申请" : portalKeys == null ? "向系统申请" : "停用本次会话";
            status.Text = grantedKeys == null ? portalNotice : grantedKeys.Count == 0
                ? "系统已移除所有按键。停用本次会话后可重新申请。"
                : string.Join("\n", WaylandShortcutIds.Select((id, i) =>
                    ShortcutProfile.Labels[i] + "　" + (!grantedKeys.TryGetValue(id, out var key) ? "未启用" :
                    string.IsNullOrWhiteSpace(key) ? "已授权，按键见系统设置" : key)));
        }
        toggle.Click += async (_, _) => {
            if (bindingKeys != null) bindingKeys.Cancel();
            else if (portalKeys == null) await RequestPortalKeys(dialog);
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
