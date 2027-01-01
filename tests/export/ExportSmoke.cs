using System;
using System.Diagnostics;
using System.Globalization;

internal static class ExportSmoke
{
    static int Main(string[] args)
    {
        if (args.Length != 5) return 2;
        var speed = double.Parse(args[3], CultureInfo.InvariantCulture);
        // Keep the central 36 of 48 frames, crossing a pause/resume boundary.
        string options = RecordingExport.Arguments(args[1], args[2], 6, 42, speed, true,
                                                    "", bool.Parse(args[4]));
        var info = new ProcessStartInfo(args[0], "-nostdin -loglevel error " + options) {
            UseShellExecute = false, CreateNoWindow = true
        };
        using (var process = Process.Start(info))
        {
            process.WaitForExit();
            return process.ExitCode;
        }
    }
}
