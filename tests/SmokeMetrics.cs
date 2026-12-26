using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;

internal static class SmokeMetrics
{
    internal static void Start(string output, string phase)
    {
        var watch = Stopwatch.StartNew();
        AppDomain.CurrentDomain.ProcessExit += delegate {
            try
            {
                using (var process = Process.GetCurrentProcess())
                {
                    var line = string.Format(CultureInfo.InvariantCulture,
                        "phase={0} elapsed_ms={1} peak_working_set_bytes={2}",
                        phase, watch.ElapsedMilliseconds, process.PeakWorkingSet64);
                    File.WriteAllText(Path.Combine(output, "metrics-" + process.Id + ".txt"), line);
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Unable to record smoke metrics: " + ex.Message);
            }
        };
    }
}
