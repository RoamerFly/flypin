using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace FlyPin.Desktop;

// Button refreshes only inspect prerequisites. Opening the recorder also
// verifies the optional audio files, never the entire application.
internal sealed record RecordingAvailability(bool Included, string? Recovery, string? Capture,
    string? Audio, string? Camera, string? Portal)
{
    private const string Manifest = "env/runtime-manifest.json";
    private const string AudioCore = "env/recorder/NAudio.Core.dll";
    private const string Wasapi = "env/recorder/NAudio.Wasapi.dll";
    private const string Microphone = "env/recorder/FlyPin.Microphone";
    internal string? Missing => Recovery ?? Capture;
    internal bool AudioManifestUnavailable => Audio == Manifest;
    internal bool CanRecord => Included && Missing == null && (!OperatingSystem.IsLinux() ||
        RecordingHost.Fixture || RecordingHost.LocalX11 || DesktopCapture.UsesPortal);

    private static bool Packaged(string root) => File.Exists(Path.Combine(root, Manifest)) ||
        File.Exists(Path.Combine(root, "env/notices/recorder/inventory.json")) ||
        OperatingSystem.IsWindows() && File.Exists(Path.Combine(root, "FlyPin.exe")) ||
        OperatingSystem.IsMacOS() && File.Exists(Path.Combine(root, "../Info.plist"));

    internal static async Task<RecordingAvailability> InspectForRecordingAsync(string root,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var result = Inspect(root);
        if (result.Missing != null || result.Audio != null ||
            !(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()) || !Packaged(root)) return result;

        string[] names = OperatingSystem.IsWindows() ? [AudioCore, Wasapi] : [Microphone];
        var damaged = await Task.Run(() =>
            FlyPin.Core.RuntimeRepair.FindDamagedComponents(root, names, token), token);
        return result with { Audio = damaged };
    }

    internal static RecordingAvailability Inspect(string root)
    {
        bool windows = OperatingSystem.IsWindows(), mac = OperatingSystem.IsMacOS();
        bool linux = OperatingSystem.IsLinux();
        bool packaged = Packaged(root);
        bool included = (windows || mac || linux) && (packaged || Directory.Exists(Path.Combine(root, "env/recorder")));
        string? Check(string name, bool executable = false)
        {
            try
            {
                var file = new FileInfo(Path.Combine(root, name));
                if (!file.Exists || file.Length == 0 || file.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                    executable && !OperatingSystem.IsWindows() &&
                    (File.GetUnixFileMode(file.FullName) & UnixFileMode.UserExecute) == 0) return name;
                return null;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return name; }
        }

        const string backend = "env/recorder/FlyPin.Recording";
        bool fixture = linux && RecordingHost.Fixture;
        string? missing = Check(windows ? backend + ".exe" : backend, true) ??
            (fixture ? null : Check(windows ? "env/bin/ffmpeg.exe" : "env/bin/ffmpeg", true)) ??
            Check(backend + ".dll") ?? Check(backend + ".runtimeconfig.json") ?? Check(backend + ".deps.json");
        if (missing == null && packaged)
        {
            string prefix = windows ? "env/recorder/" : "env/recorder/lib";
            string suffix = windows ? ".dll" : mac ? ".dylib" : ".so";
            missing = Check(prefix + "hostfxr" + suffix) ?? Check(prefix + "hostpolicy" + suffix) ??
                Check(prefix + "coreclr" + suffix) ?? Check(prefix + "clrjit" + suffix) ??
                Check("env/recorder/System.Private.CoreLib.dll") ?? Check("env/recorder/System.Runtime.dll") ??
                Check("env/recorder/System.Diagnostics.Process.dll");
        }
        // Restoring old clips never needs a screen, camera, microphone or a desktop session.
        string? capture = mac ? Check("env/recorder/FlyPin.Capture", true) :
            linux && packaged && !fixture ? Check("env/bin/flypin-capture-guard", true) : null;
        string? audio = windows ? Check(AudioCore) ?? Check(Wasapi) : mac ? Check(Microphone, true) : null;
        string? camera = mac ? Check("env/recorder/FlyPin.Camera", true) : null;
        string? portal = linux && packaged && DesktopCapture.UsesPortal ? Check("env/bin/libflypin-portal.so") : null;
        return new(included, missing, capture, audio, camera, portal);
    }
}

public partial class SaveWindow
{
    private Grid? recordingNotice;
    private readonly TextBlock recordingIssue = new() { VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis };

    private void RefreshRecordingAvailability() => UpdateRecordingAvailability();

    // The workbench notification only checks file presence. Returning to
    // recording options must also verify the optional audio dependencies.
    internal Task<RecordingAvailability> CheckRecordingRepairAsync()
    {
#if CLASSIC_NATIVE
        string root = repairFixtureRoot ?? throw new IOException("Missing isolated recording component profile.");
#else
        string root = AppContext.BaseDirectory;
#endif
        return RecordingAvailability.InspectForRecordingAsync(root);
    }

    private RecordingAvailability UpdateRecordingAvailability()
    {
#if CLASSIC_NATIVE
        var availability = repairFixtureRoot != null ? RecordingAvailability.Inspect(repairFixtureRoot) :
            TestRecordDialog ? new RecordingAvailability(true,null,null,null,null,null) :
            RecordingAvailability.Inspect(AppContext.BaseDirectory);
#else
        var availability = RecordingAvailability.Inspect(AppContext.BaseDirectory);
#endif
        Record.IsVisible = Recover.IsVisible = availability.Included;
        if (Bounds.Width > 0) ArrangeRecordingActions(Bounds.Width);
        string? detail = availability switch
        {
            { Included: false } => null,
            { Recovery: { } path } => $"录屏和恢复暂不可用，请检查 {path}",
            { Capture: { } path } => $"暂时无法录屏，已有片段仍可恢复。请检查 {path}",
            { Audio: { } path } => (OperatingSystem.IsWindows() ? "可继续静音录屏" : "可继续录制画面和系统声音") +
                $"，请检查 {path}",
            { Camera: { } path } => $"可继续录屏，画中画暂不可用。请检查 {path}",
            { Portal: { } path } => $"显示器共享将使用兼容模式。请检查 {path}",
            _ => null
        };
        if (detail == null)
        {
            if (recordingNotice != null) recordingNotice.IsVisible = false;
            return availability;
        }
        if (recordingNotice == null)
        {
            var repair = new Button { Content = "检查与修复组件", Padding = new Thickness(12, 5) };
            repair.Click += async (_, _) =>
            {
                if (closed || capturing || !repair.IsEnabled) return;
                repair.IsEnabled = false;
                try { await ShowRuntimeRepair(this); }
                catch (Exception error) { if (!closed) Report(error.Message); }
                finally
                {
                    repair.IsEnabled = true;
                    if (!closed) RefreshRecordingAvailability();
                }
            };
            Grid.SetColumn(repair, 1);
            recordingNotice = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 10,
                Margin = new Thickness(0, 6, 0, 0), Children = { recordingIssue, repair } };
            Grid.SetColumnSpan(recordingNotice, 3);
            Grid.SetRow(recordingNotice, DesktopActions.RowDefinitions.Count);
            DesktopActions.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            DesktopActions.Children.Add(recordingNotice);
        }
        recordingIssue.Text = detail;
        ToolTip.SetTip(recordingIssue, detail);
        recordingNotice.IsVisible = true;
        return availability;
    }

    private void ArrangeRecordingActions(double width)
    {
        bool wrap = width < (896 + (Record.IsVisible ? 106 : 0) + (Recover.IsVisible ? 106 : 0));
        Grid.SetRow(RecordActions, wrap ? 0 : 1);
        Grid.SetColumnSpan(RecordActions, wrap ? 2 : 1);
        RecordActions.Margin = wrap ? new Thickness(0, 0, 0, 8) : new Thickness(0, 0, 8, 0);
    }

    private static string RecordingRepairHint(string file) =>
        $"录屏组件缺失或不可用 {file}。请点击“检查与修复组件”，或重新完整解压便携包、修复安装。";
}
