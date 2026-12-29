#if CLASSIC_NATIVE
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia.Threading;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckDuplicateHandoffWin(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        if (!OperatingSystem.IsWindows() || app.MainWindow != this || !workbench || IsVisible || canReactivate ||
            tray != null || registered.Count != 0 || pins.Count != 0 || source != null || capturing ||
            testCaptureSource != null || testCaptureTray != null || testCaptureOutput != null ||
            Portable.Data != Path.Combine(Root, "env", "data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new InvalidOperationException("Detached private workbench required");
        string[] all = ["pin", "delay", "broken"];
        string[] routes = Environment.GetEnvironmentVariable("FLYPIN_DUPLICATE_HANDOFF_WIN")?.Split(',') ?? all;
        if (routes.Length == 0 || routes.Except(all).Any() || routes.Distinct().Count() != routes.Length)
            throw new ArgumentException("Expected pin,delay,broken");

        // Same temporary portable copy as S151, now with the actual workbench
        // receiver. Never install a tray, bind a key or launch a primary EXE.
        string id = Environment.GetEnvironmentVariable("FLYPIN_WINDOWS_FORWARD") ?? "";
        if (!System.Text.RegularExpressions.Regex.IsMatch(id, @"\Aw[0-9]{3,5}\z"))
            throw new IOException("Internal build required");
        string build = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "FlyPin-restore101-win-" + id));
        string staging = Path.Combine(build, "tray-return");
        string folder = Path.Combine(staging, "应用 程序");
        string env = Path.Combine(folder, "env");
        string data = Path.Combine(env, "data");
        string exe = Path.Combine(folder, "FlyPin.exe");
        string hotkeys = Path.Combine(data, "global-f1"), startup = Path.Combine(data, "update-startup.txt");
        foreach (var path in new[] { build, staging, folder, env, data, exe, hotkeys, startup })
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Unexpected link in the isolated package");
        if (File.ReadAllText(hotkeys) != "0" || File.ReadAllText(startup) != "0")
            throw new IOException("Expected private extracted package with integrations disabled");
        string good = Path.Combine(Root, "单图 绿.png"), bad = Path.Combine(Root, "损坏 图像.png");
        using var sample = new SKBitmap(93, 61, SKColorType.Bgra8888, SKAlphaType.Premul);
        sample.Erase(SKColors.LightGreen);
        File.WriteAllBytes(good, EditorInkRenderer.Png(sample));
        File.WriteAllBytes(bad, "broken"u8.ToArray());
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = limit.Token;
        using var owner = new DesktopActivation(folder + Path.DirectorySeparatorChar);
        if (!owner.IsOwner) throw new IOException("Unexpected other receiver");
        var originalCopy = copyDialog;
        var originalBind = bindShortcut;
        var snapshots = new List<Window>();
        int shown = 0, hiddenActions = 0;
        void Visible(object? sender, EventArgs args) => shown++;
        Opened += Visible;
        testCaptureTray = true;
        copyDialog = (target, _) => { snapshots.Add(target); return Task.FromResult(false); };
        bindShortcut = (_, _, _) => { hiddenActions++; throw new IOException("Unexpected shortcut binding"); };
        testCaptureSource = (_, _) => { hiddenActions++; throw new IOException("Unexpected screen capture"); };
        testCaptureOutput = _ => { hiddenActions++; throw new IOException("Unexpected clipboard output"); };
        Task Wait(Func<bool> ready, string reason) => InkUndoCase.Until(ready, reason, token);
        Window? Dialog(string title) => app.Windows.SingleOrDefault(w => w.IsVisible && w.Title == title);
        async Task<int> Send(params string[] args)
        {
            var start = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = folder, CreateNoWindow = true };
            foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("FLYPIN_") ||
                key.StartsWith("DOTNET_") || key.StartsWith("COREHOST_")).ToArray()) start.Environment.Remove(key);
            start.Environment["PATH"] = Environment.SystemDirectory;
            foreach (var arg in args) start.ArgumentList.Add(arg);
            using var child = Process.Start(start) ?? throw new IOException("Missing secondary process");
            try
            {
                await child.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(7), token);
                if (child.ExitCode != 0) throw new IOException("Secondary process returned " + child.ExitCode);
                return child.Id;
            }
            finally
            {
                if (!child.HasExited) { child.Kill(); await child.WaitForExitAsync(); }
            }
        }
        try
        {
            ListenForActivation(owner);
            foreach (string route in routes)
            {
                int noticePid = await Send();
                await Wait(() => Dialog("FlyPin") != null && CaptureDialog != null, "Duplicate notice");
                var notice = Dialog("FlyPin")!;
                Check(!IsVisible && notice.GetVisualDescendants().OfType<TextBlock>().Any(t =>
                    t.Text == "FlyPin 已在运行，可单击托盘图标截图。"),
                    $"F10-02 {route} ordinary duplicate pid={noticePid} shows only the notice");
                int before = snapshots.Count;
                int handoffPid = route == "delay" ? await Send("--capture-custom") :
                    await Send("--pin-file", route == "pin" ? good : bad);
                await Wait(() => !notice.IsVisible && launchNotice == null, route + " did not supersede the notice");
                if (route == "pin")
                {
                    await Wait(() => pins.Count == 1 && pins.Single().IsVisible && !openingDocuments, "Single visible pin");
                    var pin = pins.Single();
                    using var decoded = SKBitmap.Decode(pin.ExportSnapshot(PinOutput.Original).Png);
                    Check(decoded.Width == 93 && decoded.Height == 61 && decoded.GetPixel(46, 30) == SKColors.LightGreen &&
                        CaptureDialog == null, "F10-02 queued single image becomes the expected pin, without an editor");
                    pin.ExitSession(false);
                }
                else if (route == "delay")
                {
                    await Wait(() => Dialog("自定义截图") != null && capturing, "Delayed command lost to dialog copy");
                    var setup = Dialog("自定义截图")!;
                    var cancel = setup.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "cancelCustomCapture");
                    Check(setup.IsEnabled && CaptureDialog != null && pins.Count == 0 && snapshots.Count == before,
                        "F10-02 delayed command opens the setup instead of taking a notice snapshot");
                    cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                else
                {
                    await Wait(() => Dialog("FlyPin 图片贴图") != null, "Missing invalid image warning");
                    var error = Dialog("FlyPin 图片贴图")!;
                    Check(error.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "无法打开这张图片。") &&
                        snapshots.Count == before && pins.Count == 0 && !IsVisible,
                        "F10-02 broken file leaves the workbench hidden and shows the original image warning");
                    // A different notice keeps its own F1 callback and is never
                    // dismissed by the next ordinary launch.
                    int repeated = await Send();
                    await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                    var ok = error.GetVisualDescendants().OfType<Button>().Single();
                    InkUndoCase.KeyPress(ok, Key.F1);
                    before++;
                    Check(error.IsVisible && snapshots.Count == before && snapshots.Last() == error &&
                        Dialog("FlyPin") == null, $"F10-02 duplicate pid={repeated} keeps the error and its F1 target");
                    ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                await Wait(() => !capturing && !openingDocuments && pins.Count == 0 && CaptureDialog == null,
                    route + " did not return to idle");
                Check(owner.IsOwner && canReactivate && !IsVisible && shown == 0 && hiddenActions == 0 &&
                    snapshots.Count == before && source == null && tray == null && registered.Count == 0 &&
                    documentWindows.Count == 0 && app.Windows.All(w => !w.IsVisible),
                    $"F10-02 {route} pid={handoffPid} one receiver, no workbench flash, output or registration");
            }
        }
        finally
        {
            Opened -= Visible;
            testCaptureTray = null;
            testCaptureSource = null;
            testCaptureOutput = null;
            bindShortcut = originalBind;
            copyDialog = originalCopy;
            foreach (var pin in pins.ToArray()) pin.ExitSession(false);
        }
    }
}
#endif
