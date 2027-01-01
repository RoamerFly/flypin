using System.Runtime.InteropServices;
using Avalonia.Controls;
using Tmds.DBus.Protocol;

namespace FlyPin.Desktop;

// A private connection owns exactly one user-authorized GlobalShortcuts session.
internal sealed class ShortcutPortal : IAsyncDisposable
{
    private const string Bus = "org.freedesktop.portal.Desktop";
    private const string Root = "/org/freedesktop/portal/desktop";
    private const string Shortcuts = "org.freedesktop.portal.GlobalShortcuts";
    private const string Session = "org.freedesktop.portal.Session";
    private const string Request = "org.freedesktop.portal.Request";
    private const ObserverFlags Watch = ObserverFlags.EmitOnConnectionFailed |
        ObserverFlags.EmitOnReaderFailed | ObserverFlags.EmitOnOwnerChanged;
    private sealed record Reply(uint Status, Dictionary<string, VariantValue> Values);
    private readonly DBusConnection connection;
    private readonly Dictionary<string, string> commands;
    private readonly IReadOnlyDictionary<string, string> preferred;
    private readonly List<IDisposable> watches = [];
    private readonly CancellationTokenSource closed = new();
    private readonly object gate = new();
    private readonly Action ended;
    private string service = Bus;
    private string? session;
    private bool active, disposed;
    private IReadOnlyDictionary<string, string> bound = new Dictionary<string, string>().AsReadOnly();
    internal IReadOnlyDictionary<string, string> Bound { get { lock (gate) return bound; } }

    // The XDG shortcuts specification uses XKB key names, even on a native
    // Wayland desktop. This lookup has no connection to a display or seat.
    [DllImport("libxkbcommon.so.0",EntryPoint="xkb_keysym_get_name")]
    private static extern int KeyName(uint key,[Out] byte[] name,nuint capacity);

    internal static string? PreferredTrigger(ShortcutBinding binding)
    {
        if (!OperatingSystem.IsLinux()) return null;
        try
        {
            uint symbol = binding.Codes.X;
            if (symbol == 0) return null;
            var buffer = new byte[96];
            int size = KeyName(symbol,buffer,(nuint)buffer.Length);
            if (size <= 0 || size >= buffer.Length) return null;
            string key = System.Text.Encoding.ASCII.GetString(buffer,0,size);
            if (key.StartsWith("0x",StringComparison.Ordinal) || key == "NoSymbol") return null;
            return ((binding.Mods & 2) != 0 ? "CTRL+" : "") +
                ((binding.Mods & 1) != 0 ? "ALT+" : "") +
                ((binding.Mods & 4) != 0 ? "SHIFT+" : "") +
                ((binding.Mods & 8) != 0 ? "LOGO+" : "") + key;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or InvalidDataException)
        {
            return null; // The user can still assign this action in the system dialog.
        }
    }

    private ShortcutPortal(IReadOnlyDictionary<string, string> commands,
        IReadOnlyDictionary<string, string> preferred, Action ended)
    {
        this.commands = new(commands, StringComparer.Ordinal);
        this.preferred = preferred;
        this.ended = ended;
        connection = new DBusConnection(DBusAddress.Session ?? throw new IOException("未找到桌面会话。"));
    }

    internal static async Task<ShortcutPortal> Bind(Window owner, IReadOnlyDictionary<string, string> commands,
        Action<string> activated, Action<IReadOnlyDictionary<string, string>> changed,
        Action ended, CancellationToken cancel, IReadOnlyDictionary<string, string> preferred)
    {
        cancel.ThrowIfCancellationRequested();
        if (commands.Count == 0) throw new IOException("请先选择需要绑定的快捷键。");
        var portal = new ShortcutPortal(commands, preferred, ended);
        try
        {
            await portal.Start(owner, activated, changed, cancel);
            return portal;
        }
        catch (Exception ex)
        {
            await portal.DisposeAsync();
            if (ex is OperationCanceledException) throw;
            if (ex is DBusErrorReplyException { ErrorName: "org.freedesktop.DBus.Error.ServiceUnknown"
                or "org.freedesktop.DBus.Error.UnknownMethod" or "org.freedesktop.DBus.Error.UnknownInterface" })
                throw new IOException("当前桌面不支持系统快捷键门户。请在桌面系统设置中添加快捷键。", ex);
            if (ex is IOException) throw;
            throw new IOException("无法连接系统快捷键服务，请检查桌面门户是否可用。", ex);
        }
    }

    private static string Token() => "flypin_" + Guid.NewGuid().ToString("N");
    private string PathFor(string kind, string token) =>
        $"{Root}/{kind}/{connection.UniqueName![1..].Replace('.', '_')}/{token}";

    private MatchRule Signal(string contract, string member, string path) => new() {
        Type = MessageType.Signal, Sender = service, Interface = contract, Member = member, Path = path
    };

    private MessageBuffer RegisterDesktop()
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(Bus,Root,"org.freedesktop.host.portal.Registry","Register","sa{sv}");
        writer.WriteString("flypin"); // Linux package: applications/flypin.desktop
        writer.WriteDictionary(new Dictionary<string, VariantValue>());
        return writer.CreateMessage();
    }

    private async Task Start(Window owner, Action<string> activated,
        Action<IReadOnlyDictionary<string, string>> changed, CancellationToken cancel)
    {
        await connection.ConnectAsync().AsTask().WaitAsync(cancel);
        // A direct host launch may lack a systemd app scope. GNOME needs a
        // desktop ID to present the request. This is not a shortcut grant.
        try { await connection.CallMethodAsync(RegisterDesktop()).WaitAsync(cancel); }
        catch (DBusErrorReplyException) { } // Older portals and sandboxed peers identify clients themselves.
        string token = Token();
        var created = await Ask(token, null, cancel);
        if (!created.TryGetValue("session_handle", out var handle) || handle.GetString() != PathFor("session", token))
            throw new IOException("系统快捷键会话标识异常。");
        session = PathFor("session", token);

        // Pin the portal owner after CreateSession has activated the bus service.
        // A replacement service cannot continue an earlier session.
        var watcher = await connection.WatchNameOwnerAsync(Bus);
        watches.Add(watcher);
        service = watcher.GetCurrentOwner() ?? throw new IOException("系统快捷键服务已关闭。");
        using var until = CancellationTokenSource.CreateLinkedTokenSource(cancel, closed.Token);
        watches.Add(await connection.AddMatchAsync<bool>(Signal(Session, "Closed", session),
            static (_, _) => true, _ => End(), false, Watch));
        watches.Add(await connection.AddMatchAsync<string?>(Signal(Shortcuts, "Activated", Root),
            (message, _) => {
                var reader = message.GetBodyReader();
                return reader.ReadObjectPathAsString() == session ? reader.ReadString() : null;
            }, n => {
                if (n.IsCompletion) { End(); return; }
                if (n.Value is not string id) return;
                lock (gate) { if (disposed || closed.IsCancellationRequested || !bound.ContainsKey(id)) return; }
                Notify(() => activated(id));
            }, false, Watch));
        watches.Add(await connection.AddMatchAsync<Dictionary<string, string>?>(Signal(Shortcuts, "ShortcutsChanged", Root),
            ReadChanged, n => {
                if (n.IsCompletion) { End(); return; }
                if (n.Value is not { } shortcuts) return;
                var snapshot = shortcuts.AsReadOnly();
                lock (gate)
                {
                    if (disposed || closed.IsCancellationRequested || !active) return;
                    bound = snapshot;
                }
                Notify(() => changed(snapshot));
            }, false, Watch));
        try
        {
            await using var parent = await PortalParent.Acquire(owner, until.Token);
            await Ask(null, parent.Handle, until.Token);
            until.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException ex) when (ex.CancellationToken == until.Token &&
            !cancel.IsCancellationRequested && closed.IsCancellationRequested)
        {
            throw new IOException("系统快捷键会话已结束，请重新授权。", ex);
        }
    }

    private MessageBuffer Method(string token, string? sessionToken, string? parent)
    {
        using var writer = connection.GetMessageWriter();
        var options = new Dictionary<string, VariantValue> { ["handle_token"] = VariantValue.String(token) };
        if (sessionToken != null)
        {
            writer.WriteMethodCallHeader(service, Root, Shortcuts, "CreateSession", "a{sv}");
            options["session_handle_token"] = VariantValue.String(sessionToken);
        }
        else
        {
            writer.WriteMethodCallHeader(service, Root, Shortcuts, "BindShortcuts", "oa(sa{sv})sa{sv}");
            writer.WriteObjectPath(session!);
            var start = writer.WriteArrayStart(DBusType.Struct);
            foreach (var (id, description) in commands)
            {
                writer.WriteStructureStart();
                writer.WriteString(id);
                var properties = new Dictionary<string, VariantValue> {
                    ["description"] = VariantValue.String(description)
                };
                if (preferred.TryGetValue(id,out string? trigger))
                    properties["preferred_trigger"] = VariantValue.String(trigger);
                writer.WriteDictionary(properties);
            }
            writer.WriteArrayEnd(start);
            writer.WriteString(parent!);
        }
        writer.WriteDictionary(options);
        return writer.CreateMessage();
    }

    private async Task<Dictionary<string, VariantValue>> Ask(string? sessionToken, string? parent, CancellationToken cancel)
    {
        string token = Token(), path = PathFor("request", token);
        var pending = new TaskCompletionSource<Reply>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var response = await connection.AddMatchAsync<Reply>(Signal(Request, "Response", path),
            static (message, _) => {
                var reader = message.GetBodyReader();
                return new Reply(reader.ReadUInt32(), reader.ReadDictionaryOfStringToVariantValue());
            }, n => {
                if (n.IsCompletion) { pending.TrySetException(new IOException("系统快捷键服务已断开。")); return; }
                if (pending.Task.IsCompleted) return;
                try
                {
                    // Publish the first snapshot on the bus thread before the next activation can arrive.
                    if (n.Value.Status == 0 && sessionToken == null) Accept(n.Value.Values);
                    pending.TrySetResult(n.Value);
                }
                catch (Exception ex) { pending.TrySetException(new IOException("系统返回的快捷键列表无效。", ex)); }
            }, false, ObserverFlags.EmitOnConnectionFailed | ObserverFlags.EmitOnReaderFailed);
        cancel.ThrowIfCancellationRequested();
        Reply reply;
        try
        {
            var returned = await connection.CallMethodAsync(Method(token, sessionToken, parent),
                static (message, _) => message.GetBodyReader().ReadObjectPathAsString()).WaitAsync(cancel);
            if (returned != path) throw new IOException("系统快捷键请求标识异常。");
            reply = await pending.Task.WaitAsync(cancel);
        }
        catch (OperationCanceledException)
        {
            await Close(path, Request);
            throw;
        }
        if (reply.Status == 1) throw new OperationCanceledException("已取消系统快捷键授权。");
        if (reply.Status != 0) throw new IOException(sessionToken != null
            ? "无法创建系统快捷键会话。" : "系统未能绑定快捷键，请检查权限和按键冲突。");
        return reply.Values;
    }

    private void Accept(Dictionary<string, VariantValue> values)
    {
        var array = values["shortcuts"];
        if (array.Type != VariantValueType.Array) throw new InvalidDataException();
        var shortcuts = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < array.Count; i++)
        {
            var item = array.GetItem(i);
            AddShortcut(shortcuts, item.GetItem(0).GetString(), item.GetItem(1).GetDictionary<string, VariantValue>());
        }
        lock (gate)
        {
            if (disposed || closed.IsCancellationRequested) return;
            bound = shortcuts.AsReadOnly();
            active = true;
        }
    }

    private Dictionary<string, string>? ReadChanged(Message message, object? _)
    {
        var reader = message.GetBodyReader();
        if (reader.ReadObjectPathAsString() != session) return null;
        var shortcuts = new Dictionary<string, string>(StringComparer.Ordinal);
        var end = reader.ReadArrayStart(DBusType.Struct);
        while (reader.HasNext(end))
        {
            reader.AlignStruct();
            AddShortcut(shortcuts, reader.ReadString(), reader.ReadDictionaryOfStringToVariantValue());
        }
        return shortcuts;
    }

    private void AddShortcut(Dictionary<string, string> shortcuts, string id, Dictionary<string, VariantValue> info)
    {
        if (commands.ContainsKey(id))
            shortcuts[id] = info.TryGetValue("trigger_description", out var trigger) ? trigger.GetString() : "";
    }

    private static void Notify(Action callback)
    {
        try { callback(); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.Message); }
    }

    private void End()
    {
        lock (gate)
        {
            if (disposed || closed.IsCancellationRequested) return;
            closed.Cancel();
            if (!active) return;
            active = false;
        }
        Notify(ended);
    }

    private async Task Close(string path, string contract)
    {
        try
        {
            MessageBuffer message;
            using (var writer = connection.GetMessageWriter())
            {
                writer.WriteMethodCallHeader(service, path, contract, "Close");
                message = writer.CreateMessage();
            }
            await connection.CallMethodAsync(message).WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (Exception) { /* Disconnecting the private bus also releases pending requests. */ }
    }

    public async ValueTask DisposeAsync()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
        }
        if (session != null && !closed.IsCancellationRequested) await Close(session, Session);
        for (int i = watches.Count - 1; i >= 0; i--) watches[i].Dispose();
        connection.Dispose();
        closed.Dispose();
    }
}
