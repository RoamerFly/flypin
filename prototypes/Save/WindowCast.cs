using Microsoft.Win32.SafeHandles;
using SkiaSharp;
using Tmds.DBus.Protocol;

namespace FlyPin.Desktop;

// One non-persistent, user-selected window or recording monitor. The PipeWire connection comes
// exclusively from the portal, never from the user's default video server.
internal sealed class WindowCast : IAsyncDisposable
{
    private const string Bus = "org.freedesktop.portal.Desktop";
    private const string Root = "/org/freedesktop/portal/desktop";
    private const string Cast = "org.freedesktop.portal.ScreenCast";
    private const string Session = "org.freedesktop.portal.Session";
    private const string Request = "org.freedesktop.portal.Request";
    private readonly DBusConnection connection = new(DBusAddress.Session ?? throw new IOException("未找到桌面会话。"));
    private readonly CancellationTokenSource revoked = new();
    internal bool HideRecordingControls { get; private set; }
    internal CancellationToken Revoked => revoked.Token;
    private string? session;
    private IDisposable? watch;
    private SafeFileHandle? remote;
    private PipeWireVideo? video;
    private sealed record Reply(uint Status, Dictionary<string,VariantValue> Values);

    private static string Token() => "flypin_" + Guid.NewGuid().ToString("N");
    private string PathFor(string kind, string token) =>
        $"{Root}/{kind}/{connection.UniqueName![1..].Replace('.', '_')}/{token}";

    private MessageBuffer Method(string method, Dictionary<string,VariantValue> options)
    {
        using var writer = connection.GetMessageWriter();
        string signature = method switch { "CreateSession" => "a{sv}", "Start" => "osa{sv}", _ => "oa{sv}" };
        writer.WriteMethodCallHeader(Bus, Root, Cast, method, signature);
        if (method != "CreateSession") writer.WriteObjectPath(session!);
        if (method == "Start") writer.WriteString("");
        writer.WriteDictionary(options);
        return writer.CreateMessage();
    }

    private async Task Close(string path, string contract)
    {
        try
        {
            MessageBuffer close;
            using (var writer = connection.GetMessageWriter())
            {
                writer.WriteMethodCallHeader(Bus, path, contract, "Close");
                close = writer.CreateMessage();
            }
            await connection.CallMethodAsync(close).WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (Exception) { /* The private bus connection also owns all requests. */ }
    }

    private async Task<Dictionary<string,VariantValue>?> Ask(string method,
        Dictionary<string,VariantValue> options, CancellationToken cancel)
    {
        string token = Token(), path = PathFor("request",token);
        options["handle_token"] = VariantValue.String(token);
        var ready = new TaskCompletionSource<Reply>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = await connection.AddMatchAsync<Reply>(new MatchRule {
            Type = MessageType.Signal, Sender = Bus, Interface = Request, Member = "Response", Path = path
        }, static (message,_) => {
            var reader = message.GetBodyReader();
            return new Reply(reader.ReadUInt32(),reader.ReadDictionaryOfStringToVariantValue());
        }, n => {
            if (n.IsCompletion) ready.TrySetException(n.Exception ?? new IOException("桌面共享服务已关闭。"));
            else ready.TrySetResult(n.Value);
        }, false);
        cancel.ThrowIfCancellationRequested();
        try
        {
            var returned = await connection.CallMethodAsync(Method(method, options),
                static (m,_) => m.GetBodyReader().ReadObjectPathAsString()).WaitAsync(cancel);
            if (returned != path) throw new IOException("桌面共享请求标识异常。");
            var response = await ready.Task.WaitAsync(cancel);
            if (response.Status == 1) return null;
            if (response.Status != 0) throw new IOException("桌面未允许窗口共享，请检查共享权限。");
            return response.Values;
        }
        catch (OperationCanceledException)
        {
            await Close(path, Request);
            throw;
        }
    }

    internal static async Task<WindowCast?> Open(CancellationToken cancel, Action? onStart = null, bool allowMonitor = false)
    {
        var cast = new WindowCast();
        bool opened = false;
        try
        {
            opened = await cast.Start(cancel, onStart, allowMonitor);
            return opened ? cast : null;
        }
        // KDE may emit Session.Closed while acknowledging our Request.Close.
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested && cast.Revoked.IsCancellationRequested)
        {
            throw new IOException("窗口共享已结束。");
        }
        finally { if (!opened) await cast.DisposeAsync(); }
    }

    private async Task<bool> Start(CancellationToken cancel, Action? onStart, bool allowMonitor)
    {
        await Task.Run(PipeWireVideo.Check, cancel);
        await connection.ConnectAsync().AsTask().WaitAsync(cancel);
        string token = Token();
        var created = await Ask("CreateSession",new() { ["session_handle_token"] = VariantValue.String(token) },cancel);
        if (created == null) return false;
        if (created["session_handle"].GetString() != PathFor("session",token))
            throw new IOException("桌面共享会话标识异常。");
        session = PathFor("session", token);
        watch = await connection.AddMatchAsync<bool>(new MatchRule {
            Type = MessageType.Signal, Sender = Bus, Interface = Session, Member = "Closed", Path = session
        }, static (_,_) => true, _ => revoked.Cancel(), false);
        using var until = CancellationTokenSource.CreateLinkedTokenSource(cancel,Revoked);
        if (await Ask("SelectSources",new() {
            ["types"] = VariantValue.UInt32(allowMonitor ? 3u : 2u), ["multiple"] = VariantValue.Bool(false)
        },until.Token) == null) return false;
        onStart?.Invoke();
        var started = await Ask("Start",new(),until.Token);
        if (started == null) return false;
        var streams = started["streams"];
        if (streams.Count != 1) throw new IOException("一次只能共享一个画面。");
        var stream = streams.GetItem(0);
        uint id = stream.GetItem(0).GetUInt32();
        var properties = stream.GetItem(1).GetDictionary<string,VariantValue>();
        // Older portals may omit the type. Never assume controls are outside the
        // selected stream when a monitor was offered.
        uint? kind = properties.TryGetValue("source_type", out var type) ? type.GetUInt32() : null;
        if (kind != null && kind != 2 && !(allowMonitor && kind == 1))
            throw new IOException("共享来源不受支持，请重新选择。");
        HideRecordingControls = allowMonitor && kind != 2;
        ulong? serial = properties.TryGetValue("pipewire-serial",out var number) ? number.GetUInt64() : null;
        remote = await connection.CallMethodAsync(Method("OpenPipeWireRemote",new()),
            static (m,_) => m.GetBodyReader().ReadHandle<SafeFileHandle>()).WaitAsync(until.Token);
        if (remote == null || remote.IsInvalid) throw new IOException("未收到窗口视频连接。");
        video = await Task.Run(() => new PipeWireVideo(remote,id,serial),until.Token);
        return true;
    }

    internal async Task<SKBitmap?> Read(bool first, CancellationToken cancel)
    {
        using var until = CancellationTokenSource.CreateLinkedTokenSource(cancel,Revoked);
        SKBitmap? frame;
        try { frame = await Task.Run(() => video!.Read(first,until.Token),until.Token); }
        catch (OperationCanceledException) when (Revoked.IsCancellationRequested)
        {
            throw new IOException("窗口共享已结束，原图已保留。");
        }
        if (until.IsCancellationRequested)
        {
            frame?.Dispose();
            if (Revoked.IsCancellationRequested) throw new IOException("窗口共享已结束，原图已保留。");
            until.Token.ThrowIfCancellationRequested();
        }
        return frame;
    }

    public async ValueTask DisposeAsync()
    {
        watch?.Dispose();
        if (session != null) await Close(session,Session);
        connection.Dispose();
        if (video != null) await Task.Run(video.Dispose);
        remote?.Dispose();
    }
}
