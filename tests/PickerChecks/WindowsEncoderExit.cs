using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

// Compiled only into the isolated encoder-exit worker. The Process and its
// handle come directly from this worker's own Process.Start call. No process
// lookup, name matching, external PID, or parent-process termination.
internal static class WindowsEncoderExit
{
    [DllImport("kernel32",SetLastError=true)]
    private static extern bool TerminateProcess(SafeProcessHandle child,uint exitCode);

    [DllImport("user32")] private static extern int GetSystemMetrics(int index);

    internal static void OnProgress(Process encoder,int frames)
    {
        static string? Env(string key)=>Environment.GetEnvironmentVariable(key);
        if (!OperatingSystem.IsWindows() || frames<14 || Env("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Env("GITHUB_ACTIONS")!="true" || Env("RUNNER_OS")!="Windows" || !long.TryParse(Env("GITHUB_RUN_ID"),out _) ||
            Env("FLYPIN_RECORD_BAR") is not ("encoder-stop" or "encoder-resume" or "quick-encoder" or "quick-combined" or "layout-both-stop" or "layout-both-resume")) return;
        string run=Path.Combine(Env("RUNNER_TEMP")!,"flypin-bar-"+Env("FLYPIN_RECORD_BAR"));
        string request=Path.Combine(run,"exit.request");
        if (!File.Exists(request)) return;
        string env=Path.Combine(run,"app","env");
        static bool Same(string? a,string b)=>string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
        var args=encoder.StartInfo.ArgumentList;
        string? Value(string key)
        {
            int index=args.IndexOf(key);
            return index>=0 && index+1<args.Count ? args[index+1] : null;
        }
        var fragment=new FileInfo(args[^1]);
        if (!Same(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),Path.Combine(env,"recorder")) ||
            !Same(encoder.StartInfo.FileName,Path.Combine(env,"bin","ffmpeg.exe")) ||
            !Same(fragment.Directory?.Parent?.FullName,Env("FLYPIN_RECORD_BAR") is "quick-encoder" or "quick-combined" ? Path.Combine(run,"output") : Path.Combine(env,"temp")) ||
            !Regex.IsMatch(fragment.Directory!.Name,@"^\.FlyPin-[0-9a-f]{32}\z") ||
            !Regex.IsMatch(fragment.Name,@"^pending-000000-[0-9a-f]{32}\.part\.mkv\z") ||
            Value("-f")!="gdigrab" || Value("-i")!="desktop" || Value("-video_size")!="320x128" ||
            Value("-offset_x")!="34" || Value("-offset_y")!="24" || !args.Contains("-an") ||
            !fragment.Exists || fragment.Length==0 || encoder.HasExited) return;
        File.Move(request,Path.Combine(run,"exit.accepted"));
        // Test a silent progress pipe. Keep the real writer and its channel
        // alive until the production watchdog acts. Never manufacture EOF.
        if (Env("FLYPIN_RECORD_BAR")=="encoder-resume" && File.Exists(Path.Combine(run,"stall.request")))
        {
            var elapsed=Stopwatch.StartNew();
            if (!encoder.WaitForExit(20000) || encoder.ExitCode==0 || elapsed.ElapsedMilliseconds<11500)
                throw new IOException("Stall protection did not close the writer in the expected interval");
            File.WriteAllText(Path.Combine(run,"exit.result"),$"stalled={elapsed.ElapsedMilliseconds} progress={frames}");
            return;
        }
        if (Env("FLYPIN_RECORD_BAR") is "quick-combined" or "layout-both-stop" or "layout-both-resume")
        {
            var start=Stopwatch.StartNew();
            while (GetSystemMetrics(0)!=1920 || GetSystemMetrics(1)!=1080)
            {
                if (encoder.HasExited || start.ElapsedMilliseconds>4000)
                    throw new IOException("No overlapping display transition");
                Thread.Sleep(2);
            }
        }
        if (!TerminateProcess(encoder.SafeHandle,93) || !encoder.WaitForExit(3000) || encoder.ExitCode!=93)
            throw new IOException("Test encoder termination failed");
        File.WriteAllText(Path.Combine(run,"exit.result"),$"exit={encoder.ExitCode} progress={frames}");
    }
}
