namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task<string> RunDesktopCase(string directory, CancellationToken stop)
    {
        var outcomes = new List<string>();
        bool failed = false;
        var filter = Environment.GetEnvironmentVariable("FLYPIN_WORKFLOW_CASES")?.Split(',');
        async Task Run(string name, Func<string, CancellationToken, Task<string>> test)
        {
            if (filter != null && !filter.Contains(name)) return;
            try { outcomes.Add(name + " PASS " + await test(directory, stop)); }
            catch (Exception error)
            {
                outcomes.Add(name + " FAILED " + error);
                failed = true;
            }
            await File.WriteAllLinesAsync(Path.Combine(directory, "cases.txt"), outcomes, stop);
        }
        await Run("documents", CheckDocuments);
        await Run("tablecorrection", CheckTableCorrection);
        await Run("chatinterruption", CheckChatInterruption);
        await Run("videoprecision", CheckVideoPrecision);
        await Run("realclip", CheckRealClip);
        if (failed || outcomes.Count == 0) throw new IOException(string.Join(Environment.NewLine, outcomes));
        return string.Join(Environment.NewLine, outcomes);
    }
}
