#if CLASSIC_NATIVE
using System.Collections.Concurrent;
using Avalonia.Controls.ApplicationLifetimes;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckWindowsAlias(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        if (!OperatingSystem.IsWindows() || app.MainWindow != this || IsVisible || !workbench ||
            canReactivate || tray != null || registered.Count != 0 || pins.Count != 0 || source != null ||
            Portable.Data != Path.Combine(Root, "env", "data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Detached Windows workbench required");

        var root = Directory.CreateDirectory(Path.Combine(Root, "Alias 私有应用")).FullName;
        string main = Directory.CreateDirectory(Path.Combine(root, "FlyPin 混合 Case")).FullName;
        string sibling = Directory.CreateDirectory(Path.Combine(root, "FlyPin 混合 Case Dev")).FullName;
        string lower = Path.Combine(root, "flypin 混合 case");
        string upper = Path.Combine(root, "FLYPIN 混合 CASE");
        if (!Directory.Exists(lower) || !Directory.Exists(upper))
            throw new IOException("A case-insensitive Windows fixture directory is required");
        string sample = Path.Combine(Root, "转交 Path.png");
        using var pixels = new SKBitmap(15, 12, SKColorType.Bgra8888, SKAlphaType.Premul);
        pixels.Erase(SKColors.Teal);
        File.WriteAllBytes(sample, EditorInkRenderer.Png(pixels));

        // The first process normally sees AppContext.BaseDirectory with a
        // trailing separator. No process-global legacy name is used here.
        using var owner = new DesktopActivation(main + Path.DirectorySeparatorChar);
        using var other = new DesktopActivation(sibling);
        if (!owner.IsOwner || !other.IsOwner) throw new IOException("Fresh private owners required");
        var commands = new ConcurrentQueue<string>();
        var otherCommands = new ConcurrentQueue<string>();
        owner.Listen(a => commands.Enqueue(a.ToString()), (paths, pin) =>
            commands.Enqueue((pin ? "pin:" : "open:") + string.Join("|", paths)));
        other.Listen(a => otherCommands.Enqueue(a.ToString()));

        // A mutex is reentrant on its owner thread. Construct, send and
        // dispose a prospective second owner on a separate worker thread.
        async Task Alias(string path, DesktopAction command)
        {
            int result = await Task.Run(() =>
            {
                using var client = new DesktopActivation(path);
                if (client.IsOwner) throw new IOException("Unexpected second owner for " + path);
                return client.Forward(command).GetAwaiter().GetResult();
            });
            Check(result == 0 && commands.TryDequeue(out string? received) && received == command.ToString() &&
                commands.IsEmpty && otherCommands.IsEmpty,
                $"F10-02 one {command} through same installation alias {path[root.Length..]}");
        }
        await Alias(main, DesktopAction.Open);
        await Alias(lower + Path.DirectorySeparatorChar, DesktopAction.Custom);
        await Alias(upper.Replace('\\', '/') + "//", DesktopAction.Open);

        // Host/DesktopLaunch.cs links this same ConnectExisting implementation.
        using var host = DesktopActivation.ConnectExisting(lower)
            ?? throw new IOException("Managed host cannot connect using an alias");
        Check(!host.IsOwner && await host.ForwardDocuments([sample], true) == 0 &&
            commands.TryDequeue(out string? request) && request == "pin:" + sample &&
            commands.IsEmpty && otherCommands.IsEmpty, "F10-02 host lookup forwards the original image path once");
        using var peer = DesktopActivation.ConnectExisting(sibling + Path.DirectorySeparatorChar)
            ?? throw new IOException("Missing independent development copy");
        using var profile = DesktopActivation.ConnectExisting("profile:" + main);
        Check(profile == null && !peer.IsOwner && await peer.Forward(DesktopAction.Custom) == 0 &&
            otherCommands.TryDequeue(out string? second) && second == nameof(DesktopAction.Custom) &&
            commands.IsEmpty && otherCommands.IsEmpty && !IsVisible && registered.Count == 0 && tray == null,
            "F12-01 development copy and distinct profile retain independent activation scopes");
    }
}
#endif
