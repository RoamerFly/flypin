using Avalonia.Platform.Storage;
using Tmds.DBus.Protocol;
using DBus = Tmds.DBus.Protocol;

namespace FlyPin.Desktop;

internal static class FolderPortal
{
    private const string Bus = "org.freedesktop.portal.Desktop";
    private const string Root = "/org/freedesktop/portal/desktop";
    private const string Request = "org.freedesktop.portal.Request";
    private record Reply(uint Status, string[] Locations, VariantValue? CurrentFilter);

    // FileChooser.SaveFile uses a(sa(us)). A glob is a kind-0 rule.
    internal static VariantValue SaveFilters(IReadOnlyList<FilePickerFileType> types)
    {
        var filters = new DBus.Array<DBus.Struct<string,DBus.Array<DBus.Struct<uint,string>>>>();
        foreach (var type in types)
        {
            var globs = new DBus.Array<DBus.Struct<uint,string>>();
            foreach (var pattern in type.Patterns ?? []) globs.Add(DBus.Struct.Create(0u,pattern));
            if (type.Patterns is { Count: > 0 }) filters.Add(DBus.Struct.Create(type.Name,globs));
        }
        return filters.AsVariantValue();
    }

    // Only use a glob if this request actually offered it. Some hosts omit
    // current_filter entirely, in which case the returned filename decides.
    internal static string? SelectedPattern(VariantValue? filters, VariantValue? current)
    {
        if (filters is not { Type:VariantValueType.Array } choices ||
            current is not { Type:VariantValueType.Struct, Count:2 } filter ||
            filter.GetItem(0).Type != VariantValueType.String ||
            filter.GetItem(1) is not { Type:VariantValueType.Array, Count:>0 } rules ||
            rules.GetItem(0) is not { Type:VariantValueType.Struct, Count:2 } first ||
            first.GetItem(0).Type != VariantValueType.UInt32 || first.GetItem(0).GetUInt32() != 0 ||
            first.GetItem(1).Type != VariantValueType.String) return null;
        string pattern = first.GetItem(1).GetString();
        for (int i=0;i<choices.Count;i++)
        {
            var offered = choices.GetItem(i).GetItem(1);
            for (int j=0;j<offered.Count;j++)
                if (offered.GetItem(j).GetItem(1).GetString()==pattern) return pattern;
        }
        return null;
    }

    private static MessageBuffer Open(DBusConnection connection, string token, string title, string parent,
        string? initialFolder, string? fileName, VariantValue? fileFilters)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(Bus, Root, "org.freedesktop.portal.FileChooser", fileName == null ? "OpenFile" : "SaveFile", "ssa{sv}");
        writer.WriteString(parent);
        writer.WriteString(title);
        writer.WriteDictionary(Options(token,initialFolder,fileName,fileFilters));
        return writer.CreateMessage();
    }

    internal static Dictionary<string, VariantValue> Options(string token, string? initialFolder,
        string? fileName, VariantValue? fileFilters)
    {
        var options = new Dictionary<string, VariantValue> {
            ["handle_token"] = VariantValue.String(token)
        };
        if (fileName == null)
        {
            options["directory"] = VariantValue.Bool(true);
            options["multiple"] = VariantValue.Bool(false);
        }
        else
        {
            options["current_name"] = VariantValue.String(fileName);
            if (fileFilters is { Count: > 0 } filters)
            {
                options["filters"] = filters;
                options["current_filter"] = filters.GetItem(0);
            }
        }
        if (initialFolder != null)
            options["current_folder"] = VariantValue.Array(System.Text.Encoding.UTF8.GetBytes(initialFolder + "\0"));
        return options;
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
        uint status = reader.ReadUInt32();
        var fields = reader.ReadDictionaryOfStringToVariantValue();
        return new Reply(status, fields.TryGetValue("uris", out var locations) ? locations.GetArray<string>() : [],
            fields.TryGetValue("current_filter",out var current) ? current : (VariantValue?)null);
    }

    // A cancelled system dialog must never launch another chooser.
    internal static async Task<(bool Available, string? Folder)> Choose(Avalonia.Controls.Window owner, string title,
        string? initialFolder, CancellationToken cancel, string? fileName = null, VariantValue? fileFilters = null,
        Action<string>? selectedPattern = null)
    {
        if (DBusAddress.Session is not { } address) return (false, null);
        using var connection = new DBusConnection(address);
        try { await connection.ConnectAsync().AsTask().WaitAsync(cancel); }
        catch (DBusConnectFailedException) { return (false, null); }
        await using var parent = await PortalParent.Acquire(owner, cancel);
        string token = "flypin_" + Guid.NewGuid().ToString("N");
        string sender = connection.UniqueName![1..].Replace('.', '_');
        string path = $"{Root}/request/{sender}/{token}";
        var pending = new TaskCompletionSource<Reply>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watch = await connection.AddMatchAsync<Reply>(new MatchRule {
            Type = MessageType.Signal, Sender = Bus, Interface = Request, Member = "Response", Path = path
        }, ReadResponse, notification => {
            if (notification.IsCompletion)
                pending.TrySetException(notification.Exception ?? new IOException("系统文件选择器已关闭。"));
            else pending.TrySetResult(notification.Value);
        }, false);
        cancel.ThrowIfCancellationRequested();
        Reply reply;
        try
        {
            var returned = await connection.CallMethodAsync(Open(connection, token, title, parent.Handle, initialFolder, fileName, fileFilters),
                static (message, _) => message.GetBodyReader().ReadObjectPathAsString()).WaitAsync(cancel);
            if (returned != path) throw new IOException("系统文件选择器返回了意外的请求标识。");
            reply = await pending.Task.WaitAsync(cancel);
        }
        catch (DBusErrorReplyException ex) when (ex.ErrorName is "org.freedesktop.DBus.Error.ServiceUnknown"
            or "org.freedesktop.DBus.Error.UnknownMethod" or "org.freedesktop.DBus.Error.UnknownInterface")
        {
            return (false, null);
        }
        catch (OperationCanceledException)
        {
            try { await connection.CallMethodAsync(Close(connection, path)).WaitAsync(TimeSpan.FromSeconds(2)); }
            catch (Exception) { /* Disposing the private connection releases the request. */ }
            throw;
        }
        if (reply.Status == 1) return (true, null);
        if (reply.Status != 0) throw new IOException("选择未完成，原位置未变。");
        if (reply.Locations.Length != 1 ||
            !Uri.TryCreate(reply.Locations[0], UriKind.Absolute, out var uri) ||
            !uri.IsFile || uri.Host.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            !Path.IsPathFullyQualified(uri.LocalPath) || uri.LocalPath.Contains('\0') ||
            (fileName == null ? !Directory.Exists(uri.LocalPath) : Path.EndsInDirectorySeparator(uri.LocalPath)))
            throw new IOException("系统没有返回可用的本地路径，请重新选择。");
        if (selectedPattern != null && SelectedPattern(fileFilters,reply.CurrentFilter) is { } pattern)
            selectedPattern(pattern);
        return (true, fileName == null ? Path.TrimEndingDirectorySeparator(uri.LocalPath) : uri.LocalPath);
    }
}
