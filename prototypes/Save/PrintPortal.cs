using System.Runtime.InteropServices;
using Avalonia.Controls;
using FlyPin.Core;
using Microsoft.Win32.SafeHandles;
using SkiaSharp;
using Tmds.DBus.Protocol;

namespace FlyPin.Desktop;

// Both X11 and Wayland use the same interactive system dialog. PreparePrint
// grants a one-job token. No lp fallback, named temp documents or saved queues.
internal static class PrintPortal
{
    private const string Bus = "org.freedesktop.portal.Desktop";
    private const string Root = "/org/freedesktop/portal/desktop";
    private const string Portal = "org.freedesktop.portal.Print";
    private const string Request = "org.freedesktop.portal.Request";
    private const string Unavailable = "无法打开系统打印窗口。请检查桌面打印服务，或在打印预览中保存 PDF。";
    private sealed record Reply(uint Status, Dictionary<string, VariantValue> Fields);
    internal sealed record Prepared(uint Token, PrintSheet Sheet);

    [DllImport("libc", SetLastError = true)]
    private static extern int memfd_create(string name, uint flags);

    internal static Dictionary<string, VariantValue> PageSetup(PrintPaper paper, bool landscape)
    {
        var (name, w, h) = paper switch
        {
            PrintPaper.Letter => ("na_letter", 215.9, 279.4),
            PrintPaper.A3 => ("iso_a3", 297.0, 420.0),
            _ => ("iso_a4", 210.0, 297.0)
        };
        return new()
        {
            ["Name"] = VariantValue.String(name),
            ["DisplayName"] = VariantValue.String(paper.ToString()),
            ["Width"] = VariantValue.Double(w),
            ["Height"] = VariantValue.Double(h),
            ["Orientation"] = VariantValue.String(landscape ? "landscape" : "portrait"),
            ["MarginLeft"] = VariantValue.Double(12.7),
            ["MarginTop"] = VariantValue.Double(12.7),
            ["MarginRight"] = VariantValue.Double(12.7),
            ["MarginBottom"] = VariantValue.Double(12.7)
        };
    }

    internal static PrintSheet SelectedPaper(Dictionary<string, VariantValue> page)
    {
        double Points(string key) => page.TryGetValue(key, out var value)
            ? value.GetDouble() * PrintSheet.PointsPerMillimeter : 0;
        double w = Points("Width"), h = Points("Height");
        if (w <= 0 || h <= 0 || !double.IsFinite(w) || !double.IsFinite(h))
            throw new IOException("系统未返回有效的纸张大小，请重新选择打印机。");
        string direction = page.TryGetValue("Orientation", out var field) ? field.GetString() : "portrait";
        bool landscape = direction is "landscape" or "reverse-landscape" or "reverse_landscape";
        if (landscape != (w > h)) (w, h) = (h, w);
        return new PrintSheet(w, h, Points("MarginLeft"), Points("MarginTop"), Points("MarginRight"), Points("MarginBottom"));
    }

    private static MessageBuffer Message(DBusConnection bus, string parent, string handle,
        Dictionary<string, VariantValue>? setup, SafeFileHandle? file, uint token)
    {
        using var writer = bus.GetMessageWriter();
        writer.WriteMethodCallHeader(Bus, Root, Portal, file == null ? "PreparePrint" : "Print",
            file == null ? "ssa{sv}a{sv}a{sv}" : "ssha{sv}");
        writer.WriteString(parent);
        writer.WriteString("FlyPin 截图");
        var options = new Dictionary<string, VariantValue>
        {
            ["handle_token"] = VariantValue.String(handle),
            ["modal"] = VariantValue.Bool(true),
            ["supported_output_file_formats"] = VariantValue.Array(new[] { "pdf" })
        };
        if (file == null)
        {
            writer.WriteDictionary(new Dictionary<string, VariantValue>
            {
                ["orientation"] = setup!["Orientation"],
                ["paper-format"] = setup["Name"],
                ["output-file-format"] = VariantValue.String("pdf")
            });
            writer.WriteDictionary(setup);
        }
        else
        {
            writer.WriteHandle(file);
            options["token"] = VariantValue.UInt32(token);
        }
        writer.WriteDictionary(options);
        return writer.CreateMessage();
    }

    private static async Task<Dictionary<string, VariantValue>?> Ask(DBusConnection bus, string parent,
        CancellationToken stop, Dictionary<string, VariantValue>? setup = null, SafeFileHandle? file = null,
        uint token = 0)
    {
        string handle = "flypin_" + Guid.NewGuid().ToString("N");
        string path = $"{Root}/request/{bus.UniqueName![1..].Replace('.', '_')}/{handle}";
        var ready = new TaskCompletionSource<Reply>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watch = await bus.AddMatchAsync<Reply>(new MatchRule {
            Type = MessageType.Signal, Sender = Bus, Interface = Request, Member = "Response", Path = path
        }, static (message, _) => {
            var reader = message.GetBodyReader();
            return new Reply(reader.ReadUInt32(), reader.ReadDictionaryOfStringToVariantValue());
        }, result => {
            if (result.IsCompletion) ready.TrySetException(result.Exception ?? new IOException(Unavailable));
            else ready.TrySetResult(result.Value);
        }, false);
        stop.ThrowIfCancellationRequested();
        try
        {
            var returned = await bus.CallMethodAsync(Message(bus, parent, handle, setup, file, token),
                static (m, _) => m.GetBodyReader().ReadObjectPathAsString()).WaitAsync(stop);
            if (returned != path) throw new IOException("系统打印请求标识异常。");
            var response = await ready.Task.WaitAsync(stop);
            if (response.Status == 1) return null;
            if (response.Status != 0) throw new IOException(file == null ? Unavailable : "未能完成打印，请检查打印机。");
            return response.Fields;
        }
        catch (OperationCanceledException)
        {
            try
            {
                MessageBuffer close;
                using (var writer = bus.GetMessageWriter())
                {
                    writer.WriteMethodCallHeader(Bus, path, Request, "Close");
                    close = writer.CreateMessage();
                }
                await bus.CallMethodAsync(close).WaitAsync(TimeSpan.FromSeconds(2));
            }
            catch (Exception) { /* Closing the private connection also releases requests. */ }
            throw;
        }
    }

    internal static async Task<bool> Confirm(SKBitmap image, PrintLayout? layout, Func<Task<Prepared?>> prepare,
        Func<uint, byte[], Task<bool>> submit, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        var selected = await prepare();
        if (selected == null) return false;
        if (selected.Token == 0) throw new IOException("系统未确认打印设置。");
        var bytes = await Task.Run(() => layout == null
            ? PrintOutput.SinglePdf(image, selected.Sheet, stop)
            : PrintOutput.Pdf(image, layout, stop), stop);
        stop.ThrowIfCancellationRequested();
        return await submit(selected.Token, bytes);
    }

    internal static async Task<bool> Send(Window owner, SKBitmap image, PrintLayout? layout, CancellationToken stop)
    {
        using var bus = new DBusConnection(DBusAddress.Session ?? throw new IOException(Unavailable));
        try
        {
            await bus.ConnectAsync().AsTask().WaitAsync(stop);
            await using var parent = owner.IsVisible ? await PortalParent.Acquire(owner, stop) : new PortalParent("", null);
            async Task<Prepared?> Prepare()
            {
                var setup = PageSetup(layout?.Paper ?? PrintPaper.A4, PrintOutput.Landscape(image, layout));
                var answer = await Ask(bus, parent.Handle, stop, setup);
                if (answer == null) return null;
                if (!answer.TryGetValue("token", out var token) || !answer.TryGetValue("page-setup", out var paper))
                    throw new IOException("系统未确认打印设置。");
                return new Prepared(token.GetUInt32(), SelectedPaper(paper.GetDictionary<string, VariantValue>()));
            }
            async Task<bool> Submit(uint token, byte[] bytes)
            {
                using var fd = new SafeFileHandle(memfd_create("FlyPin", 1), ownsHandle: true);
                if (fd.IsInvalid) throw new IOException("无法准备打印文件，请在打印预览中保存 PDF。");
                // Positional writes leave offset zero for the receiver.
                await RandomAccess.WriteAsync(fd, bytes, 0, stop);
                return await Ask(bus, parent.Handle, stop, file: fd, token: token) != null;
            }
            return await Confirm(image, layout, Prepare, Submit, stop);
        }
        catch (Exception ex) when (ex is DBusConnectFailedException or DBusErrorReplyException or EntryPointNotFoundException)
        {
            throw new IOException(Unavailable, ex);
        }
    }
}
