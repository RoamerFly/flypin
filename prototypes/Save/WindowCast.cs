using FlyPin.Core;
using Microsoft.Win32.SafeHandles;
using SkiaSharp;
using Tmds.DBus.Protocol;

namespace FlyPin.Desktop;

internal interface IRecordingCast : ILiveWindow
{
    CastMonitor? Monitor { get; }
    bool HideRecordingControls { get; }
}

// One non-persistent, user-selected window or recording monitor. The PipeWire connection comes
// exclusively from the portal, never from the user's default video server.
internal sealed partial class WindowCast : IRecordingCast
{
    private const string Bus = "org.freedesktop.portal.Desktop";
    private const string Root = "/org/freedesktop/portal/desktop";
    private const string Cast = "org.freedesktop.portal.ScreenCast";
    private const string Session = "org.freedesktop.portal.Session";
    private const string Request = "org.freedesktop.portal.Request";
    private readonly DBusConnection connection = new(DBusAddress.Session ?? throw new IOException("未找到桌面会话。"));
    private readonly CancellationTokenSource revoked = new();
    private readonly CancellationTokenSource closing = new();
    private readonly SemaphoreSlim reader = new(1,1);
    private readonly Lazy<Task> releaseStream;
    private readonly Lazy<Task> dispose;
    private CancellationTokenRegistration releaseOnEnd;
    public CastMonitor? Monitor { get; private set; }
    public bool HideRecordingControls { get; private set; }
    public CancellationToken Revoked => revoked.Token;
    private string? session;
    private IDisposable? watch;
    private SafeFileHandle? remote;
    private PipeWireVideo? video;
    private bool windowCrop;
    private PortalMonitor? monitorReader;
    internal bool HasScrollCursor => monitorReader?.ReadsCursor == true;
    internal PortalCursor? ScrollCursor => monitorReader?.Cursor;
    internal bool CursorOnly => monitorReader?.CursorOnly == true;
    private uint node;
    private ulong? streamSerial;
    private sealed record Reply(uint Status, Dictionary<string,VariantValue> Values);

    private WindowCast()
    {
        // Session.Closed can arrive on the bus thread while an editor keeps
        // the document open. Never block that thread on a native reader.
        releaseStream = new(() => Task.Run(ReleaseStream));
        dispose = new(DisposeCore);
    }

    private static string Token() => "flypin_" + Guid.NewGuid().ToString("N");
    private string PathFor(string kind, string token) =>
        $"{Root}/{kind}/{connection.UniqueName![1..].Replace('.', '_')}/{token}";

    private MessageBuffer Method(string method, Dictionary<string,VariantValue> options)
    {
        using var writer = connection.GetMessageWriter();
        string signature = method switch { "CreateSession" => "a{sv}", "Start" => "osa{sv}", _ => "oa{sv}" };
        string contract = requestWheel && method is ("CreateSession" or "SelectDevices" or "Start") ? RemoteDesktop : Cast;
        writer.WriteMethodCallHeader(Bus, Root, contract, method, signature);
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
            if (response.Status != 0)
                throw new IOException(method switch
                {
                    "CreateSession" => "无法创建共享会话。请检查桌面共享服务是否运行。",
                    "SelectSources" => "无法选择共享来源。请检查桌面是否支持所选的共享类型。",
                    "SelectDevices" => "系统未提供滚动权限。可在设置中关闭指针授权，手动滚动。",
                    _ => "无法启动共享。请检查共享权限、桌面共享服务和 PipeWire，再重新选择画面。"
                });
            return response.Values;
        }
        catch (OperationCanceledException)
        {
            await Close(path, Request);
            throw;
        }
    }

    internal static async Task<WindowCast?> Open(CancellationToken cancel, Action? onStart = null, bool allowMonitor = false,
        bool requestWheel = false, bool scroll = false, bool windowCrop = false)
    {
        if (requestWheel && allowMonitor) throw new IOException("自动滚动需要共享单个窗口。");
        var cast = new WindowCast { requestWheel = requestWheel, windowCrop = windowCrop };
        bool opened = false;
        try
        {
            opened = await cast.Start(cancel, onStart, allowMonitor, scroll);
            // Install only after Start has finished assigning the native
            // handles. Register also runs if Closed raced the last await.
            if (opened) cast.releaseOnEnd = cast.Revoked.Register(() => { _ = cast.releaseStream.Value; });
            return opened ? cast : null;
        }
        // KDE may emit Session.Closed while acknowledging our Request.Close.
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested && cast.Revoked.IsCancellationRequested)
        {
            throw new IOException("窗口共享已结束。");
        }
        finally { if (!opened) await cast.DisposeAsync(); }
    }

    internal static bool WantsStillPointer(bool allowToggle)
    {
        try { return (allowToggle || RegionToolbarSettings.Read(Portable.Data).IncludeCursor) && PortalMonitor.SupportsStill; }
        catch (Exception) { return false; } // A damaged setting must not prompt for screen sharing.
    }

    // A hidden pointer is different from an image-only grant. Refresh may
    // receive a pointer again even when the initial frame did not.
    internal sealed record StillGrant(PortalCursor? Cursor);

    // A single-display still uses one short-lived grant. Falling back to
    // Screenshot is allowed only before any permission request is made.
    internal static async Task<SKBitmap?> CaptureStill(CancellationToken cancel, Action<StillGrant> sample)
    {
        await using var cast = new WindowCast();
        await cast.connection.ConnectAsync().AsTask().WaitAsync(cancel);
        if (!await cast.CanReadCursor(still:true,cancel))
            return await ScreenshotPortal.Capture(cancel);
        try
        {
            if (!await cast.Start(cancel, null, allowMonitor:true, scroll:false, still:true)) return null;
            var frame = await cast.Read(true,cancel);
            sample(new StillGrant(cast.monitorReader?.Cursor));
            return frame;
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested && cast.Revoked.IsCancellationRequested)
        {
            // Some portals close the session before replying to Start.
            return null;
        }
    }

    private async Task<bool> CanReadCursor(bool still, CancellationToken cancel)
    {
        async Task<uint> ReadFlags(string name)
        {
            MessageBuffer query;
            using (var writer = connection.GetMessageWriter())
            {
                writer.WriteMethodCallHeader(Bus, Root, "org.freedesktop.DBus.Properties", "Get", "ss");
                writer.WriteString(Cast);
                writer.WriteString(name);
                query = writer.CreateMessage();
            }
            return await connection.CallMethodAsync(query, static (m,_) =>
                m.GetBodyReader().ReadVariantValue().GetUInt32()).WaitAsync(TimeSpan.FromMilliseconds(800),cancel);
        }
        try
        {
            if (!still && (!LongCaptureSettings.Read(Portable.Data).LongIncludeCursor || !PortalMonitor.SupportsCursor)) return false;
            return (await ReadFlags("AvailableCursorModes") & 4u) != 0 &&
                (!still || (await ReadFlags("AvailableSourceTypes") & 1u) != 0);
        }
        catch (Exception) when (!cancel.IsCancellationRequested)
        {
            // Older portals may have no cursor property. Leave the video clean.
            return false;
        }
    }

    private async Task<bool> Start(CancellationToken cancel, Action? onStart, bool allowMonitor, bool scroll, bool still = false)
    {
        if (!allowMonitor && !scroll) await Task.Run(PipeWireVideo.Check, cancel);
        if (!still) await connection.ConnectAsync().AsTask().WaitAsync(cancel);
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
        if (requestWheel && await Ask("SelectDevices", new() {
            ["types"] = VariantValue.UInt32(2u) // Pointer only. No persistent grant.
        }, until.Token) == null) return false;
        bool monitorScroll = scroll && allowMonitor;
        bool cursor = still || (scroll && await CanReadCursor(still:false,until.Token));
        if (scroll && !allowMonitor && !cursor) await Task.Run(PipeWireVideo.Check, until.Token);
        var options = new Dictionary<string,VariantValue> {
            ["types"] = VariantValue.UInt32(still || monitorScroll ? 1u : allowMonitor ? 3u : 2u), ["multiple"] = VariantValue.Bool(false)
        };
        if (cursor) options["cursor_mode"] = VariantValue.UInt32(4); // Metadata, never embedded in video.
        if (await Ask("SelectSources",options,until.Token) == null) return false;
        onStart?.Invoke();
        var started = await Ask("Start",new(),until.Token);
        if (started == null) return false;
        var streams = started["streams"];
        if (streams.Count != 1) throw new IOException("一次只能共享一个画面。");
        var stream = streams.GetItem(0);
        node = stream.GetItem(0).GetUInt32();
        var properties = stream.GetItem(1).GetDictionary<string,VariantValue>();
        // Older portals may omit the type. Never assume controls are outside the
        // selected stream when a monitor was offered.
        uint? kind = properties.TryGetValue("source_type", out var type) ? type.GetUInt32() : null;
        if (still ? kind != 1 : kind != null && kind != 2 && !(allowMonitor && kind == 1))
            throw new IOException("共享来源不受支持，请重新选择。");
        if (requestWheel && kind == 2 && started.TryGetValue("devices", out var devices) &&
            (devices.GetUInt32() & 2u) != 0)
            wheelSize = ReadWheelSize(properties);
        HideRecordingControls = allowMonitor && kind != 2;
        Monitor = CastMonitor.Read(kind,properties);
        if (monitorScroll && Monitor == null)
            throw new IOException("共享来源缺少显示器位置或尺寸，无法显示长图遮罩。请关闭遮罩后重新选择。");
        streamSerial = properties.TryGetValue("pipewire-serial",out var number) ? number.GetUInt64() : null;
        bool liveWindow=windowCrop && kind==2 && PortalMonitor.SupportsWindow;
        if ((kind == 1 && PortalMonitor.Available) || (cursor && kind == 2) || liveWindow)
        {
            await OpenRemote(until.Token);
            try
            {
                monitorReader = await Task.Run(() => new PortalMonitor(remote!,node,streamSerial,cursor,still,liveWindow),until.Token);
                return true;
            }
            catch (IOException) { remote?.Dispose(); }
        }
        await ConnectGStreamer(until.Token);
        return true;
    }

    private async Task OpenRemote(CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var request = connection.CallMethodAsync(Method("OpenPipeWireRemote",new()),
            static (m,_) => m.GetBodyReader().ReadHandle<SafeFileHandle>());
        try { remote = await request.WaitAsync(cancel); }
        catch (OperationCanceledException)
        {
            // WaitAsync cancels only our wait. A late response still owns a descriptor.
            _ = request.ContinueWith(static t => t.Result?.Dispose(), CancellationToken.None,
                TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
            throw;
        }
        if (remote == null || remote.IsInvalid) throw new IOException("未收到窗口视频连接。");
    }

    private async Task ConnectGStreamer(CancellationToken cancel)
    {
        await Task.Run(PipeWireVideo.Check, cancel);
        await OpenRemote(cancel);
        video = await Task.Run(() => new PipeWireVideo(remote!,node,streamSerial),cancel);
    }

    internal bool CanPollMonitor => monitorReader?.CanPoll == true;
    public Task<SKBitmap?> Read(bool first, CancellationToken cancel) => ReadFrame(first,cancel,false);
    internal Task<SKBitmap?> PollMonitor(CancellationToken cancel) => ReadFrame(false,cancel,true);

    private async Task<SKBitmap?> ReadFrame(bool first,CancellationToken cancel,bool poll)
    {
        using var until = CancellationTokenSource.CreateLinkedTokenSource(cancel,Revoked,closing.Token);
        try
        {
            await reader.WaitAsync(until.Token).ConfigureAwait(false);
            try
            {
                until.Token.ThrowIfCancellationRequested();
                var frame = poll && monitorReader is { CanPoll:true } monitor
                    ? monitor.Read(false,until.Token,poll:true)
                    : await ReadCore(first,until.Token).ConfigureAwait(false);
                if (!until.IsCancellationRequested) return frame;
                frame?.Dispose();
                throw new OperationCanceledException(until.Token);
            }
            finally { reader.Release(); }
        }
        catch (OperationCanceledException) when (Revoked.IsCancellationRequested)
        {
            throw new IOException("窗口共享已结束，原图已保留。");
        }
    }

    private async Task<SKBitmap?> ReadCore(bool first,CancellationToken cancel)
    {
        if (monitorReader is { } native)
        {
            try { return await Task.Run(() => native.Read(first,cancel),cancel).ConfigureAwait(false); }
            catch (IOException) when (first && !cancel.IsCancellationRequested)
            {
                // A new remote is required after the native protocol used the old socket.
                monitorReader = null;
                native.Dispose();
                remote?.Dispose();
                await ConnectGStreamer(cancel).ConfigureAwait(false);
            }
        }
        return await Task.Run(() => video!.Read(first,cancel,windowCrop),cancel).ConfigureAwait(false);
    }

    private async Task ReleaseStream()
    {
        // The gate also covers the monitor-to-GStreamer fallback. Release
        // the native owner before the portal socket, exactly once.
        await reader.WaitAsync().ConfigureAwait(false);
        try
        {
            monitorReader?.Dispose();
            video?.Dispose();
        }
        finally
        {
            monitorReader = null;
            video = null;
            remote?.Dispose();
            remote = null;
            reader.Release();
        }
    }

    public ValueTask DisposeAsync() => new(dispose.Value);

    private async Task DisposeCore()
    {
        watch?.Dispose();
        releaseOnEnd.Dispose();
        closing.Cancel();
        var release = releaseStream.Value;
        try { if (session != null) await Close(session,Session); }
        finally
        {
            connection.Dispose();
            await release;
            closing.Dispose();
        }
    }
}
