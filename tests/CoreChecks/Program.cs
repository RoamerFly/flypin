Action[] checks =
[
    PackageChecks.Run, GeometryChecks.Run, ScrollChecks.Run, HistoryChecks.Run, LimitChecks.Run,
    FrameChecks.Run, ShapeChecks.Run, DifferenceChecks.Run, ExportChecks.Run, AnnotationChecks.Run,
    ThemeChecks.Run, LoginChecks.Run, LanguageChecks.Run,
    TransferChecks.Run, PreferenceImportChecks.Run, PinPreferenceImportChecks.Run, PrintChecks.Run, JoinChecks.Run, RepairChecks.Run, FileActionChecks.Run,
    ComponentDownloadChecks.Run, RecordingInkChecks.Run
];
if (args.Length > 0 && args.Contains(nameof(DesktopRuntimeChecks), StringComparer.OrdinalIgnoreCase))
{
    if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FLYPIN_DESKTOP_ZIP")))
        throw new ArgumentException("Set FLYPIN_DESKTOP_ZIP for DesktopRuntimeChecks");
    checks = [..checks, DesktopRuntimeChecks.Run];
}
if (args is ["WebMInputChecks"])
{
    if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FLYPIN_FFMPEG")))
        throw new ArgumentException("Set FLYPIN_FFMPEG for WebMInputChecks");
    VideoExportChecks.RunWebM();
    Console.WriteLine("PASS WebMInputChecks");
    return;
}
if (args.Contains(nameof(VideoDecorationChecks), StringComparer.OrdinalIgnoreCase))
{
    if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FLYPIN_FFMPEG")))
        throw new ArgumentException("Set FLYPIN_FFMPEG for VideoDecorationChecks");
    checks = [..checks, VideoDecorationChecks.Run];
}
if (args.Length > 0 && args.Contains(nameof(VideoExportChecks), StringComparer.OrdinalIgnoreCase))
{
    if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FLYPIN_FFMPEG")))
        throw new ArgumentException("Set FLYPIN_FFMPEG for VideoExportChecks");
    checks = [..checks, VideoExportChecks.Run];
}
var requested = args.ToHashSet(StringComparer.OrdinalIgnoreCase);
foreach (Action check in checks)
{
    string name = check.Method.DeclaringType!.Name;
    if (args.Length != 0 && !requested.Remove(name)) continue;
    check();
    Console.WriteLine($"PASS {name}");
}
if (requested.Count != 0)
    throw new ArgumentException("Unknown check: " + string.Join(", ", requested));
