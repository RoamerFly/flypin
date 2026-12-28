using System.Diagnostics;

internal static class ClientConsent
{
    // Keep preflight work tied to the requesting process. After confirmation
    // the caller must also wait for that exact process to exit before switching.
    internal static async Task Request(Process owner,
        Func<CancellationToken,Task<(string prompt,string answer)>> prepare,
        TextReader input,TextWriter output,TimeSpan? wait=null)
    {
        using var checking=new CancellationTokenSource(TimeSpan.FromSeconds(115));
        var closed=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnExit(object? sender,EventArgs args)
        {
            closed.TrySetResult();
            try { checking.Cancel(); } catch (ObjectDisposedException) { }
        }
        owner.Exited+=OnExit;
        try
        {
            owner.EnableRaisingEvents=true;
            if (owner.HasExited) throw new OperationCanceledException();
            var (prompt,answer)=await prepare(checking.Token);
            checking.Token.ThrowIfCancellationRequested();
            output.WriteLine(prompt);
            output.Flush();
            // Console input can block synchronously. A response may already
            // be buffered when the editor closes immediately after accepting.
            var response=Task.Run(input.ReadLine);
            await Task.WhenAny(response,closed.Task).WaitAsync(wait ?? TimeSpan.FromMinutes(5));
            if (await response.WaitAsync(TimeSpan.FromSeconds(2))!=answer)
                throw new OperationCanceledException();
        }
        finally { owner.Exited-=OnExit; }
    }
}
