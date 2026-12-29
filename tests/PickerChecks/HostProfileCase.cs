#if CLASSIC_NATIVE
using Avalonia.Controls.ApplicationLifetimes;
using FlyPin.Core;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // The test host can only be the application in a marked disposable sandbox.
    // Never start the actual client. Read the recovered documents through this
    // assembly's normal preferences, history and pin readers.
    internal Task CheckHostProfile(IClassicDesktopStyleApplicationLifetime app)
    {
        if (!OperatingSystem.IsWindows() || app.MainWindow!=this || !workbench || IsVisible ||
            tray!=null || registered.Count!=0 || Portable.Data!=Path.Combine(Root,"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Isolated desktop required");
        string mode = Environment.GetEnvironmentVariable("FLYPIN_HOST_PROFILE") ?? "";
        if (mode is not ("seed" or "busy" or "exit" or "timeout"))
            throw new ArgumentException("Unexpected revert mode");
        string parent = Path.Combine(Path.GetTempPath(),"FlyPin-restore101-win-w056","host-rollback");
        string ticket = Environment.GetEnvironmentVariable("FLYPIN_PROFILE_TICKET") ?? "";
        string data = Path.Combine(parent,"FlyPin","env","data");
        if (!Guid.TryParseExact(ticket,"N",out _) ||
            File.ReadAllText(Path.Combine(parent,".restore-check-fixture"))!=ticket)
            throw new IOException("Disconnected profile test");
        foreach (var dir in new[] {parent,Path.Combine(parent,"FlyPin"),Path.Combine(parent,"FlyPin","env"),data})
            if (new DirectoryInfo(dir).LinkTarget!=null)
                throw new IOException("Unexpected link in rollback fixture");
        if (mode=="seed") Directory.CreateDirectory(data);
        if (!Directory.Exists(data)) throw new DirectoryNotFoundException("Profile missing");
        string previous = Portable.Data;
        try
        {
            Portable.Data = data;
            EnsureMoveSample(data, mode=="seed");
            Check(true,"F12-12 "+mode+" desktop settings, history, pin fixture");
        }
        finally { Portable.Data=previous; }
        return Task.CompletedTask;
    }
}
#endif
