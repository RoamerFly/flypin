namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task<string> RunDesktopCase(string directory, CancellationToken stop)
    {
        var checks = new Dictionary<string, Func<string, CancellationToken, Task<string>>>
        {
            ["offline"] = CheckOfflinePackage,
            ["translate"] = CheckLanguageOverlay,
            ["join"] = CheckPinJoinParity,
            ["save"] = CheckSaveParity
        };
        string? only = Environment.GetEnvironmentVariable("FLYPIN_DELIVERY_CASES");
        var selected = only?.Split(',') ?? checks.Keys.ToArray();
        var results = new List<string>();
        var failed = new List<Exception>();
        foreach (var name in selected)
        {
            try
            {
                string result = await checks[name](directory, stop);
                results.Add(name + " " + result);
                File.WriteAllText(Path.Combine(directory, name + ".txt"), result);
            }
            catch (Exception error)
            {
                File.WriteAllText(Path.Combine(directory, name + ".txt"), error.ToString());
                failed.Add(new IOException(name + " failed", error));
            }
        }
        if (failed.Count > 0) throw new AggregateException(failed);
        return string.Join(Environment.NewLine, results);
    }
}
