using SkiaSharp;
using Tmds.DBus.Protocol;

namespace FlyPin.Desktop;

internal static class ScreenshotPortal
{
    private const string Bus = "org.freedesktop.portal.Desktop";
    private const string Root = "/org/freedesktop/portal/desktop";
    private const string Request = "org.freedesktop.portal.Request";
    private record Reply(uint Status, string? Image);

    private static MessageBuffer Begin(DBusConnection connection, string token)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(Bus, Root, "org.freedesktop.portal.Screenshot", "Screenshot", "sa{sv}");
        writer.WriteString("");
        writer.WriteDictionary(new Dictionary<string, VariantValue> {
            ["interactive"] = VariantValue.Bool(true),
            ["handle_token"] = VariantValue.String(token)
        });
        return writer.CreateMessage();
    }

    private static MessageBuffer Close(DBusConnection connection, string path)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(Bus, path, Request, "Close");
        return writer.CreateMessage();
    }

    private static Reply ReadResponse(Message message, object? state)
    {
        var reader = message.GetBodyReader();
        uint code = reader.ReadUInt32();
        var result = reader.ReadDictionaryOfStringToVariantValue();
        return new Reply(code, result.TryGetValue("uri", out var value) ? value.GetString() : null);
    }

    internal static async Task<SKBitmap?> Capture(CancellationToken cancel)
    {
        string address = DBusAddress.Session ?? throw new IOException("未找到桌面会话。");
        using var connection = new DBusConnection(address);
        await connection.ConnectAsync().AsTask().WaitAsync(cancel);
        string token = "flypin_" + Guid.NewGuid().ToString("N");
        string sender = connection.UniqueName![1..].Replace('.', '_');
        string path = $"{Root}/request/{sender}/{token}";
        var pending = new TaskCompletionSource<Reply>(TaskCreationOptions.RunContinuationsAsynchronously);
        // Subscribe before the call. A denied request can finish before the method returns.
        using var watch = await connection.AddMatchAsync<Reply>(new MatchRule {
            Type = MessageType.Signal, Sender = Bus, Interface = Request, Member = "Response", Path = path
        }, ReadResponse, notification => {
            if (notification.IsCompletion)
                pending.TrySetException(notification.Exception ?? new IOException("桌面截图服务已关闭。"));
            else pending.TrySetResult(notification.Value);
        }, false);
        cancel.ThrowIfCancellationRequested();
        Reply reply;
        try
        {
            // The portal can already have opened its UI before returning the request path.
            var returned = await connection.CallMethodAsync(Begin(connection, token),
                static (message, _) => message.GetBodyReader().ReadObjectPathAsString()).WaitAsync(cancel);
            if (returned != path) throw new IOException("桌面截图服务返回了意外的请求标识。");
            reply = await pending.Task.WaitAsync(cancel);
        }
        catch (OperationCanceledException)
        {
            try { await connection.CallMethodAsync(Close(connection, path)).WaitAsync(TimeSpan.FromSeconds(2)); }
            catch (Exception) { /* Disposing the private connection also releases outstanding requests. */ }
            throw;
        }
        if (reply.Status == 1) return null;
        if (reply.Status != 0 || !Uri.TryCreate(reply.Image, UriKind.Absolute, out var image)
            || !image.IsFile || !string.IsNullOrEmpty(image.Host))
            throw new IOException("桌面未返回可用的截图，请检查系统授权。");
        return DesktopCapture.ReadImage(image.LocalPath);
    }
}
