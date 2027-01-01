namespace FlyPin.Desktop;

internal static class MacDisconnect
{
    internal static async Task Run(CancellationToken token)
    {
        string? file=Environment.GetEnvironmentVariable("FLYPIN_TEST_REMOVE_DISPLAY");
        if (!OperatingSystem.IsMacOS() || Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" || file==null || !Path.IsPathFullyQualified(file) ||
            !Path.GetFileName(file).StartsWith("flypin-display-",StringComparison.Ordinal))
            throw new IOException("No hosted display helper");
        using (File.Open(file,FileMode.CreateNew,FileAccess.Write)) { }
        for (int i=0;i<120;i++)
        {
            if (File.Exists(file+".removed")) return;
            await Task.Delay(100,token);
        }
        throw new IOException("WindowServer did not retire the temporary output");
    }
}
