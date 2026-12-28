using System.Reflection;
using Avalonia.Controls;

namespace FlyPin.Desktop;

// Keep the exported surface alive until the portal replies or Request.Close completes.
internal sealed class PortalParent(string handle, IAsyncDisposable? lease) : IAsyncDisposable
{
    internal string Handle { get; } = handle;
    public ValueTask DisposeAsync() => lease?.DisposeAsync() ?? ValueTask.CompletedTask;

    internal static async Task<PortalParent> Acquire(Window owner, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var impl = owner.PlatformImpl;
        if (impl?.GetType().Assembly.GetName().Name != "Avalonia.Wayland")
        {
            var native = owner.TryGetPlatformHandle();
            return native?.HandleDescriptor == "XID" && native.Handle != 0
                ? new($"x11:{native.Handle:X}", null) : new("", null);
        }

        // Avalonia 12.2.2 only exposes this lease to its built-in picker.
        // Isolate the optional adapter here. No global compositor or raw surface access.
        var pending = Export(impl);
        try { return await pending.WaitAsync(TimeSpan.FromSeconds(2), cancel); }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            _ = ReleaseLate(pending);
            cancel.ThrowIfCancellationRequested();
            return new("", null);
        }
    }

    private static async Task ReleaseLate(Task<PortalParent> pending)
    {
        try { await (await pending).DisposeAsync(); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.Message); }
    }

    private static async Task<PortalParent> Export(object impl)
    {
        IAsyncDisposable? lease = null;
        try
        {
            var acquire = impl.GetType().GetMethod("AcquirePortalParentLeaseAsync",
                BindingFlags.Instance | BindingFlags.NonPublic, Type.EmptyTypes);
            if (acquire?.Invoke(impl, null) is Task task)
            {
                await task;
                lease = task.GetType().GetProperty("Result")?.GetValue(task) as IAsyncDisposable;
                var contract = lease?.GetType().GetInterface("Avalonia.FreeDesktop.IPortalParentLease");
                if (contract?.GetProperty("Handle")?.GetValue(lease) is string handle &&
                    handle.StartsWith("wayland:", StringComparison.Ordinal) && handle.Length > 8)
                    return new(handle, lease);
            }
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.Message); }
        if (lease != null) await lease.DisposeAsync();
        return new("", null);
    }
}
