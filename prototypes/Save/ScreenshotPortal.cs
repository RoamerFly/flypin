using SkiaSharp;
using Tmds.DBus.Protocol;
using System.Runtime.CompilerServices;
using Avalonia.Controls;

namespace FlyPin.Desktop;

internal static class ScreenshotPortal
{
    private const string Bus = "org.freedesktop.portal.Desktop";
    private const string Root = "/org/freedesktop/portal/desktop";
    private const string Request = "org.freedesktop.portal.Request";
    private record Reply(uint Status, string? Image);
    private static readonly ConditionalWeakTable<SKBitmap,object> grants = new();

    internal static bool Granted(SKBitmap frame) => grants.TryGetValue(frame,out _);

    // The interactive portal gives us only an image, never the screen-space
    // rectangle. Offer a selection in image coordinates only when it clearly
    // fits inside every output, including its scaled logical extent. A complete
    // output at another resolution keeps the normal drag-first workflow.
    internal static bool CanStage(SKBitmap frame, Screens screens)
    {
        if (!grants.TryGetValue(frame,out _) || frame.Width < 2 || frame.Height < 2) return false;
        var outputs = screens.All;
        if (outputs.Count == 0) return false;
        foreach (var output in outputs)
        {
            var area = output.Bounds;
            var scale = Math.Max(1,output.Scaling);
            if (!double.IsFinite(scale) || frame.Width >= area.Width / scale - 1 ||
                frame.Height >= area.Height / scale - 1) return false;
            // Avoid misclassifying a resampled full display as a crop.
            if (Math.Abs((long)frame.Width * area.Height - (long)frame.Height * area.Width)
                <= 2L * (area.Width + area.Height)) return false;
        }
        return true;
    }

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
        catch (DBusErrorReplyException ex) when (ex.ErrorName is
            "org.freedesktop.portal.Error.NotAllowed" or "org.freedesktop.DBus.Error.AccessDenied")
        {
            throw new IOException("系统拒绝了截图请求，请检查桌面截图权限。",ex);
        }
        catch (OperationCanceledException)
        {
            try { await connection.CallMethodAsync(Close(connection, path)).WaitAsync(TimeSpan.FromSeconds(2)); }
            catch (Exception) { /* Disposing the private connection also releases outstanding requests. */ }
            throw;
        }
        if (reply.Status == 1) return null;
        // A compositor can finish writing the screenshot after closing
        // its selector. A failed request grants no file and does not
        // establish that screen access was denied.
        if (reply.Status == 2)
            throw new IOException("系统未将截图交给 FlyPin。请重试或缩小选区，也可以手动打开系统已保存的截图。");
        if (reply.Status != 0 || !Uri.TryCreate(reply.Image, UriKind.Absolute, out var image)
            || !image.IsFile || !string.IsNullOrEmpty(image.Host))
            throw new IOException("桌面未返回可用的截图，请检查系统授权。");
        var bitmap = DesktopCapture.ReadImage(image.LocalPath);
        grants.Add(bitmap,new object());
        return bitmap;
    }
}
