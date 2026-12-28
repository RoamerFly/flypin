namespace FlyPin.Desktop;

internal static partial class RecordingRecovery
{
    internal static async Task<int> CheckCancel(Session session)
    {
        using var source = new CancellationTokenSource();
        string root = Directory.GetParent(session.Path)!.FullName;
        var task = Export(session, false, source.Token);
        // The smoke fixture owns this otherwise empty directory. Wait until
        // the final encoder has actually started writing, not a timer.
        while (!task.IsCompleted)
        {
            if (Directory.EnumerateDirectories(root, ".recover-*")
                .Any(folder => Directory.EnumerateFiles(folder, "*.mp4").Any()))
            {
                source.Cancel();
                break;
            }
            await Task.WhenAny(task, Task.Delay(20));
        }
        try { await task; }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { return 0; }
        return 6;
    }
}
